using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Application.Services;

public class DashboardService : IDashboardService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public DashboardService(IUnitOfWork unitOfWork, TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(int? hrUserId = null)
    {
        var today = TimeHelper.NowFrom(_timeProvider).Date;
        var activeEmployees = await _unitOfWork.Employees.GetActiveCountAsync(hrUserId);
        var todayPresent = await _unitOfWork.Attendances.GetPresentCountByDateAsync(today, hrUserId);
        var pendingLeaves = await _unitOfWork.LeaveRequests.GetPendingCountAsync(hrUserId);
        var totalLeaveTypes = await _unitOfWork.LeaveTypes.GetCountAsync(hrUserId);

        var recentLogs = await _unitOfWork.Attendances.GetAllWithEmployeeAsync(null, hrUserId, 500);
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var monthAbsences = recentLogs
            .Where(a => a.Status == DomainStatusNames.AttendanceAbsent
                && a.AttendanceDate.Date >= monthStart
                && a.AttendanceDate.Date <= today)
            .OrderByDescending(a => a.AttendanceDate)
            .ToList();
        var recentAbsences = recentLogs
            .Where(a => a.Status == DomainStatusNames.AttendanceAbsent)
            .OrderByDescending(a => a.AttendanceDate)
            .Take(10)
            .ToList();

        var todayAbsentExplicit = recentLogs.Count(a => a.AttendanceDate.Date == today && a.Status == DomainStatusNames.AttendanceAbsent);
        var todayOnLeave = recentLogs.Count(a => a.AttendanceDate.Date == today
            && (a.Status == DomainStatusNames.AttendanceLeave || a.Status == "On Leave"));
        var todayAbsent = today.DayOfWeek == DayOfWeek.Sunday
            ? todayAbsentExplicit
            : Math.Max(todayAbsentExplicit, Math.Max(0, activeEmployees - todayPresent - todayOnLeave));

        return new DashboardSummaryDto
        {
            ActiveEmployees = activeEmployees,
            TodayPresent = todayPresent,
            TodayAbsent = todayAbsent,
            MonthAbsentCount = monthAbsences.Count,
            PendingLeaves = pendingLeaves,
            TotalLeaveTypes = totalLeaveTypes,
            RecentAbsences = recentAbsences
        };
    }

    public async Task<EmployeeDashboardDto> GetEmployeeDashboardSummaryAsync(string email)
    {
        var emp = await _unitOfWork.Employees.GetByEmailAsync(email);
        if (emp == null)
        {
            return new EmployeeDashboardDto { IsFound = false };
        }

        var now = TimeHelper.NowFrom(_timeProvider);
        var today = now.Date;
        var attendances = await _unitOfWork.Attendances.FindAsync(x => x.EmployeeId == emp.Id);
        var todayAtt = attendances.FirstOrDefault(x => x.AttendanceDate.Date == today);

        var leaveRequests = await _unitOfWork.LeaveRequests.GetByEmployeeIdWithDetailsAsync(emp.Id);
        var payrolls = await _unitOfWork.Payrolls.GetByEmployeeIdWithEmployeeAsync(emp.Id);

        string? workDuration = null;
        int workedSeconds = 0;
        if (todayAtt?.CheckIn.HasValue == true && todayAtt?.CheckOut.HasValue == true)
        {
            workedSeconds = Math.Max(0, (int)(todayAtt.CheckOut.Value - todayAtt.CheckIn.Value).TotalSeconds - todayAtt.TotalBreakSeconds);
            var diff = TimeSpan.FromSeconds(workedSeconds);
            var h = (int)Math.Max(0, diff.TotalHours);
            var m = Math.Max(0, diff.Minutes);
            var s = Math.Max(0, diff.Seconds);
            workDuration = $"{h:D2}h {m:D2}m {s:D2}s";
        }
        else if (todayAtt?.CheckIn.HasValue == true)
        {
            var effectiveEnd = todayAtt.IsOnBreak && todayAtt.BreakStartTime.HasValue
                ? todayAtt.BreakStartTime.Value
                : now.TimeOfDay;
            workedSeconds = Math.Max(0, (int)(effectiveEnd - todayAtt.CheckIn.Value).TotalSeconds - todayAtt.TotalBreakSeconds);
            var diff = TimeSpan.FromSeconds(workedSeconds);
            var h = (int)diff.TotalHours;
            var m = diff.Minutes;
            var s = diff.Seconds;
            workDuration = $"{h:D2}h {m:D2}m {s:D2}s";
        }

        return new EmployeeDashboardDto
        {
            IsFound = true,
            Employee = emp,
            TodayAttendanceId = todayAtt?.Id,
            TodayAttendanceStatus = todayAtt != null ? todayAtt.Status : "Not Marked",
            TodayCheckIn = TimeHelper.Format12(todayAtt?.CheckIn),
            TodayCheckOut = TimeHelper.Format12(todayAtt?.CheckOut),
            TodayCheckInTime = todayAtt?.CheckIn,
            TodayCheckOutTime = todayAtt?.CheckOut,
            IsOnBreak = todayAtt?.IsOnBreak ?? false,
            BreakStartTime = todayAtt?.BreakStartTime,
            TotalBreakSeconds = todayAtt?.TotalBreakSeconds ?? 0,
            WorkedSeconds = workedSeconds,
            FormattedWorkingDuration = workDuration,
            Remarks = todayAtt?.Remarks,
            TotalPresentDays = attendances.Count(x => x.Status == DomainStatusNames.AttendancePresent),
            TotalAbsentDays = attendances.Count(x => x.Status == DomainStatusNames.AttendanceAbsent),
            MonthAbsentDays = attendances.Count(x => x.Status == DomainStatusNames.AttendanceAbsent
                && x.AttendanceDate.Year == today.Year
                && x.AttendanceDate.Month == today.Month),
            PendingLeavesCount = leaveRequests.Count(x => x.Status == DomainStatusNames.LeavePending),
            ApprovedLeavesCount = leaveRequests.Count(x => x.Status == DomainStatusNames.LeaveApproved),
            RejectedLeavesCount = leaveRequests.Count(x => x.Status == DomainStatusNames.LeaveRejected),
            RecentAttendances = attendances.OrderByDescending(x => x.AttendanceDate).Take(5).ToList(),
            RecentAbsentAttendances = attendances
                .Where(x => x.Status == DomainStatusNames.AttendanceAbsent)
                .OrderByDescending(x => x.AttendanceDate)
                .Take(10)
                .ToList(),
            RecentLeaves = leaveRequests.Take(5).ToList(),
            RecentPayrolls = payrolls.Take(12).ToList()
        };
    }

    public async Task<int> GetLeaveTypeCountForHrAsync(int hrUserId)
    {
        return await _unitOfWork.LeaveTypes.GetCountAsync(hrUserId);
    }
}
