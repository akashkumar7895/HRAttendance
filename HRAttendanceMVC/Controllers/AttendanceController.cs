using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Helpers;
using HRAttendanceMVC.Infrastructure.Data;
using HRAttendanceMVC.Services.Biometric;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Admin,HR,Employee")]
[RequirePermission(PermissionConstants.Attendance)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AttendanceController : Controller
{
    private readonly IAttendanceService _attendanceService;
    private readonly IEmployeeService _employeeService;
    private readonly AppDbContext _db;
    private readonly ISystemSettingService? _systemSettingService;
    private readonly TimeProvider _timeProvider;
    private readonly IAuditLogService? _auditLogService;
    private readonly BiometricLiveService? _biometricService;
    private readonly IServiceProvider? _serviceProvider;

    public AttendanceController(
        IAttendanceService attendanceService,
        IEmployeeService employeeService,
        AppDbContext db,
        ISystemSettingService? systemSettingService = null,
        TimeProvider? timeProvider = null,
        IAuditLogService? auditLogService = null,
        BiometricLiveService? biometricService = null,
        IServiceProvider? serviceProvider = null)
    {
        _attendanceService = attendanceService;
        _employeeService = employeeService;
        _db = db;
        _systemSettingService = systemSettingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _auditLogService = auditLogService;
        _biometricService = biometricService;
        _serviceProvider = serviceProvider;
    }

    // Company formation year floor: records prior to 01-01-2022 cannot be accessed.
    private static readonly DateTime MinAttendanceDate = new(2022, 1, 1);

    // ---------- helpers ----------
    private bool IsEmployeeRole => User.IsInRole("Employee");
    private bool IsSuperAdmin => User.IsInRole("SuperAdmin");
    private int CurrentActorUserId =>
        int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
    private int CurrentHrUserId => PermissionConstants.GetOrganizationScopeId(User) ?? 0;
    private int? EffectiveHrScopeId => (!IsSuperAdmin && !IsEmployeeRole) ? PermissionConstants.GetOrganizationScopeId(User) : null;

    private async Task<HashSet<int>> GetAllowedHrScopeIdsAsync()
    {
        var ids = new HashSet<int>();
        if (IsSuperAdmin || IsEmployeeRole)
        {
            return ids;
        }

        if (CurrentHrUserId > 0)
        {
            ids.Add(CurrentHrUserId);
        }

        if (CurrentActorUserId > 0)
        {
            ids.Add(CurrentActorUserId);
        }

        if (CurrentHrUserId > 0)
        {
            var orgHrIds = await _db.Users.AsNoTracking()
                .Where(u => u.Role == "HR"
                    && (u.OrganizationAdminId == CurrentHrUserId
                        || (u.OrganizationAdminId == null && u.CreatedByUserId == CurrentHrUserId)))
                .Select(u => u.Id)
                .ToListAsync();

            foreach (var hrId in orgHrIds)
            {
                ids.Add(hrId);
            }
        }

        return ids;
    }

    private async Task<bool> IsEmployeeInHrScopeAsync(int employeeId, HashSet<int>? allowedHrIds = null)
    {
        if (IsSuperAdmin) return true;
        allowedHrIds ??= await GetAllowedHrScopeIdsAsync();
        if (allowedHrIds.Count == 0) return true;

        var myId = await GetMyEmployeeIdAsync();
        if (myId.HasValue && employeeId == myId.Value) return true;

        var emp = await _employeeService.GetEmployeeByIdAsync(employeeId);
        return emp != null && allowedHrIds.Contains(emp.HrUserId);
    }

    private async Task<TimeSpan> GetOfficeEndTimeAsync()
    {
        var shiftEndStr = _systemSettingService != null
            ? (await _systemSettingService.GetSettingsAsync()).DefaultShiftEnd
            : (await _db.SystemSettings.AsNoTracking().FirstOrDefaultAsync())?.DefaultShiftEnd;

        return TimeSpan.TryParse(shiftEndStr, out var parsed) ? parsed : new TimeSpan(18, 30, 0);
    }

    private bool IsAfterOfficeCutoff(DateTime attendanceDate, TimeSpan officeEndTime)
    {
        var now = TimeHelper.NowFrom(_timeProvider);
        var date = attendanceDate.Date;
        return date < now.Date || (date == now.Date && now.TimeOfDay > officeEndTime);
    }

    private bool CanEmployeeModify(Attendance item, TimeSpan officeEndTime, bool isDelete)
    {
        return !isDelete && item.AllowEmployeeEdit;
    }

    private async Task<int?> GetMyEmployeeIdAsync()
    {
        var email = User.FindFirst(ClaimTypes.Email)?.Value ?? "";
        if (string.IsNullOrWhiteSpace(email)) return null;

        var emp = await _db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Email.ToLower() == email.ToLower().Trim());
        if (emp == null && User.IsInRole("HR") && CurrentActorUserId > 0)
        {
            var orgId = PermissionConstants.GetOrganizationScopeId(User) ?? CurrentActorUserId;
            var name = User.FindFirst(ClaimTypes.Name)?.Value;
            emp = await _employeeService.EnsureEmployeeProfileForHrAsync(CurrentActorUserId, email, name, orgId);
        }
        return emp?.Id;
    }

    private async Task LoadEmployeesAsync()
    {
        if (IsEmployeeRole)
        {
            var myId = await GetMyEmployeeIdAsync();
            ViewBag.Employees = await _db.Employees.AsNoTracking()
                .Where(e => e.IsActive && e.Id == myId)
                .ToListAsync();
        }
        else if (IsSuperAdmin)
        {
            ViewBag.Employees = await _employeeService.GetActiveEmployeesAsync(null);
        }
        else
        {
            var allowedHrIds = await GetAllowedHrScopeIdsAsync();
            if (allowedHrIds.Count > 0)
            {
                ViewBag.Employees = await _db.Employees.AsNoTracking()
                    .Where(e => e.IsActive && allowedHrIds.Contains(e.HrUserId))
                    .OrderBy(e => e.FirstName)
                    .ToListAsync();
            }
            else
            {
                ViewBag.Employees = await _employeeService.GetActiveEmployeesAsync(EffectiveHrScopeId);
            }
        }
    }
    // ----------------------------------

    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> Index(DateTime? date, int? month, int? year, string? search, string? status, bool editedOnly = false, bool mine = false)
    {
        var now = TimeHelper.NowFrom(_timeProvider).Date;
        bool isPreFormationRequest = (date.HasValue && date.Value.Date < MinAttendanceDate)
            || (year.HasValue && year.Value < MinAttendanceDate.Year);

        if (isPreFormationRequest && TempData != null)
        {
            TempData["Error"] = "Attendance records before 01-01-2022 cannot be accessed.";
        }

        if (date.HasValue && date.Value.Date < MinAttendanceDate)
        {
            date = null;
        }

        int rawYear = year ?? (date?.Year ?? now.Year);
        int selectedYear = Math.Max(MinAttendanceDate.Year, rawYear);
        int selectedMonth = date.HasValue
            ? date.Value.Month
            : (month.HasValue && month.Value >= 0 && month.Value <= 12 ? month.Value : now.Month);

        var machineOnlyRows = new List<Attendance>();
        if (!isPreFormationRequest && _biometricService != null && _serviceProvider != null)
        {
            var bioOrgIds = IsSuperAdmin
                ? _biometricService.GetAllConfiguredOrgIds()
                : (CurrentHrUserId > 0 ? new List<int> { CurrentHrUserId } : new List<int>());

            bool includeUnmatched = !IsEmployeeRole && !mine && !editedOnly;
            foreach (var orgId in bioOrgIds)
            {
                var rows = await _biometricService.SyncAndGetUnmatchedHistoryAsync(
                    orgId,
                    _serviceProvider,
                    MinAttendanceDate,
                    selectedYear,
                    selectedMonth,
                    date,
                    includeUnmatchedRows: includeUnmatched);

                if (rows.Count > 0)
                {
                    machineOnlyRows.AddRange(rows);
                }
            }
        }

        HashSet<int> allowedHrIds = new();
        int? myEmpId = null;

        if (IsEmployeeRole)
        {
            myEmpId = await GetMyEmployeeIdAsync();
            if (!myEmpId.HasValue)
            {
                ViewBag.SelectedMonth = selectedMonth;
                ViewBag.SelectedYear = selectedYear;
                ViewBag.SelectedDate = date?.ToString("yyyy-MM-dd");
                ViewBag.Search = search ?? "";
                ViewBag.Status = status ?? "";
                ViewBag.TotalCount = 0;
                ViewBag.PresentCount = 0;
                ViewBag.AbsentCount = 0;
                return View(new List<Attendance>());
            }
        }
        else if (!IsSuperAdmin && (User.IsInRole("HR") || User.IsInRole("Admin")))
        {
            allowedHrIds = await GetAllowedHrScopeIdsAsync();
            if (mine)
            {
                myEmpId = await GetMyEmployeeIdAsync();
            }
        }

        var officeEndTime = await GetOfficeEndTimeAsync();
        if (!isPreFormationRequest)
        {
            var periodStart = date.HasValue
                ? date.Value.Date
                : (selectedMonth == 0
                    ? new DateTime(selectedYear, 1, 1)
                    : new DateTime(selectedYear, selectedMonth, 1));
            var periodEnd = date.HasValue
                ? date.Value.Date
                : (selectedMonth == 0
                    ? new DateTime(selectedYear, 12, 31)
                    : periodStart.AddMonths(1).AddDays(-1));

            await AttendanceAbsenceTracker.ReconcileMissingAbsencesAsync(
                _db,
                periodStart,
                periodEnd,
                TimeHelper.NowFrom(_timeProvider),
                officeEndTime,
                hrScopeIds: (IsEmployeeRole || mine || IsSuperAdmin) ? null : allowedHrIds,
                employeeId: (IsEmployeeRole || mine) ? myEmpId : null);
        }

        var query = _db.Attendances
            .Include(x => x.Employee)
            .AsNoTracking()
            .Where(x => x.AttendanceDate >= MinAttendanceDate);

        if (isPreFormationRequest)
        {
            query = query.Where(_ => false);
        }

        if (IsEmployeeRole)
        {
            query = query.Where(x => x.EmployeeId == myEmpId!.Value);
        }
        else if (!IsSuperAdmin && (User.IsInRole("HR") || User.IsInRole("Admin")))
        {
            if (allowedHrIds.Count > 0)
            {
                query = query.Where(x => x.Employee != null && allowedHrIds.Contains(x.Employee.HrUserId));
            }
            if (mine)
            {
                query = myEmpId.HasValue
                    ? query.Where(x => x.EmployeeId == myEmpId.Value)
                    : query.Where(_ => false);
            }
        }

        if (date.HasValue)
        {
            query = query.Where(x => x.AttendanceDate.Date == date.Value.Date);
            ViewBag.SelectedDate = date.Value.ToString("yyyy-MM-dd");
        }
        else if (selectedMonth == 0)
        {
            query = query.Where(x => x.AttendanceDate.Year == selectedYear);
            ViewBag.SelectedDate = null;
        }
        else
        {
            query = query.Where(x => x.AttendanceDate.Year == selectedYear && x.AttendanceDate.Month == selectedMonth);
            ViewBag.SelectedDate = null;
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(x => x.Status == status);
        }

        if (editedOnly && !IsEmployeeRole)
        {
            query = query.Where(x => x.IsEditedByEmployee);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(x =>
                (x.Employee != null && (
                    (x.Employee.FirstName + " " + x.Employee.LastName).ToLower().Contains(term) ||
                    x.Employee.Department.ToLower().Contains(term) ||
                    (x.PunchSource == DomainStatusNames.SourceBiometric
                        ? (x.Employee.EmployeeSerialNumber != null && x.Employee.EmployeeSerialNumber.ToLower().Contains(term))
                        : (x.Employee.EmployeeCode.ToLower().Contains(term) ||
                           (x.Employee.EmployeeSerialNumber != null && x.Employee.EmployeeSerialNumber.ToLower().Contains(term))))
                )) ||
                x.Status.ToLower().Contains(term) ||
                (x.Remarks != null && x.Remarks.ToLower().Contains(term))
            );
        }

        var list = await query
            .OrderByDescending(x => x.AttendanceDate)
            .ThenBy(x => x.Employee != null ? x.Employee.FirstName : "")
            .ToListAsync();

        var pendingTodayAbsents = new List<Attendance>();
        var nowIst = TimeHelper.NowFrom(_timeProvider);
        bool periodIncludesToday = !isPreFormationRequest
            && !editedOnly
            && !IsEmployeeRole
            && !mine
            && nowIst.TimeOfDay <= officeEndTime
            && (date.HasValue
                ? date.Value.Date == nowIst.Date
                : (selectedYear == nowIst.Year && (selectedMonth == 0 || selectedMonth == nowIst.Month)));

        if (periodIncludesToday)
        {
            var rawTodayPending = await AttendanceAbsenceTracker.GetTodayPendingAbsentsAsync(
                _db,
                nowIst.Date,
                hrScopeIds: IsSuperAdmin ? null : allowedHrIds,
                excludedEmployeeIds: machineOnlyRows.Where(m => m.EmployeeId > 0 && m.AttendanceDate.Date == nowIst.Date).Select(m => m.EmployeeId));

            foreach (var item in rawTodayPending)
            {
                if (!list.Any(existing => existing.EmployeeId == item.EmployeeId && existing.AttendanceDate.Date == nowIst.Date))
                {
                    pendingTodayAbsents.Add(item);
                }
            }
        }

        if (!isPreFormationRequest && (machineOnlyRows.Count > 0 || pendingTodayAbsents.Count > 0))
        {
            IEnumerable<Attendance> extraRows = machineOnlyRows.Concat(pendingTodayAbsents);
            if (!string.IsNullOrWhiteSpace(status))
            {
                extraRows = extraRows.Where(x => string.Equals(x.Status, status, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                extraRows = extraRows.Where(x =>
                    (x.Employee != null && (
                        ($"{x.Employee.FirstName} {x.Employee.LastName}").ToLower().Contains(term) ||
                        x.Employee.EmployeeCode.ToLower().Contains(term) ||
                        (!string.IsNullOrWhiteSpace(x.Employee.EmployeeSerialNumber) && x.Employee.EmployeeSerialNumber.ToLower().Contains(term)) ||
                        x.Employee.Department.ToLower().Contains(term)
                    )) ||
                    x.Status.ToLower().Contains(term) ||
                    (x.Remarks != null && x.Remarks.ToLower().Contains(term)));
            }

            list.AddRange(extraRows);
            list = list
                .OrderByDescending(x => x.AttendanceDate)
                .ThenBy(x => x.Employee != null ? x.Employee.FirstName : "")
                .ToList();
        }

        ViewBag.SelectedMonth = selectedMonth;
        ViewBag.SelectedYear = selectedYear;
        ViewBag.Search = search ?? "";
        ViewBag.Status = status ?? "";

        ViewBag.TotalCount = list.Count;
        ViewBag.PresentCount = (IsEmployeeRole || mine)
            ? list.Count(x => x.Status == "Present")
            : list.Where(x => x.Status == "Present")
                .Select(x => x.EmployeeId > 0
                    ? $"id:{x.EmployeeId}"
                    : $"bio:{(x.Employee?.EmployeeSerialNumber ?? x.Employee?.FullName ?? x.Employee?.EmployeeCode ?? "").Trim().ToLowerInvariant()}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
        ViewBag.AbsentCount = list.Count(x => x.Status == "Absent");

        var dailyQuery = _db.Attendances
            .Include(x => x.Employee)
            .AsNoTracking()
            .Where(x => x.AttendanceDate >= MinAttendanceDate
                && x.AttendanceDate.Year == selectedYear
                && (selectedMonth == 0 || x.AttendanceDate.Month == selectedMonth));

        if (isPreFormationRequest)
        {
            dailyQuery = dailyQuery.Where(_ => false);
        }

        if (IsEmployeeRole || mine)
        {
            dailyQuery = dailyQuery.Where(x => x.EmployeeId == (myEmpId ?? 0));
        }
        else if (!IsSuperAdmin && allowedHrIds.Count > 0)
        {
            dailyQuery = dailyQuery.Where(x => x.Employee != null && allowedHrIds.Contains(x.Employee.HrUserId));
        }

        var dailyCounts = await dailyQuery
            .GroupBy(x => x.AttendanceDate.Date)
            .Select(g => new
            {
                Date = g.Key,
                Present = g.Count(x => x.Status == "Present"),
                Absent = g.Count(x => x.Status == "Absent")
            })
            .ToDictionaryAsync(x => x.Date, x => (x.Present, x.Absent));

        if (pendingTodayAbsents.Count > 0)
        {
            if (dailyCounts.TryGetValue(nowIst.Date, out var cur))
            {
                dailyCounts[nowIst.Date] = (cur.Present, cur.Absent + pendingTodayAbsents.Count);
            }
            else
            {
                dailyCounts[nowIst.Date] = (0, pendingTodayAbsents.Count);
            }
        }

        ViewBag.DailyCounts = dailyCounts;
        ViewBag.OfficeEndTime = officeEndTime;
        ViewBag.ServerNow = TimeHelper.NowFrom(_timeProvider);
        ViewBag.EditedOnly = editedOnly;
        ViewBag.EmployeeEditedCount = list.Count(x => x.IsEditedByEmployee);

        var desktopWorkLogsByKey = new Dictionary<(int EmployeeId, DateTime Date), HRAttendanceMVC.Domain.Entities.DesktopWorkLog>();
        var sqlEmpIds = list.Where(x => x.EmployeeId > 0).Select(x => x.EmployeeId).Distinct().ToList();
        if (sqlEmpIds.Count > 0)
        {
            try
            {
                var minPeriodDate = list.Min(x => x.AttendanceDate.Date);
                var maxPeriodDate = list.Max(x => x.AttendanceDate.Date);
                var dLogs = await _db.DesktopWorkLogs
                    .AsNoTracking()
                    .Where(w => sqlEmpIds.Contains(w.EmployeeId)
                        && w.WorkDate >= minPeriodDate
                        && w.WorkDate <= maxPeriodDate)
                    .ToListAsync();
                foreach (var dl in dLogs)
                {
                    desktopWorkLogsByKey[(dl.EmployeeId, dl.WorkDate.Date)] = dl;
                }
            }
            catch
            {
                // DesktopWorkLogs table may not exist yet
            }
        }
        ViewBag.DesktopWorkLogsByKey = desktopWorkLogsByKey;

        var policyOrgId = CurrentHrUserId > 0 ? CurrentHrUserId : CurrentActorUserId;
        var orgModes = IsEmployeeRole && myEmpId.HasValue
            ? await OrganizationAttendancePolicyHelper.GetModesForEmployeeAsync(_db, myEmpId.Value)
            : await OrganizationAttendancePolicyHelper.GetModesForOrgAsync(_db, policyOrgId);
        ViewBag.AllowEmployeeBiometric = orgModes.AllowBiometric;
        ViewBag.AllowEmployeeWebPunch = orgModes.AllowWebPunch;
        ViewBag.AllowEmployeeDesktop = orgModes.AllowDesktop;

        return View(list);
    }

    [Authorize(Roles = "Admin,HR")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> ToggleEmployeeAttendanceMode(string mode, bool enabled, string? returnUrl = null)
    {
        var scopeId = CurrentHrUserId > 0 ? CurrentHrUserId : CurrentActorUserId;
        var orgAdminId = await OrganizationAttendancePolicyHelper.ResolveOrgAdminUserIdAsync(_db, scopeId);
        var orgUser = await _db.Users.FirstOrDefaultAsync(u => u.Id == orgAdminId);

        if (orgUser == null)
        {
            if (IsAjaxRequest())
                return Json(new { success = false, message = "Organization account not found." });
            TempData["Error"] = "Organization account not found.";
            return RedirectToAction(nameof(Index));
        }

        string modeLabel;
        switch ((mode ?? "").Trim().ToLowerInvariant())
        {
            case "biometric":
                orgUser.AllowEmployeeBiometric = enabled;
                modeLabel = "Biometric Machine";
                break;
            case "web":
            case "webportal":
                orgUser.AllowEmployeeWebPunch = enabled;
                modeLabel = "Web Portal Punch In/Out";
                break;
            case "desktop":
                orgUser.AllowEmployeeDesktop = enabled;
                modeLabel = "Desktop App";
                break;
            default:
                if (IsAjaxRequest())
                    return BadRequest(new { success = false, message = "Invalid attendance mode." });
                TempData["Error"] = "Invalid attendance mode.";
                return RedirectToAction(nameof(Index));
        }

        await _db.SaveChangesAsync();

        var msg = $"{modeLabel} {(enabled ? "enabled" : "disabled")} for employees.";
        if (_auditLogService != null)
        {
            await _auditLogService.LogAsync(
                "EmployeeAttendanceModeToggled",
                userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
                actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                entityType: "Organization",
                entityId: orgUser.Id.ToString(),
                details: msg);
        }

        if (IsAjaxRequest())
        {
            return Json(new
            {
                success = true,
                message = msg,
                allowBiometric = orgUser.AllowEmployeeBiometric,
                allowWebPunch = orgUser.AllowEmployeeWebPunch,
                allowDesktop = orgUser.AllowEmployeeDesktop
            });
        }

        TempData["Success"] = msg;
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = "Admin,HR")]
    [HttpGet]
    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> DesktopActivity(DateTime? date = null)
    {
        var targetDate = (date ?? TimeHelper.NowFrom(_timeProvider).Date).Date;
        if (targetDate < MinAttendanceDate)
        {
            targetDate = MinAttendanceDate;
        }

        var allowedHrIds = await GetAllowedHrScopeIdsAsync();
        var empQuery = _db.Employees.AsNoTracking().Where(e => e.IsActive);
        if (!IsSuperAdmin && allowedHrIds.Count > 0)
        {
            empQuery = empQuery.Where(e => allowedHrIds.Contains(e.HrUserId));
        }
        var employees = await empQuery.OrderBy(e => e.FirstName).ThenBy(e => e.LastName).ToListAsync();
        var empIds = employees.Select(e => e.Id).ToList();

        var attByEmp = new Dictionary<int, Attendance>();
        if (empIds.Count > 0)
        {
            var atts = await _db.Attendances
                .AsNoTracking()
                .Where(a => empIds.Contains(a.EmployeeId) && a.AttendanceDate == targetDate)
                .ToListAsync();
            foreach (var a in atts) attByEmp[a.EmployeeId] = a;
        }

        var dLogByEmp = new Dictionary<int, HRAttendanceMVC.Domain.Entities.DesktopWorkLog>();
        if (empIds.Count > 0)
        {
            try
            {
                var dLogs = await _db.DesktopWorkLogs
                    .AsNoTracking()
                    .Where(w => empIds.Contains(w.EmployeeId) && w.WorkDate == targetDate)
                    .ToListAsync();
                foreach (var dl in dLogs) dLogByEmp[dl.EmployeeId] = dl;
            }
            catch
            {
                // DesktopWorkLogs table may not exist yet
            }
        }

        var staleCutoffUtc = DateTime.UtcNow.AddMinutes(-5);
        var rows = employees.Select(emp =>
        {
            attByEmp.TryGetValue(emp.Id, out var att);
            dLogByEmp.TryGetValue(emp.Id, out var dl);

            string effectiveState = "Not Started";
            if (dl != null)
            {
                bool isStaleLive = (dl.CurrentState == "Working" || dl.CurrentState == "OnBreak" || dl.CurrentState == "Idle")
                    && dl.LastEventUtc < staleCutoffUtc;
                effectiveState = isStaleLive ? "Offline" : dl.CurrentState;
            }

            return new HRAttendanceMVC.Models.DesktopActivityRowViewModel
            {
                EmployeeId = emp.Id,
                EmployeeCode = emp.EmployeeCode,
                EmployeeName = emp.FullName,
                Department = emp.Department,
                Designation = emp.Designation,
                OfficeCheckIn = att?.CheckIn,
                OfficeCheckOut = att?.CheckOut,
                OfficePunchSource = att?.PunchSource,
                HasDesktopLog = dl != null,
                DesktopState = effectiveState,
                FirstLoginTime = dl?.FirstLoginTime,
                LastActivityTime = dl?.LastActivityTime,
                ClockOutTime = dl?.ClockOutTime,
                ActiveSeconds = dl?.ActiveSeconds ?? 0,
                BreakSeconds = dl?.BreakSeconds ?? 0,
                IdleSeconds = dl?.IdleSeconds ?? 0,
                DeviceName = dl?.LastDeviceName,
                LastEventUtc = dl?.LastEventUtc
            };
        }).ToList();

        var orgModes = await OrganizationAttendancePolicyHelper.GetModesForOrgAsync(_db, CurrentHrUserId > 0 ? CurrentHrUserId : CurrentActorUserId);
        ViewBag.SelectedDate = targetDate;
        ViewBag.ServerNow = TimeHelper.NowFrom(_timeProvider);
        ViewBag.AllowEmployeeDesktop = orgModes.AllowDesktop;
        return View(rows);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin,HR")]
    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> SyncBiometric()
    {
        var orgModes = await OrganizationAttendancePolicyHelper.GetModesForOrgAsync(_db, CurrentHrUserId > 0 ? CurrentHrUserId : CurrentActorUserId);
        if (!orgModes.AllowBiometric)
        {
            TempData["Error"] = "Biometric Machine is currently disabled for employees. Turn on the Biometric Machine toggle first.";
            return RedirectToAction(nameof(Index));
        }

        if (_biometricService != null && _serviceProvider != null && CurrentHrUserId > 0)
        {
            var httpPort = HttpContext?.Connection.LocalPort is > 0 ? HttpContext.Connection.LocalPort : 5000;
            var payload = await _biometricService.SyncOrgMachinesAsync(CurrentHrUserId, httpPort, _serviceProvider);
            if (payload.RequireSetup || payload.Machines.Count == 0)
            {
                TempData["Error"] = "No biometric machines configured. Please add a machine in Biometric Live Data.";
            }
            else
            {
                TempData["Success"] = $"Biometric machine synced! {payload.Punches.Count} punch log(s) fetched.";
            }
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> ExportCsv(DateTime? fromDate, DateTime? toDate, string? search, string? status)
    {
        if ((fromDate.HasValue && fromDate.Value.Date < MinAttendanceDate)
            || (toDate.HasValue && toDate.Value.Date < MinAttendanceDate))
        {
            if (TempData != null)
            {
                TempData["Error"] = "Attendance records before 01-01-2022 cannot be accessed.";
            }
            return RedirectToAction(nameof(Index), new { search, status });
        }

        var today = TimeHelper.NowFrom(_timeProvider).Date;
        var start = (fromDate ?? new DateTime(today.Year, today.Month, 1)).Date;
        if (start < MinAttendanceDate)
        {
            start = MinAttendanceDate;
        }
        var end = (toDate ?? today).Date;
        if (end < MinAttendanceDate)
        {
            end = MinAttendanceDate;
        }
        if (end < start)
        {
            (start, end) = (end, start);
        }
        var endExclusive = end.AddDays(1);

        int? exportMyId = null;
        HashSet<int>? exportHrIds = null;
        if (IsEmployeeRole)
        {
            exportMyId = await GetMyEmployeeIdAsync();
        }
        else if (!IsSuperAdmin)
        {
            exportHrIds = await GetAllowedHrScopeIdsAsync();
        }

        if (!IsEmployeeRole || exportMyId.HasValue)
        {
            await AttendanceAbsenceTracker.ReconcileMissingAbsencesAsync(
                _db,
                start,
                end,
                TimeHelper.NowFrom(_timeProvider),
                await GetOfficeEndTimeAsync(),
                hrScopeIds: exportHrIds,
                employeeId: exportMyId);
        }

        var query = _db.Attendances
            .Include(x => x.Employee)
            .AsNoTracking()
            .Where(x => x.AttendanceDate >= MinAttendanceDate
                && x.AttendanceDate >= start
                && x.AttendanceDate < endExclusive);

        if (IsEmployeeRole)
        {
            if (!exportMyId.HasValue)
            {
                query = query.Where(_ => false);
            }
            else
            {
                query = query.Where(x => x.EmployeeId == exportMyId.Value);
            }
        }
        else if (!IsSuperAdmin)
        {
            if (exportHrIds != null && exportHrIds.Count > 0)
            {
                query = query.Where(x => x.Employee != null && exportHrIds.Contains(x.Employee.HrUserId));
            }
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(x => x.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(x =>
                (x.Employee != null && (
                    (x.Employee.FirstName + " " + x.Employee.LastName).ToLower().Contains(term) ||
                    x.Employee.EmployeeCode.ToLower().Contains(term) ||
                    x.Employee.Department.ToLower().Contains(term)
                )) ||
                x.Status.ToLower().Contains(term) ||
                (x.Remarks != null && x.Remarks.ToLower().Contains(term)));
        }

        var rows = await query
            .OrderByDescending(x => x.AttendanceDate)
            .ThenBy(x => x.Employee != null ? x.Employee.FirstName : "")
            .ToListAsync();

        var headers = new[]
        {
            "Employee Code", "Employee Name", "Department",
            "Attendance Date", "Status", "Check In", "Check Out", "Total Work", "Punch Source", "Remarks"
        };

        var nowIst = TimeHelper.NowFrom(_timeProvider);
        var csvBytes = Helpers.CsvExportHelper.BuildCsv(rows, headers, x => new[]
        {
            x.Employee?.EmployeeCode ?? "",
            x.Employee?.FullName ?? "",
            x.Employee?.Department ?? "",
            // Leading space keeps dates as text in Excel so narrow default columns do not render "########".
            " " + x.AttendanceDate.ToString("dd-MM-yyyy"),
            x.Status,
            TimeHelper.Format12(x.CheckIn) ?? "",
            TimeHelper.Format12(x.CheckOut) ?? "",
            FormatTotalWork(x, nowIst.Date, nowIst.TimeOfDay),
            string.IsNullOrWhiteSpace(x.PunchSource) ? "Web Portal" : x.PunchSource,
            x.Remarks ?? ""
        });

        var fileName = $"Attendance_{start:yyyy-MM-dd}_to_{end:yyyy-MM-dd}.csv";
        return File(csvBytes, "text/csv; charset=utf-8", fileName);
    }

    private static string FormatTotalWork(Attendance att, DateTime today, TimeSpan nowTime)
    {
        if (!att.CheckIn.HasValue || (!att.CheckOut.HasValue && att.AttendanceDate.Date != today))
        {
            return "-";
        }

        var effEnd = att.CheckOut.HasValue
            ? att.CheckOut.Value
            : (att.IsOnBreak && att.BreakStartTime.HasValue ? att.BreakStartTime.Value : nowTime);

        var netSeconds = Math.Max(0, (int)(effEnd - att.CheckIn.Value).TotalSeconds - att.TotalBreakSeconds);
        var span = TimeSpan.FromSeconds(netSeconds);
        return $"{(int)span.TotalHours:D2}h {span.Minutes:D2}m {span.Seconds:D2}s";
    }

    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Create(DateTime? date, int? employeeId)
    {
        await LoadEmployeesAsync();

        var targetDate = (date ?? TimeHelper.NowFrom(_timeProvider)).Date;
        int? targetEmpId = null;

        if (IsEmployeeRole)
        {
            targetEmpId = await GetMyEmployeeIdAsync();
        }
        else if (employeeId.HasValue)
        {
            targetEmpId = employeeId.Value;
        }
        else
        {
            // For HR, check if HR's own employee ID exists, or default to first employee in list
            var myEmpId = await GetMyEmployeeIdAsync();
            if (myEmpId.HasValue)
            {
                targetEmpId = myEmpId.Value;
            }
            else
            {
                var employees = ViewBag.Employees as IEnumerable<Employee>;
                targetEmpId = employees?.FirstOrDefault()?.Id;
            }
        }

        Attendance? model = null;
        if (targetEmpId.HasValue)
        {
            model = await _attendanceService.GetAttendanceByEmployeeAndDateAsync(targetEmpId.Value, targetDate);
        }

        if (model == null)
        {
            model = new Attendance
            {
                AttendanceDate = targetDate,
                Status = "Present"
            };
            if (targetEmpId.HasValue) model.EmployeeId = targetEmpId.Value;
        }

        ViewBag.IsExistingRecord = (model.Id > 0);
        if (targetEmpId.HasValue)
        {
            ViewBag.TodayAttendance = await _attendanceService.GetTodayAttendanceAsync(targetEmpId.Value);
        }

        var createModes = IsEmployeeRole && targetEmpId.HasValue
            ? await OrganizationAttendancePolicyHelper.GetModesForEmployeeAsync(_db, targetEmpId.Value)
            : await OrganizationAttendancePolicyHelper.GetModesForOrgAsync(_db, CurrentHrUserId > 0 ? CurrentHrUserId : CurrentActorUserId);
        ViewBag.AllowEmployeeWebPunch = createModes.AllowWebPunch;
        ViewBag.AllowEmployeeBiometric = createModes.AllowBiometric;
        ViewBag.AllowEmployeeDesktop = createModes.AllowDesktop;

        if (IsEmployeeRole && !targetEmpId.HasValue)
        {
            ViewBag.RecentLogs = new List<Attendance>();
        }
        else if (IsEmployeeRole)
        {
            ViewBag.RecentLogs = await _attendanceService.GetRecentLogsAsync(targetEmpId, null, 30);
        }
        else
        {
            var allowedHrIds = await GetAllowedHrScopeIdsAsync();
            if (!IsSuperAdmin && allowedHrIds.Count > 0)
            {
                ViewBag.RecentLogs = await _db.Attendances
                    .AsNoTracking()
                    .Include(x => x.Employee)
                    .Where(x => x.Employee != null && allowedHrIds.Contains(x.Employee.HrUserId))
                    .OrderByDescending(x => x.AttendanceDate)
                    .ThenByDescending(x => x.CheckIn)
                    .Take(30)
                    .ToListAsync();
            }
            else
            {
                ViewBag.RecentLogs = await _attendanceService.GetRecentLogsAsync(null, EffectiveHrScopeId, 30);
            }
        }

        return View(model);
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Create(Attendance attendance)
    {
        if (IsEmployeeRole)
        {
            var myId = await GetMyEmployeeIdAsync();
            if (!myId.HasValue) return NotFound();
            attendance.EmployeeId = myId.Value;
            ModelState.Remove(nameof(Attendance.EmployeeId));
        }
        else if (!IsSuperAdmin && !await IsEmployeeInHrScopeAsync(attendance.EmployeeId))
        {
            ModelState.AddModelError(nameof(Attendance.EmployeeId), "Selected employee is not assigned to your account.");
        }

        if (!ModelState.IsValid)
        {
            await LoadEmployeesAsync();             
            return View(attendance);
        }

        // Always normalize date to .Date (no time part)
        attendance.AttendanceDate = attendance.AttendanceDate.Date;

        // Upsert: If attendance already exists for this employee and date, update it seamlessly
        var existing = await _attendanceService.GetAttendanceByEmployeeAndDateAsync(attendance.EmployeeId, attendance.AttendanceDate);
        if (existing == null && IsEmployeeRole)
        {
            var empModes = await OrganizationAttendancePolicyHelper.GetModesForEmployeeAsync(_db, attendance.EmployeeId);
            if (!empModes.AllowWebPunch)
            {
                ModelState.AddModelError(string.Empty, "Web Portal Punch In/Out is currently disabled by Admin/HR.");
                await LoadEmployeesAsync();
                ViewBag.AllowEmployeeWebPunch = false;
                ViewBag.AllowEmployeeBiometric = empModes.AllowBiometric;
                ViewBag.AllowEmployeeDesktop = empModes.AllowDesktop;
                return View(attendance);
            }
        }
        if (existing != null)
        {
            if (IsEmployeeRole)
            {
                var officeEndTime = await GetOfficeEndTimeAsync();
                if (!CanEmployeeModify(existing, officeEndTime, isDelete: false))
                {
                    ModelState.AddModelError(string.Empty, "You cannot edit attendance until HR grants edit permission.");
                    ViewBag.IsExistingRecord = true;
                    await LoadEmployeesAsync();
                    return View(attendance);
                }
            }

            existing.Status = attendance.Status;
            if (attendance.Status == "Absent")
            {
                existing.CheckIn = null;
                existing.CheckOut = null;
            }
            else
            {
                if (attendance.CheckIn.HasValue) existing.CheckIn = attendance.CheckIn;
                if (attendance.CheckOut.HasValue) existing.CheckOut = attendance.CheckOut;
            }

            if (!string.IsNullOrWhiteSpace(attendance.Remarks))
            {
                existing.Remarks = attendance.Remarks;
            }

            var updateResult = await _attendanceService.UpdateAttendanceAsync(existing.Id, existing, editedByEmployee: IsEmployeeRole);
            if (!updateResult.Success)
            {
                ModelState.AddModelError(string.Empty, updateResult.Message ?? "Failed to update attendance.");
                ViewBag.IsExistingRecord = true;
                await LoadEmployeesAsync();
                return View(attendance);
            }

            if (IsEmployeeRole && _auditLogService != null)
            {
                await _auditLogService.LogAsync(
                    "AttendanceEditedByEmployee",
                    userId: int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null,
                    actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                    actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                    entityType: "Attendance",
                    entityId: existing.Id.ToString(),
                    details: $"Employee edited attendance #{existing.Id} for {existing.AttendanceDate:yyyy-MM-dd}.");
            }

            TempData["Success"] = "Attendance saved successfully! Dashboard updated.";
            return RedirectToAction("Index", "Dashboard");
        }

        var result = await _attendanceService.CreateAttendanceAsync(attendance);
        if (!result.Success)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Key, error.Value);
            }
            if (result.Errors.Count == 0 && !string.IsNullOrEmpty(result.Message))
            {
                ModelState.AddModelError(string.Empty, result.Message);
            }

            await LoadEmployeesAsync();             
            return View(attendance);
        }

        TempData["Success"] = result.Message;
        return RedirectToAction("Index", "Dashboard");
    }

    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Edit(int id, string? returnUrl = null)
    {
        var attendance = await _attendanceService.GetAttendanceByIdAsync(id);
        if (attendance == null) return NotFound();

        if (IsEmployeeRole)
        {
            var myId = await GetMyEmployeeIdAsync();
            if (!myId.HasValue || attendance.EmployeeId != myId.Value) return NotFound();

            var officeEndTime = await GetOfficeEndTimeAsync();
            if (!CanEmployeeModify(attendance, officeEndTime, isDelete: false))
            {
                TempData["Error"] = "You cannot edit attendance until HR grants edit permission.";
                if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                    return LocalRedirect(returnUrl);
                return RedirectToAction(nameof(Index), new { month = attendance.AttendanceDate.Month, year = attendance.AttendanceDate.Year });
            }
        }
        else if (!IsSuperAdmin && !await IsEmployeeInHrScopeAsync(attendance.EmployeeId))
        {
            return NotFound();
        }

        await LoadEmployeesAsync();
        ViewBag.ReturnUrl = returnUrl;
        return View(attendance);
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Edit(int id, Attendance attendance, string? returnUrl = null)
    {
        if (id != attendance.Id) return BadRequest();

        if (IsEmployeeRole)
        {
            var myId = await GetMyEmployeeIdAsync();
            var existing = await _attendanceService.GetAttendanceByIdAsync(id);
            if (!myId.HasValue || existing == null || existing.EmployeeId != myId.Value) return NotFound();

            var officeEndTime = await GetOfficeEndTimeAsync();
            if (!CanEmployeeModify(existing, officeEndTime, isDelete: false))
            {
                TempData["Error"] = "You cannot edit attendance until HR grants edit permission.";
                if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                    return LocalRedirect(returnUrl);
                return RedirectToAction(nameof(Index), new { month = existing.AttendanceDate.Month, year = existing.AttendanceDate.Year });
            }

            attendance.EmployeeId = myId.Value;
            attendance.AttendanceDate = existing.AttendanceDate.Date;
            ModelState.Remove(nameof(Attendance.EmployeeId));
        }
        else if (!IsSuperAdmin)
        {
            var existing = await _attendanceService.GetAttendanceByIdAsync(id);
            if (existing == null || !await IsEmployeeInHrScopeAsync(existing.EmployeeId)) return NotFound();
        }

        if (!ModelState.IsValid)
        {
            await LoadEmployeesAsync();
            ViewBag.ReturnUrl = returnUrl;
            return View(attendance);
        }

        // Always normalize date to .Date (no time part)
        attendance.AttendanceDate = attendance.AttendanceDate.Date;

        var result = await _attendanceService.UpdateAttendanceAsync(id, attendance, editedByEmployee: IsEmployeeRole);
        if (!result.Success)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Key, error.Value);
            }
            if (result.Errors.Count == 0 && !string.IsNullOrEmpty(result.Message))
            {
                ModelState.AddModelError(string.Empty, result.Message);
            }

            await LoadEmployeesAsync();
            ViewBag.ReturnUrl = returnUrl;
            return View(attendance);
        }

        if (IsEmployeeRole && _auditLogService != null)
        {
            await _auditLogService.LogAsync(
                "AttendanceEditedByEmployee",
                userId: int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null,
                actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                entityType: "Attendance",
                entityId: id.ToString(),
                details: $"Employee edited attendance #{id} for {attendance.AttendanceDate:yyyy-MM-dd}.");
        }

        TempData["Success"] = result.Message;
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index), new { month = attendance.AttendanceDate.Month, year = attendance.AttendanceDate.Year });
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Delete(int id, string? returnUrl = null)
    {
        var item = await _attendanceService.GetAttendanceByIdAsync(id);
        if (item == null) return NotFound();

        if (IsEmployeeRole)
        {
            var myId = await GetMyEmployeeIdAsync();
            if (!myId.HasValue || item.EmployeeId != myId.Value) return NotFound();

            var officeEndTime = await GetOfficeEndTimeAsync();
            if (!CanEmployeeModify(item, officeEndTime, isDelete: true))
            {
                TempData["Error"] = "Employees cannot delete attendance records. Contact HR if a correction is needed.";
                if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                    return LocalRedirect(returnUrl);
                return RedirectToAction(nameof(Index), new { month = item.AttendanceDate.Month, year = item.AttendanceDate.Year });
            }
        }
        else if (!IsSuperAdmin && !await IsEmployeeInHrScopeAsync(item.EmployeeId))
        {
            return NotFound();
        }

        var result = await _attendanceService.DeleteAttendanceAsync(id);
        if (!result.Success)
        {
            TempData["Error"] = result.Message;
        }
        else
        {
            TempData["Success"] = result.Message;
        }

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index), new { month = item.AttendanceDate.Month, year = item.AttendanceDate.Year });
    }

    [Authorize(Roles = "Admin,HR")]
    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> ToggleEmployeeEditPermission(int id, string? returnUrl = null)
    {
        var item = await _attendanceService.GetAttendanceByIdAsync(id);
        if (item == null) return NotFound();

        if (!IsSuperAdmin && !await IsEmployeeInHrScopeAsync(item.EmployeeId))
        {
            return NotFound();
        }

        bool allow = !item.AllowEmployeeEdit;
        var result = await _attendanceService.SetEmployeeEditPermissionAsync(id, allow);
        if (result.Success)
        {
            if (_auditLogService != null)
            {
                await _auditLogService.LogAsync(
                    allow ? "AttendanceEditGranted" : "AttendanceEditRevoked",
                    userId: int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null,
                    actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                    actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                    entityType: "Attendance",
                    entityId: id.ToString(),
                    details: $"{(allow ? "Granted" : "Revoked")} employee edit permission for attendance #{id}.");
            }
            TempData["Success"] = result.Message;
        }
        else
        {
            TempData["Error"] = result.Message;
        }

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index), new { month = item.AttendanceDate.Month, year = item.AttendanceDate.Year });
    }

    // =========================================================================
    // 1-CLICK PUNCH IN / PUNCH OUT
    // =========================================================================

    private int ComputeWorkedSeconds(Attendance att)
    {
        if (!att.CheckIn.HasValue) return 0;

        TimeSpan effectiveEnd;
        if (att.CheckOut.HasValue)
        {
            effectiveEnd = att.CheckOut.Value;
        }
        else if (att.IsOnBreak && att.BreakStartTime.HasValue)
        {
            effectiveEnd = att.BreakStartTime.Value;
        }
        else
        {
            effectiveEnd = TimeHelper.NowFrom(_timeProvider).TimeOfDay;
        }

        return Math.Max(0, (int)(effectiveEnd - att.CheckIn.Value).TotalSeconds - att.TotalBreakSeconds);
    }

    private async Task<int?> ResolveTargetEmployeeIdAsync(int? employeeId)
    {
        if (employeeId.HasValue && !IsEmployeeRole)
        {
            if (await IsEmployeeInHrScopeAsync(employeeId.Value))
            {
                return employeeId.Value;
            }
        }

        return await GetMyEmployeeIdAsync();
    }

    private async Task<IActionResult?> GuardEmployeeWebPunchAsync(int targetEmpId)
    {
        if (!IsEmployeeRole) return null;

        var modes = await OrganizationAttendancePolicyHelper.GetModesForEmployeeAsync(_db, targetEmpId);
        if (modes.AllowWebPunch) return null;

        const string disabledMsg = "Web Portal Punch In/Out is currently disabled by Admin/HR.";
        if (IsAjaxRequest())
        {
            return Json(new { success = false, message = disabledMsg, allowWebPunch = false });
        }
        TempData["Error"] = disabledMsg;
        return RedirectToAction("Index", "Dashboard");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PunchIn(string? remarks, int? employeeId, string? clientTime = null)
    {
        int? targetEmpId = await ResolveTargetEmployeeIdAsync(employeeId);

        if (!targetEmpId.HasValue)
        {
            if (IsAjaxRequest())
            {
                return Json(new { success = false, message = "Employee profile not found for your account. Please contact HR." });
            }
            TempData["Error"] = "Employee profile not found for your account. Please contact HR.";
            return RedirectToAction("Index", "Dashboard");
        }

        if (await GuardEmployeeWebPunchAsync(targetEmpId.Value) is { } blocked)
        {
            return blocked;
        }

        // Always enforce authoritative server time for web portal punches (never trust browser-supplied clientTime)
        var result = await _attendanceService.PunchInAsync(targetEmpId.Value, remarks, null, "Web Portal");

        if (IsAjaxRequest())
        {
            var checkInStr = result.Data?.CheckIn.HasValue == true
                ? TimeHelper.Format12(result.Data.CheckIn.Value)
                : null;

            var checkInRaw = result.Data?.CheckIn?.ToString(@"hh\:mm\:ss");

            return Json(new
            {
                success = result.Success,
                message = result.Message,
                employeeId = targetEmpId.Value,
                checkIn = checkInStr,
                checkInRaw = checkInRaw,
                checkInTime24 = result.Data?.CheckIn?.ToString(@"hh\:mm"),
                status = result.Data?.Status ?? "Present",
                isPunchedIn = true,
                isPunchedOut = false,
                isOnBreak = false,
                totalBreakSeconds = 0,
                workedSeconds = 0
            });
        }

        if (result.Success) TempData["Success"] = result.Message;
        else TempData["Error"] = result.Message;

        return RedirectToAction("Index", "Dashboard");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleBreak(int? employeeId)
    {
        int? targetEmpId = await ResolveTargetEmployeeIdAsync(employeeId);

        if (!targetEmpId.HasValue)
        {
            if (IsAjaxRequest())
            {
                return Json(new { success = false, message = "Employee profile not found for your account. Please contact HR." });
            }
            TempData["Error"] = "Employee profile not found for your account. Please contact HR.";
            return RedirectToAction("Index", "Dashboard");
        }

        if (await GuardEmployeeWebPunchAsync(targetEmpId.Value) is { } blocked)
        {
            return blocked;
        }

        var result = await _attendanceService.ToggleBreakAsync(targetEmpId.Value);
        var att = result.Data;
        int workedSeconds = att != null ? ComputeWorkedSeconds(att) : 0;
        var workedSpan = TimeSpan.FromSeconds(workedSeconds);
        var formattedDuration = $"{(int)workedSpan.TotalHours:D2}h {workedSpan.Minutes:D2}m {workedSpan.Seconds:D2}s";

        if (IsAjaxRequest())
        {
            return Json(new
            {
                success = result.Success,
                message = result.Message,
                employeeId = targetEmpId.Value,
                isPunchedIn = att?.CheckIn.HasValue ?? false,
                isPunchedOut = att?.CheckOut.HasValue ?? false,
                isOnBreak = att?.IsOnBreak ?? false,
                breakStartRaw = att?.BreakStartTime?.ToString(@"hh\:mm\:ss"),
                totalBreakSeconds = att?.TotalBreakSeconds ?? 0,
                workedSeconds = workedSeconds,
                duration = formattedDuration
            });
        }

        if (result.Success) TempData["Success"] = result.Message;
        else TempData["Error"] = result.Message;

        return RedirectToAction("Index", "Dashboard");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PunchOut(string? remarks, int? employeeId, string? clientTime = null)
    {
        int? targetEmpId = await ResolveTargetEmployeeIdAsync(employeeId);

        if (!targetEmpId.HasValue)
        {
            if (IsAjaxRequest())
            {
                return Json(new { success = false, message = "Employee profile not found for your account. Please contact HR." });
            }
            TempData["Error"] = "Employee profile not found for your account. Please contact HR.";
            return RedirectToAction("Index", "Dashboard");
        }

        if (await GuardEmployeeWebPunchAsync(targetEmpId.Value) is { } blocked)
        {
            return blocked;
        }

        // Always enforce authoritative server time for web portal punches (never trust browser-supplied clientTime)
        var result = await _attendanceService.PunchOutAsync(targetEmpId.Value, remarks, null, "Web Portal");

        if (IsAjaxRequest())
        {
            var checkOutStr = result.Data?.CheckOut.HasValue == true
                ? TimeHelper.Format12(result.Data.CheckOut.Value)
                : null;

            var checkOutRaw = result.Data?.CheckOut?.ToString(@"hh\:mm\:ss");

            string? duration = null;
            int workedSeconds = 0;
            if (result.Data?.CheckIn.HasValue == true && result.Data?.CheckOut.HasValue == true)
            {
                workedSeconds = ComputeWorkedSeconds(result.Data);
                var diff = TimeSpan.FromSeconds(workedSeconds);
                var h = (int)Math.Max(0, diff.TotalHours);
                var m = Math.Max(0, diff.Minutes);
                var s = Math.Max(0, diff.Seconds);
                duration = $"{h:D2}h {m:D2}m {s:D2}s";
            }

            return Json(new
            {
                success = result.Success,
                message = result.Message,
                employeeId = targetEmpId.Value,
                checkOut = checkOutStr,
                checkOutRaw = checkOutRaw,
                checkOutTime24 = result.Data?.CheckOut?.ToString(@"hh\:mm"),
                duration = duration,
                isPunchedIn = true,
                isPunchedOut = true,
                isOnBreak = false,
                totalBreakSeconds = result.Data?.TotalBreakSeconds ?? 0,
                workedSeconds = workedSeconds
            });
        }

        if (result.Success) TempData["Success"] = result.Message;
        else TempData["Error"] = result.Message;

        return RedirectToAction("Index", "Dashboard");
    }

    [HttpGet]
    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> GetAttendanceRecord(int employeeId, DateTime date)
    {
        if (IsEmployeeRole)
        {
            var myId = await GetMyEmployeeIdAsync();
            if (!myId.HasValue || myId.Value != employeeId)
            {
                return Json(new { found = false });
            }
        }
        else if (!IsSuperAdmin && !await IsEmployeeInHrScopeAsync(employeeId))
        {
            return Json(new { found = false });
        }

        var record = await _attendanceService.GetAttendanceByEmployeeAndDateAsync(employeeId, date);
        if (record == null)
        {
            return Json(new { found = false });
        }

        string? duration = null;
        int workedSeconds = 0;
        if (record.CheckIn.HasValue && (record.CheckOut.HasValue || date.Date == TimeHelper.NowFrom(_timeProvider).Date))
        {
            workedSeconds = ComputeWorkedSeconds(record);
            if (workedSeconds > 0 || record.CheckOut.HasValue || record.IsOnBreak)
            {
                var diff = TimeSpan.FromSeconds(workedSeconds);
                duration = $"{(int)diff.TotalHours:D2}h {diff.Minutes:D2}m {diff.Seconds:D2}s";
            }
        }

        return Json(new
        {
            found = true,
            id = record.Id,
            status = record.Status,
            checkIn = record.CheckIn?.ToString(@"hh\:mm"),
            checkInRaw = record.CheckIn?.ToString(@"hh\:mm\:ss"),
            checkInDisplay = TimeHelper.Format12(record.CheckIn),
            checkOut = record.CheckOut?.ToString(@"hh\:mm"),
            checkOutRaw = record.CheckOut?.ToString(@"hh\:mm\:ss"),
            checkOutDisplay = TimeHelper.Format12(record.CheckOut),
            duration = duration,
            isPunchedIn = record.CheckIn.HasValue,
            isPunchedOut = record.CheckOut.HasValue,
            isOnBreak = record.IsOnBreak,
            breakStartRaw = record.BreakStartTime?.ToString(@"hh\:mm\:ss"),
            totalBreakSeconds = record.TotalBreakSeconds,
            workedSeconds = workedSeconds,
            remarks = record.Remarks,
            allowEmployeeEdit = record.AllowEmployeeEdit,
            isEditedByEmployee = record.IsEditedByEmployee,
            employeeEditedAt = record.EmployeeEditedAt?.ToString("dd-MM-yyyy hh:mm tt")
        });
    }

    [HttpGet]
    [RequirePermission(PermissionConstants.Attendance, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> TodayPunchStatus()
    {
        var myId = await GetMyEmployeeIdAsync();
        int syncOrgId = CurrentHrUserId;
        if (myId.HasValue)
        {
            var empHrId = await _db.Employees.AsNoTracking()
                .Where(e => e.Id == myId.Value)
                .Select(e => (int?)e.HrUserId)
                .FirstOrDefaultAsync();
            if (empHrId.HasValue && empHrId.Value > 0)
            {
                syncOrgId = await OrganizationAttendancePolicyHelper.ResolveOrgAdminUserIdAsync(_db, empHrId.Value);
            }
        }

        if (_biometricService != null && _serviceProvider != null && syncOrgId > 0)
        {
            await _biometricService.SyncOrgPendingToAttendanceDbAsync(syncOrgId, _serviceProvider);
        }

        if (!myId.HasValue)
        {
            return Json(new { found = false });
        }

        var modes = await OrganizationAttendancePolicyHelper.GetModesForEmployeeAsync(_db, myId.Value);
        var att = await _attendanceService.GetTodayAttendanceAsync(myId.Value);
        if (att == null)
        {
            return Json(new
            {
                found = true,
                isPunchedIn = false,
                isPunchedOut = false,
                isOnBreak = false,
                status = "Not Marked",
                allowWebPunch = IsEmployeeRole ? modes.AllowWebPunch : true,
                allowBiometric = modes.AllowBiometric,
                allowDesktop = modes.AllowDesktop
            });
        }

        string? duration = null;
        int workedSeconds = 0;
        if (att.CheckIn.HasValue)
        {
            workedSeconds = ComputeWorkedSeconds(att);
            if (workedSeconds > 0 || att.CheckOut.HasValue || att.IsOnBreak)
            {
                var diff = TimeSpan.FromSeconds(workedSeconds);
                duration = $"{(int)diff.TotalHours:D2}h {diff.Minutes:D2}m {diff.Seconds:D2}s";
            }
        }

        return Json(new
        {
            found = true,
            isPunchedIn = att.CheckIn.HasValue,
            isPunchedOut = att.CheckOut.HasValue,
            isOnBreak = att.IsOnBreak,
            breakStartRaw = att.BreakStartTime?.ToString(@"hh\:mm\:ss"),
            totalBreakSeconds = att.TotalBreakSeconds,
            workedSeconds = workedSeconds,
            checkIn = TimeHelper.Format12(att.CheckIn),
            checkInDisplay = TimeHelper.Format12(att.CheckIn),
            checkInRaw = att.CheckIn?.ToString(@"hh\:mm\:ss"),
            checkOut = TimeHelper.Format12(att.CheckOut),
            checkOutDisplay = TimeHelper.Format12(att.CheckOut),
            checkOutRaw = att.CheckOut?.ToString(@"hh\:mm\:ss"),
            status = att.Status,
            duration = duration,
            remarks = att.Remarks,
            allowWebPunch = IsEmployeeRole ? modes.AllowWebPunch : true,
            allowBiometric = modes.AllowBiometric,
            allowDesktop = modes.AllowDesktop
        });
    }

    private bool IsAjaxRequest()
    {
        return Request.Headers["X-Requested-With"] == "XMLHttpRequest"
            || (Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase))
            || Request.Query.ContainsKey("isAjax");
    }
}
