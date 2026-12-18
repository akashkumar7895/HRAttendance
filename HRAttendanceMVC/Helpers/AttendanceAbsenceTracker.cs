using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Helpers;

/// <summary>
/// Reconciles missing working-day attendance records as Absent for active employees
/// once an organization has begun tracking attendance and the day's shift cutoff has passed.
/// </summary>
public static class AttendanceAbsenceTracker
{
    public static readonly DateTime MinAttendanceDate = new(2022, 1, 1);

    public static async Task<TimeSpan> GetOfficeEndTimeAsync(AppDbContext db, CancellationToken ct = default)
    {
        var shiftEndStr = await db.SystemSettings.AsNoTracking()
            .Select(s => s.DefaultShiftEnd)
            .FirstOrDefaultAsync(ct);

        return TimeSpan.TryParse(shiftEndStr, out var parsed) ? parsed : new TimeSpan(18, 30, 0);
    }

    public static async Task<HashSet<int>> ResolveOrgHrIdsForHrAsync(AppDbContext db, int orgOrHrUserId, CancellationToken ct = default)
    {
        var ids = new HashSet<int>();
        if (orgOrHrUserId <= 0) return ids;

        var adminId = await OrganizationAttendancePolicyHelper.ResolveOrgAdminUserIdAsync(db, orgOrHrUserId, ct);
        ids.Add(orgOrHrUserId);
        if (adminId > 0) ids.Add(adminId);

        var childHrIds = await db.Users.AsNoTracking()
            .Where(u => u.Role == DomainStatusNames.RoleHR
                && (u.OrganizationAdminId == adminId
                    || (u.OrganizationAdminId == null && u.CreatedByUserId == adminId)))
            .Select(u => u.Id)
            .ToListAsync(ct);

        foreach (var id in childHrIds) ids.Add(id);
        return ids;
    }

    public static async Task<int> ReconcileMissingAbsencesAsync(
        AppDbContext? db,
        DateTime rangeStart,
        DateTime rangeEnd,
        DateTime nowIst,
        TimeSpan officeEndTime,
        HashSet<int>? hrScopeIds = null,
        int? employeeId = null,
        CancellationToken ct = default)
    {
        if (db == null) return 0;

        var cutoffDate = nowIst.TimeOfDay > officeEndTime ? nowIst.Date : nowIst.Date.AddDays(-1);
        var effectiveStart = rangeStart.Date < MinAttendanceDate ? MinAttendanceDate : rangeStart.Date;
        var effectiveEnd = rangeEnd.Date < cutoffDate ? rangeEnd.Date : cutoffDate;

        if (effectiveEnd < effectiveStart) return 0;

        var empQuery = db.Employees.AsNoTracking()
            .Where(e => e.IsActive && e.JoiningDate < effectiveEnd.AddDays(1));

        if (employeeId.HasValue)
        {
            empQuery = empQuery.Where(e => e.Id == employeeId.Value);
        }
        else if (hrScopeIds != null && hrScopeIds.Count > 0)
        {
            empQuery = empQuery.Where(e => hrScopeIds.Contains(e.HrUserId));
        }

        var employees = await empQuery
            .Select(e => new { e.Id, e.JoiningDate, e.HrUserId })
            .ToListAsync(ct);

        if (employees.Count == 0) return 0;

        // Resolve per-org tracking start date (earliest AttendanceDate recorded in that organization)
        var hrOrgScopeCache = new Dictionary<int, HashSet<int>>();
        var orgFirstDateCache = new Dictionary<int, DateTime?>();

        async Task<DateTime?> GetOrgFirstAttendanceDateAsync(int empHrUserId)
        {
            if (orgFirstDateCache.TryGetValue(empHrUserId, out var cached))
                return cached;

            HashSet<int> scope;
            if (hrScopeIds != null && hrScopeIds.Contains(empHrUserId))
            {
                scope = hrScopeIds;
            }
            else if (!hrOrgScopeCache.TryGetValue(empHrUserId, out scope!))
            {
                scope = await ResolveOrgHrIdsForHrAsync(db, empHrUserId, ct);
                hrOrgScopeCache[empHrUserId] = scope;
            }

            var firstDate = await db.Attendances.AsNoTracking()
                .Where(a => a.AttendanceDate >= MinAttendanceDate
                    && a.Employee != null
                    && (scope.Count > 0 ? scope.Contains(a.Employee.HrUserId) : a.Employee.HrUserId == empHrUserId))
                .Select(a => (DateTime?)a.AttendanceDate)
                .MinAsync(ct);

            var normalized = firstDate?.Date;
            foreach (var sid in scope)
            {
                orgFirstDateCache[sid] = normalized;
            }
            orgFirstDateCache[empHrUserId] = normalized;
            return normalized;
        }

        var empIds = employees.Select(e => e.Id).ToList();
        var rangeEndExclusive = effectiveEnd.AddDays(1);

        var existingAttendanceDates = await db.Attendances.AsNoTracking()
            .Where(a => empIds.Contains(a.EmployeeId)
                && a.AttendanceDate >= effectiveStart
                && a.AttendanceDate < rangeEndExclusive)
            .Select(a => new { a.EmployeeId, a.AttendanceDate })
            .ToListAsync(ct);

        var existingKeys = new HashSet<(int EmployeeId, DateTime Date)>(
            existingAttendanceDates.Select(x => (x.EmployeeId, x.AttendanceDate.Date)));

        var approvedLeaves = await db.LeaveRequests.AsNoTracking()
            .Where(l => empIds.Contains(l.EmployeeId)
                && l.Status == DomainStatusNames.LeaveApproved
                && l.FromDate < rangeEndExclusive
                && l.ToDate >= effectiveStart)
            .Select(l => new { l.EmployeeId, l.FromDate, l.ToDate })
            .ToListAsync(ct);

        var approvedLeaveKeys = new HashSet<(int EmployeeId, DateTime Date)>();
        foreach (var lv in approvedLeaves)
        {
            var s = lv.FromDate.Date < effectiveStart ? effectiveStart : lv.FromDate.Date;
            var e = lv.ToDate.Date > effectiveEnd ? effectiveEnd : lv.ToDate.Date;
            for (var d = s; d <= e; d = d.AddDays(1))
            {
                approvedLeaveKeys.Add((lv.EmployeeId, d));
            }
        }

        var desktopKeys = new HashSet<(int EmployeeId, DateTime Date)>();
        try
        {
            var dLogs = await db.DesktopWorkLogs.AsNoTracking()
                .Where(w => empIds.Contains(w.EmployeeId)
                    && w.WorkDate >= effectiveStart
                    && w.WorkDate < rangeEndExclusive)
                .Select(w => new { w.EmployeeId, w.WorkDate })
                .ToListAsync(ct);
            foreach (var dl in dLogs)
            {
                desktopKeys.Add((dl.EmployeeId, dl.WorkDate.Date));
            }
        }
        catch
        {
            // DesktopWorkLogs table may not exist yet on minimal schemas
        }

        var allHrIdsForHolidays = employees.Select(e => e.HrUserId).Distinct().ToHashSet();
        if (hrScopeIds != null)
        {
            foreach (var hid in hrScopeIds) allHrIdsForHolidays.Add(hid);
        }

        var holidays = await db.CompanyEvents.AsNoTracking()
            .Where(ev => ev.EventType == "Holiday"
                && ev.EventDate >= effectiveStart
                && ev.EventDate < rangeEndExclusive
                && (!ev.HrUserId.HasValue || allHrIdsForHolidays.Contains(ev.HrUserId.Value)))
            .Select(ev => new { ev.EventDate, ev.HrUserId })
            .ToListAsync(ct);

        var globalHolidayDates = holidays.Where(h => !h.HrUserId.HasValue).Select(h => h.EventDate.Date).ToHashSet();
        var orgHolidayKeys = holidays
            .Where(h => h.HrUserId.HasValue)
            .Select(h => (h.HrUserId!.Value, h.EventDate.Date))
            .ToHashSet();

        var toInsert = new List<Attendance>();
        foreach (var emp in employees)
        {
            var orgFirstDate = await GetOrgFirstAttendanceDateAsync(emp.HrUserId);
            if (!orgFirstDate.HasValue) continue;

            var start = effectiveStart;
            if (emp.JoiningDate.Date > start) start = emp.JoiningDate.Date;
            if (orgFirstDate.Value > start) start = orgFirstDate.Value;
            if (start > effectiveEnd) continue;

            hrOrgScopeCache.TryGetValue(emp.HrUserId, out var empScope);

            for (var d = start; d <= effectiveEnd; d = d.AddDays(1))
            {
                if (d.DayOfWeek == DayOfWeek.Sunday) continue;
                if (globalHolidayDates.Contains(d)) continue;
                if (orgHolidayKeys.Contains((emp.HrUserId, d))) continue;
                if (empScope != null && empScope.Any(hid => orgHolidayKeys.Contains((hid, d)))) continue;

                var key = (emp.Id, d);
                if (!existingKeys.Add(key)) continue;
                if (approvedLeaveKeys.Contains(key)) continue;
                if (desktopKeys.Contains(key)) continue;

                toInsert.Add(new Attendance
                {
                    EmployeeId = emp.Id,
                    AttendanceDate = d,
                    Status = DomainStatusNames.AttendanceAbsent,
                    PunchSource = "System Auto",
                    Remarks = "Auto-marked Absent (no punch recorded)"
                });
            }
        }

        if (toInsert.Count == 0) return 0;

        try
        {
            db.Attendances.AddRange(toInsert);
            await db.SaveChangesAsync(ct);
            return toInsert.Count;
        }
        catch (DbUpdateException)
        {
            // Concurrent request may have inserted the same (EmployeeId, AttendanceDate); ignore cleanly.
            foreach (var item in toInsert)
            {
                db.Entry(item).State = EntityState.Detached;
            }
            return 0;
        }
    }

    /// <summary>
    /// Returns in-memory virtual Absent rows for today (prior to office shift cutoff)
    /// for active employees who have not punched in yet and are not on approved leave or holiday.
    /// </summary>
    public static async Task<List<Attendance>> GetTodayPendingAbsentsAsync(
        AppDbContext? db,
        DateTime today,
        HashSet<int>? hrScopeIds = null,
        IEnumerable<int>? excludedEmployeeIds = null,
        CancellationToken ct = default)
    {
        var result = new List<Attendance>();
        if (db == null) return result;

        today = today.Date;
        if (today < MinAttendanceDate || today.DayOfWeek == DayOfWeek.Sunday)
        {
            return result;
        }

        var tomorrow = today.AddDays(1);
        var empQuery = db.Employees.AsNoTracking()
            .Where(e => e.IsActive && e.JoiningDate < tomorrow);

        if (hrScopeIds != null && hrScopeIds.Count > 0)
        {
            empQuery = empQuery.Where(e => hrScopeIds.Contains(e.HrUserId));
        }

        var employees = await empQuery
            .OrderBy(e => e.FirstName)
            .ToListAsync(ct);

        if (employees.Count == 0) return result;

        var empIds = employees.Select(e => e.Id).ToList();
        var allHrIds = employees.Select(e => e.HrUserId).Distinct().ToHashSet();
        if (hrScopeIds != null)
        {
            foreach (var hid in hrScopeIds) allHrIds.Add(hid);
        }

        bool isHoliday = await db.CompanyEvents.AsNoTracking()
            .AnyAsync(ev => ev.EventType == "Holiday"
                && ev.EventDate >= today
                && ev.EventDate < tomorrow
                && (!ev.HrUserId.HasValue || allHrIds.Contains(ev.HrUserId.Value)), ct);
        if (isHoliday) return result;

        var recordedEmpIds = (await db.Attendances.AsNoTracking()
            .Where(a => empIds.Contains(a.EmployeeId) && a.AttendanceDate >= today && a.AttendanceDate < tomorrow)
            .Select(a => a.EmployeeId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

        if (excludedEmployeeIds != null)
        {
            foreach (var eid in excludedEmployeeIds) recordedEmpIds.Add(eid);
        }

        var approvedLeaveEmpIds = (await db.LeaveRequests.AsNoTracking()
            .Where(l => empIds.Contains(l.EmployeeId)
                && l.Status == DomainStatusNames.LeaveApproved
                && l.FromDate < tomorrow
                && l.ToDate >= today)
            .Select(l => l.EmployeeId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

        var desktopEmpIds = new HashSet<int>();
        try
        {
            var dList = await db.DesktopWorkLogs.AsNoTracking()
                .Where(w => empIds.Contains(w.EmployeeId) && w.WorkDate >= today && w.WorkDate < tomorrow)
                .Select(w => w.EmployeeId)
                .Distinct()
                .ToListAsync(ct);
            foreach (var eid in dList) desktopEmpIds.Add(eid);
        }
        catch
        {
            // DesktopWorkLogs table may not exist yet on minimal schemas
        }

        foreach (var emp in employees)
        {
            if (recordedEmpIds.Contains(emp.Id)) continue;
            if (approvedLeaveEmpIds.Contains(emp.Id)) continue;
            if (desktopEmpIds.Contains(emp.Id)) continue;

            result.Add(new Attendance
            {
                EmployeeId = emp.Id,
                Employee = emp,
                AttendanceDate = today,
                Status = DomainStatusNames.AttendanceAbsent,
                PunchSource = "System Auto",
                Remarks = "Not punched in yet (Today)"
            });
        }

        return result;
    }
}
