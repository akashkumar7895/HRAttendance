using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Application.Services;

public class AttendanceService : IAttendanceService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public AttendanceService(IUnitOfWork unitOfWork, TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<Attendance?> GetAttendanceByIdAsync(int id)
    {
        return await _unitOfWork.Attendances.GetByIdWithEmployeeAsync(id);
    }

    public async Task<ServiceResult<Attendance>> CreateAttendanceAsync(Attendance attendance)
    {
        var exists = await _unitOfWork.Attendances.ExistsForEmployeeAndDateAsync(
            attendance.EmployeeId, attendance.AttendanceDate);

        if (exists)
        {
            return ServiceResult<Attendance>.Failed("Attendance already exists for this employee and date.");
        }

        if (string.IsNullOrEmpty(attendance.PunchSource))
        {
            attendance.PunchSource = DomainStatusNames.SourceManual;
        }

        await _unitOfWork.Attendances.AddAsync(attendance);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<Attendance>.Ok(attendance, "Attendance saved successfully.");
    }

    public async Task<ServiceResult<Attendance>> UpdateAttendanceAsync(int id, Attendance attendance, bool editedByEmployee = false)
    {
        if (id != attendance.Id)
        {
            return ServiceResult<Attendance>.Failed("Attendance ID mismatch.");
        }

        var existing = await _unitOfWork.Attendances.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult<Attendance>.Failed("Attendance not found.");
        }

        existing.Status = attendance.Status;
        existing.CheckIn = attendance.CheckIn;
        existing.CheckOut = attendance.CheckOut;
        existing.Remarks = attendance.Remarks;
        if (!string.IsNullOrEmpty(attendance.PunchSource))
        {
            existing.PunchSource = attendance.PunchSource;
        }

        if (editedByEmployee)
        {
            existing.IsEditedByEmployee = true;
            existing.EmployeeEditedAt = TimeHelper.NowFrom(_timeProvider);
        }

        _unitOfWork.Attendances.Update(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<Attendance>.Ok(existing, "Attendance updated successfully.");
    }

    public async Task<ServiceResult> DeleteAttendanceAsync(int id)
    {
        var existing = await _unitOfWork.Attendances.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult.Failed("Attendance not found.");
        }

        _unitOfWork.Attendances.Delete(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult.Ok("Attendance deleted successfully.");
    }

    public async Task<ServiceResult> SetEmployeeEditPermissionAsync(int id, bool allow)
    {
        var existing = await _unitOfWork.Attendances.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult.Failed("Attendance not found.");
        }

        existing.AllowEmployeeEdit = allow;
        _unitOfWork.Attendances.Update(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult.Ok(allow
            ? "Employee edit permission granted."
            : "Employee edit permission revoked.");
    }

    public async Task<Attendance?> GetTodayAttendanceAsync(int employeeId)
    {
        var today = TimeHelper.NowFrom(_timeProvider).Date;
        return await _unitOfWork.Attendances.GetByEmployeeAndDateAsync(employeeId, today);
    }

    public async Task<Attendance?> GetAttendanceByEmployeeAndDateAsync(int employeeId, DateTime date)
    {
        return await _unitOfWork.Attendances.GetByEmployeeAndDateAsync(employeeId, date.Date);
    }

    public async Task<ServiceResult<Attendance>> PunchInAsync(int employeeId, string? remarks = null, TimeSpan? clientTime = null, string? source = null)
    {
        var now = TimeHelper.NowFrom(_timeProvider);
        var today = now.Date;
        var existing = await _unitOfWork.Attendances.GetByEmployeeAndDateAsync(employeeId, today);
        // Server time is authoritative unless explicitly invoked internally by biometric sync
        var nowTime = source == DomainStatusNames.SourceBiometric && clientTime.HasValue
            ? clientTime.Value
            : new TimeSpan(now.Hour, now.Minute, now.Second);
        var punchSource = source ?? DomainStatusNames.SourceWebPortal;

        if (existing != null)
        {
            if (existing.CheckIn.HasValue)
            {
                var punchTimeStr = TimeHelper.Format12(existing.CheckIn.Value);
                return ServiceResult<Attendance>.Failed($"You have already punched in today at {punchTimeStr}.");
            }

            existing.CheckIn = nowTime;
            existing.Status = DomainStatusNames.AttendancePresent;
            existing.CheckInSource = punchSource;
            if (string.IsNullOrEmpty(existing.PunchSource) || existing.PunchSource == "System Auto")
                existing.PunchSource = punchSource;

            if (!string.IsNullOrWhiteSpace(remarks))
            {
                existing.Remarks = string.IsNullOrWhiteSpace(existing.Remarks)
                    || existing.Remarks.StartsWith("Auto-marked Absent", StringComparison.OrdinalIgnoreCase)
                    ? remarks
                    : $"{existing.Remarks} | {remarks}";
            }
            else if (!string.IsNullOrWhiteSpace(existing.Remarks)
                && existing.Remarks.StartsWith("Auto-marked Absent", StringComparison.OrdinalIgnoreCase))
            {
                existing.Remarks = punchSource == DomainStatusNames.SourceBiometric ? "Biometric Punch" : "1-Click Punch In";
            }

            _unitOfWork.Attendances.Update(existing);
            await _unitOfWork.SaveChangesAsync();

            var punchInStr = TimeHelper.Format12(nowTime);
            return ServiceResult<Attendance>.Ok(existing, $"Punched in successfully at {punchInStr}!");
        }

        var attendance = new Attendance
        {
            EmployeeId = employeeId,
            AttendanceDate = today,
            CheckIn = nowTime,
            Status = DomainStatusNames.AttendancePresent,
            Remarks = string.IsNullOrWhiteSpace(remarks)
                ? (punchSource == DomainStatusNames.SourceBiometric ? "Biometric Punch" : "1-Click Punch In")
                : remarks.Trim(),
            PunchSource = punchSource,
            CheckInSource = punchSource
        };

        await _unitOfWork.Attendances.AddAsync(attendance);
        await _unitOfWork.SaveChangesAsync();

        var timeStr = TimeHelper.Format12(nowTime);
        return ServiceResult<Attendance>.Ok(attendance, $"Punched in successfully at {timeStr}!");
    }

    public async Task<ServiceResult<Attendance>> ToggleBreakAsync(int employeeId)
    {
        var now = TimeHelper.NowFrom(_timeProvider);
        var today = now.Date;
        var existing = await _unitOfWork.Attendances.GetByEmployeeAndDateAsync(employeeId, today);

        if (existing == null || !existing.CheckIn.HasValue)
        {
            return ServiceResult<Attendance>.Failed("Please punch in first before taking a break.");
        }

        if (existing.CheckOut.HasValue)
        {
            return ServiceResult<Attendance>.Failed("You have already punched out for today.");
        }

        var nowTime = new TimeSpan(now.Hour, now.Minute, now.Second);
        if (!existing.IsOnBreak)
        {
            existing.IsOnBreak = true;
            existing.BreakStartTime = nowTime;
            _unitOfWork.Attendances.Update(existing);
            await _unitOfWork.SaveChangesAsync();

            return ServiceResult<Attendance>.Ok(existing, $"Break started at {TimeHelper.Format12(nowTime)}. Work timer paused.");
        }

        if (existing.BreakStartTime.HasValue)
        {
            var breakElapsed = (int)Math.Max(0, (nowTime - existing.BreakStartTime.Value).TotalSeconds);
            existing.TotalBreakSeconds += breakElapsed;
        }

        existing.IsOnBreak = false;
        existing.BreakStartTime = null;
        _unitOfWork.Attendances.Update(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<Attendance>.Ok(existing, $"Break ended at {TimeHelper.Format12(nowTime)}. Work timer resumed.");
    }

    public async Task<ServiceResult<Attendance>> PunchOutAsync(int employeeId, string? remarks = null, TimeSpan? clientTime = null, string? source = null)
    {
        var now = TimeHelper.NowFrom(_timeProvider);
        var today = now.Date;
        var existing = await _unitOfWork.Attendances.GetByEmployeeAndDateAsync(employeeId, today);

        if (existing == null || !existing.CheckIn.HasValue)
        {
            return ServiceResult<Attendance>.Failed("Please punch in first before punching out.");
        }

        if (existing.CheckOut.HasValue)
        {
            var punchOutStr = TimeHelper.Format12(existing.CheckOut.Value);
            return ServiceResult<Attendance>.Failed($"You have already punched out today at {punchOutStr}.");
        }

        var nowTime = source == DomainStatusNames.SourceBiometric && clientTime.HasValue
            ? clientTime.Value
            : new TimeSpan(now.Hour, now.Minute, now.Second);
        var punchSource = source ?? DomainStatusNames.SourceWebPortal;

        if (existing.IsOnBreak && existing.BreakStartTime.HasValue)
        {
            var breakElapsed = (int)Math.Max(0, (nowTime - existing.BreakStartTime.Value).TotalSeconds);
            existing.TotalBreakSeconds += breakElapsed;
        }
        existing.IsOnBreak = false;
        existing.BreakStartTime = null;

        existing.CheckOut = nowTime;
        existing.CheckOutSource = punchSource;

        if (existing.CheckInSource != punchSource && !string.IsNullOrEmpty(existing.CheckInSource))
        {
            existing.PunchSource = DomainStatusNames.SourceHybrid;
        }
        else
        {
            existing.PunchSource = punchSource;
        }

        if (!string.IsNullOrWhiteSpace(remarks))
        {
            existing.Remarks = string.IsNullOrWhiteSpace(existing.Remarks) ? remarks : $"{existing.Remarks} | {remarks}";
        }

        _unitOfWork.Attendances.Update(existing);
        await _unitOfWork.SaveChangesAsync();

        var netWorkedSeconds = Math.Max(0, (int)(nowTime - existing.CheckIn.Value).TotalSeconds - existing.TotalBreakSeconds);
        var worked = TimeSpan.FromSeconds(netWorkedSeconds);
        var hours = (int)Math.Max(0, worked.TotalHours);
        var minutes = Math.Max(0, worked.Minutes);
        var seconds = Math.Max(0, worked.Seconds);
        var durationStr = $"{hours:D2}h {minutes:D2}m {seconds:D2}s";

        var outTimeStr = TimeHelper.Format12(nowTime);
        return ServiceResult<Attendance>.Ok(existing, $"Punched out successfully at {outTimeStr}! Total time worked: {durationStr}.");
    }

    public async Task<ServiceResult<Attendance>> RecordBiometricPunchAsync(
        string employeeCodeOrId,
        DateTime punchTime,
        string? punchType = null,
        string? deviceId = null,
        int? hrUserId = null,
        string? employeeName = null)
    {
        if (string.IsNullOrWhiteSpace(employeeCodeOrId) && string.IsNullOrWhiteSpace(employeeName))
        {
            return ServiceResult<Attendance>.Failed("Employee serial number or name is required.");
        }

        var employee = await _unitOfWork.Employees.GetByBiometricIdentifierAsync(
            employeeCodeOrId?.Trim() ?? string.Empty,
            hrUserId,
            employeeName?.Trim());
        if (employee == null)
        {
            var identifier = !string.IsNullOrWhiteSpace(employeeCodeOrId) ? employeeCodeOrId : employeeName;
            return ServiceResult<Attendance>.Failed($"Employee matching '{identifier}' not found.");
        }

        var targetDate = punchTime.Date;
        var punchTimeOfDay = punchTime.TimeOfDay;
        var existing = await _unitOfWork.Attendances.GetByEmployeeAndDateAsync(employee.Id, targetDate);

        bool isCheckIn = false;
        bool isCheckOut = false;
        if (!string.IsNullOrWhiteSpace(punchType))
        {
            var pt = punchType.Trim().ToLowerInvariant();
            if (pt is "in" or "checkin" or "0" or "dutyon") isCheckIn = true;
            else if (pt is "out" or "checkout" or "1" or "dutyoff") isCheckOut = true;
        }

        if (!isCheckIn && !isCheckOut)
        {
            if (existing == null || !existing.CheckIn.HasValue) isCheckIn = true;
            else isCheckOut = true;
        }

        if (existing != null)
        {
            if (isCheckIn && !existing.CheckIn.HasValue)
            {
                existing.CheckIn = punchTimeOfDay;
                existing.CheckInSource = DomainStatusNames.SourceBiometric;
                existing.DeviceId = deviceId ?? "Realtime-WiFi";
                existing.Status = DomainStatusNames.AttendancePresent;
                if (string.IsNullOrEmpty(existing.PunchSource) || existing.PunchSource == "System Auto")
                    existing.PunchSource = DomainStatusNames.SourceBiometric;
                if (!string.IsNullOrWhiteSpace(existing.Remarks)
                    && existing.Remarks.StartsWith("Auto-marked Absent", StringComparison.OrdinalIgnoreCase))
                {
                    existing.Remarks = "Realtime Biometric Punch";
                }
            }
            else
            {
                existing.CheckOut = punchTimeOfDay;
                existing.CheckOutSource = DomainStatusNames.SourceBiometric;
                existing.DeviceId = deviceId ?? "Realtime-WiFi";
                existing.PunchSource = existing.CheckInSource == DomainStatusNames.SourceWebPortal
                    ? DomainStatusNames.SourceHybrid
                    : DomainStatusNames.SourceBiometric;
            }

            _unitOfWork.Attendances.Update(existing);
            await _unitOfWork.SaveChangesAsync();
            return ServiceResult<Attendance>.Ok(existing, $"Biometric punch recorded for {employee.FullName} at {punchTime:hh:mm tt}");
        }
        else
        {
            var attendance = new Attendance
            {
                EmployeeId = employee.Id,
                AttendanceDate = targetDate,
                CheckIn = punchTimeOfDay,
                CheckInSource = DomainStatusNames.SourceBiometric,
                PunchSource = DomainStatusNames.SourceBiometric,
                Status = DomainStatusNames.AttendancePresent,
                Remarks = "Realtime Biometric Punch",
                DeviceId = deviceId ?? "Realtime-WiFi"
            };

            await _unitOfWork.Attendances.AddAsync(attendance);
            await _unitOfWork.SaveChangesAsync();
            return ServiceResult<Attendance>.Ok(attendance, $"Biometric punch registered for {employee.FullName} at {punchTime:hh:mm tt}");
        }
    }

    public async Task<IReadOnlyList<Attendance>> GetRecentLogsAsync(int? employeeId = null, int? hrUserId = null, int count = 30)
    {
        return await _unitOfWork.Attendances.GetAllWithEmployeeAsync(employeeId, hrUserId, count);
    }
}
