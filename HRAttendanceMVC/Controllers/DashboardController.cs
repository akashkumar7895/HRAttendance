using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Helpers;
using HRAttendanceMVC.Infrastructure.Data;
using HRAttendanceMVC.Services.Biometric;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace HRAttendanceMVC.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class DashboardController : Controller
{
    private readonly IDashboardService _dashboardService;
    private readonly IEmployeeService? _employeeService;
    private readonly AppDbContext? _db;
    private readonly BiometricLiveService? _biometricService;
    private readonly IServiceProvider? _serviceProvider;
    private readonly IAppraisalNotificationService? _appraisalService;
    private readonly TimeProvider _timeProvider;

    public DashboardController(
        IDashboardService dashboardService,
        IEmployeeService? employeeService = null,
        AppDbContext? db = null,
        BiometricLiveService? biometricService = null,
        IServiceProvider? serviceProvider = null,
        IAppraisalNotificationService? appraisalService = null,
        TimeProvider? timeProvider = null)
    {
        _dashboardService = dashboardService;
        _employeeService = employeeService;
        _db = db;
        _biometricService = biometricService;
        _serviceProvider = serviceProvider;
        _appraisalService = appraisalService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private async Task EnrichEmployeeDesktopSummaryAsync(HRAttendanceMVC.Application.DTOs.EmployeeDashboardDto? dto)
    {
        if (dto == null || !dto.IsFound || dto.Employee == null || _db == null) return;
        try
        {
            var modes = await OrganizationAttendancePolicyHelper.GetModesForEmployeeAsync(_db, dto.Employee.Id);
            dto.AllowEmployeeBiometric = modes.AllowBiometric;
            dto.AllowEmployeeWebPunch = modes.AllowWebPunch;
            dto.AllowEmployeeDesktop = modes.AllowDesktop;

            if (!modes.AllowDesktop) return;

            var today = TimeHelper.Today;
            var dLog = await _db.DesktopWorkLogs
                .AsNoTracking()
                .FirstOrDefaultAsync(w => w.EmployeeId == dto.Employee.Id && w.WorkDate == today);

            if (dLog != null)
            {
                dto.HasDesktopActivity = true;
                dto.DesktopState = dLog.CurrentState;
                dto.DesktopActiveSeconds = dLog.ActiveSeconds;
                dto.DesktopBreakSeconds = dLog.BreakSeconds;
                dto.DesktopIdleSeconds = dLog.IdleSeconds;
                dto.DesktopFirstLogin = dLog.FirstLoginTime;
                dto.DesktopLastActivity = dLog.LastActivityTime;
                dto.DesktopClockOut = dLog.ClockOutTime;
                dto.DesktopDeviceName = dLog.LastDeviceName;
                dto.DesktopLastEventUtc = dLog.LastEventUtc;
            }
        }
        catch
        {
            // DesktopWorkLogs table may not exist yet if Desktop API has not run
        }
    }

    public async Task<IActionResult> Index()
    {
        var userEmail = User.FindFirst(ClaimTypes.Email)?.Value ?? "";

        if (User.IsInRole("SuperAdmin"))
        {
            return RedirectToAction("Index", "SuperAdmin");
        }
        else if (User.IsInRole("Admin") || User.IsInRole("HR"))
        {
            int? orgId = PermissionConstants.GetOrganizationScopeId(User);
            if (_biometricService != null && _serviceProvider != null && orgId.HasValue && orgId.Value > 0)
            {
                await _biometricService.SyncOrgPendingToAttendanceDbAsync(orgId.Value, _serviceProvider);
            }
            if (User.IsInRole("HR") && _employeeService != null && !string.IsNullOrWhiteSpace(userEmail))
            {
                var userId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : 0;
                var userName = User.FindFirst(ClaimTypes.Name)?.Value;
                if (userId > 0)
                {
                    await _employeeService.EnsureEmployeeProfileForHrAsync(userId, userEmail, userName, orgId ?? userId);
                }
            }

            var nowIst = TimeHelper.NowFrom(_timeProvider);
            HashSet<int>? hrScopeIds = null;
            if (_db != null && orgId.HasValue && orgId.Value > 0)
            {
                hrScopeIds = await AttendanceAbsenceTracker.ResolveOrgHrIdsForHrAsync(_db, orgId.Value);
                var officeEndTime = await AttendanceAbsenceTracker.GetOfficeEndTimeAsync(_db);
                var reconcileStart = new DateTime(nowIst.Year, nowIst.Month, 1).AddMonths(-1);
                await AttendanceAbsenceTracker.ReconcileMissingAbsencesAsync(
                    _db,
                    reconcileStart,
                    nowIst.Date,
                    nowIst,
                    officeEndTime,
                    hrScopeIds: hrScopeIds);
            }

            var summary = await _dashboardService.GetDashboardSummaryAsync(orgId);
            int viewEmployees = summary.ActiveEmployees;
            int viewTodayPresent = summary.TodayPresent;
            int viewTodayAbsent = summary.TodayAbsent;
            int viewMonthAbsent = summary.MonthAbsentCount;
            var recentAbsences = summary.RecentAbsences;

            if (_db != null && hrScopeIds != null && hrScopeIds.Count > 0)
            {
                var today = nowIst.Date;
                var monthStart = new DateTime(today.Year, today.Month, 1);

                var scopedActiveEmps = await _db.Employees.AsNoTracking()
                    .Where(e => e.IsActive && hrScopeIds.Contains(e.HrUserId))
                    .Select(e => new { e.Id, e.JoiningDate })
                    .ToListAsync();

                var scopedEmpIds = scopedActiveEmps.Select(e => e.Id).ToList();
                var todayLogs = await _db.Attendances.AsNoTracking()
                    .Where(a => scopedEmpIds.Contains(a.EmployeeId)
                        && a.AttendanceDate >= today
                        && a.AttendanceDate < today.AddDays(1))
                    .Select(a => new { a.EmployeeId, a.Status })
                    .ToListAsync();

                var approvedTodayLeaveEmpIds = (await _db.LeaveRequests.AsNoTracking()
                    .Where(l => scopedEmpIds.Contains(l.EmployeeId)
                        && l.Status == HRAttendanceMVC.Domain.Enums.DomainStatusNames.LeaveApproved
                        && l.FromDate < today.AddDays(1)
                        && l.ToDate >= today)
                    .Select(l => l.EmployeeId)
                    .Distinct()
                    .ToListAsync()).ToHashSet();

                bool isTodayHoliday = today.DayOfWeek == DayOfWeek.Sunday
                    || await _db.CompanyEvents.AsNoTracking().AnyAsync(ev =>
                        ev.EventType == "Holiday"
                        && ev.EventDate >= today
                        && ev.EventDate < today.AddDays(1)
                        && (!ev.HrUserId.HasValue || hrScopeIds.Contains(ev.HrUserId.Value)));

                var presentSet = todayLogs
                    .Where(x => x.Status == HRAttendanceMVC.Domain.Enums.DomainStatusNames.AttendancePresent
                        || x.Status == HRAttendanceMVC.Domain.Enums.DomainStatusNames.AttendanceHalfDay
                        || x.Status == HRAttendanceMVC.Domain.Enums.DomainStatusNames.AttendanceWfh)
                    .Select(x => x.EmployeeId)
                    .ToHashSet();

                var explicitAbsentSet = todayLogs
                    .Where(x => x.Status == HRAttendanceMVC.Domain.Enums.DomainStatusNames.AttendanceAbsent)
                    .Select(x => x.EmployeeId)
                    .ToHashSet();

                var onLeaveSet = todayLogs
                    .Where(x => x.Status == HRAttendanceMVC.Domain.Enums.DomainStatusNames.AttendanceLeave
                        || x.Status == "On Leave")
                    .Select(x => x.EmployeeId)
                    .ToHashSet();

                viewEmployees = scopedActiveEmps.Count;
                viewTodayPresent = presentSet.Count;
                if (isTodayHoliday)
                {
                    viewTodayAbsent = explicitAbsentSet.Count;
                }
                else
                {
                    viewTodayAbsent = scopedActiveEmps.Count(e =>
                        explicitAbsentSet.Contains(e.Id)
                        || (e.JoiningDate.Date <= today
                            && !presentSet.Contains(e.Id)
                            && !onLeaveSet.Contains(e.Id)
                            && !approvedTodayLeaveEmpIds.Contains(e.Id)));
                }

                viewMonthAbsent = await _db.Attendances.AsNoTracking()
                    .CountAsync(a => scopedEmpIds.Contains(a.EmployeeId)
                        && a.Status == HRAttendanceMVC.Domain.Enums.DomainStatusNames.AttendanceAbsent
                        && a.AttendanceDate >= monthStart
                        && a.AttendanceDate < today.AddDays(1));

                recentAbsences = await _db.Attendances.AsNoTracking()
                    .Include(a => a.Employee)
                    .Where(a => scopedEmpIds.Contains(a.EmployeeId)
                        && a.Status == HRAttendanceMVC.Domain.Enums.DomainStatusNames.AttendanceAbsent)
                    .OrderByDescending(a => a.AttendanceDate)
                    .ThenBy(a => a.Employee != null ? a.Employee.FirstName : "")
                    .Take(10)
                    .ToListAsync();
            }

            ViewBag.Employees = viewEmployees;
            ViewBag.TodayPresent = viewTodayPresent;
            ViewBag.TodayAbsent = viewTodayAbsent;
            ViewBag.MonthAbsentCount = viewMonthAbsent;
            ViewBag.HrRecentAbsences = recentAbsences;
            ViewBag.PendingLeaves = summary.PendingLeaves;
            ViewBag.TotalLeaveTypes = summary.TotalLeaveTypes;
            var hrEmpDto = User.IsInRole("HR") && !string.IsNullOrWhiteSpace(userEmail)
                ? await _dashboardService.GetEmployeeDashboardSummaryAsync(userEmail)
                : null;
            await EnrichEmployeeDesktopSummaryAsync(hrEmpDto);
            ViewBag.EmployeeData = hrEmpDto;

            if (_appraisalService != null)
            {
                var hrAppraisals = await _appraisalService.GetNotificationsForHrAsync(orgId);
                ViewBag.HrAppraisalNotifications = hrAppraisals.Where(x => !x.IsReadByHr || x.Status == "Due").Take(5).ToList();
                ViewBag.HrAppraisalUnreadCount = hrAppraisals.Count(x => !x.IsReadByHr);
                if (hrEmpDto?.IsFound == true && hrEmpDto.Employee != null)
                {
                    var ownAppraisals = await _appraisalService.GetNotificationsForEmployeeAsync(hrEmpDto.Employee.Id);
                    ViewBag.EmployeeAppraisalNotifications = ownAppraisals.Where(x => !x.IsReadByEmployee || x.Status == "Due").Take(3).ToList();
                    ViewBag.EmployeeAppraisalUnreadCount = ownAppraisals.Count(x => !x.IsReadByEmployee);
                }
            }

            int desktopOnlineCount = 0;
            if (_db != null && orgId.HasValue && orgId.Value > 0)
            {
                try
                {
                    var today = TimeHelper.Today;
                    var cutoffUtc = DateTime.UtcNow.AddMinutes(-5);
                    desktopOnlineCount = await _db.DesktopWorkLogs
                        .AsNoTracking()
                        .CountAsync(w => w.OrganizationId == orgId.Value
                            && w.WorkDate == today
                            && w.LastEventUtc >= cutoffUtc
                            && (w.CurrentState == "Working" || w.CurrentState == "OnBreak" || w.CurrentState == "Idle"));
                }
                catch
                {
                    desktopOnlineCount = 0;
                }
            }
            ViewBag.DesktopOnlineCount = desktopOnlineCount;
        }
        else if (User.IsInRole("Employee"))
        {
            var bioOrgId = PermissionConstants.GetOrganizationScopeId(User) ?? 0;
            if (_db != null && !string.IsNullOrWhiteSpace(userEmail))
            {
                var empInfo = await _db.Employees.AsNoTracking()
                    .Where(e => e.Email.ToLower() == userEmail.Trim().ToLower())
                    .OrderByDescending(e => e.IsActive)
                    .Select(e => new { e.Id, e.HrUserId })
                    .FirstOrDefaultAsync();
                if (empInfo != null && empInfo.HrUserId > 0)
                {
                    bioOrgId = await OrganizationAttendancePolicyHelper.ResolveOrgAdminUserIdAsync(_db, empInfo.HrUserId);
                }
                if (_biometricService != null && _serviceProvider != null && bioOrgId > 0)
                {
                    await _biometricService.SyncOrgPendingToAttendanceDbAsync(bioOrgId, _serviceProvider);
                }
                if (empInfo != null)
                {
                    var nowIst = TimeHelper.NowFrom(_timeProvider);
                    var officeEndTime = await AttendanceAbsenceTracker.GetOfficeEndTimeAsync(_db);
                    await AttendanceAbsenceTracker.ReconcileMissingAbsencesAsync(
                        _db,
                        new DateTime(nowIst.Year, nowIst.Month, 1).AddMonths(-1),
                        nowIst.Date,
                        nowIst,
                        officeEndTime,
                        employeeId: empInfo.Id);
                }
            }
            else if (_biometricService != null && _serviceProvider != null && bioOrgId > 0)
            {
                await _biometricService.SyncOrgPendingToAttendanceDbAsync(bioOrgId, _serviceProvider);
            }
            var empData = await _dashboardService.GetEmployeeDashboardSummaryAsync(userEmail);
                                                                                                                                                               
            if (empData.IsFound && empData.Employee != null)
            {
                await EnrichEmployeeDesktopSummaryAsync(empData);
                bool isPresentToday = empData.TodayAttendanceStatus == "Present"
                    || empData.TodayAttendanceStatus == "Half Day"
                    || empData.TodayAttendanceStatus == "Work From Home";

                ViewBag.Employees = empData.Employee.IsActive ? 1 : 0;
                ViewBag.TodayPresent = isPresentToday ? 1 : 0;
                ViewBag.TodayAbsent = empData.TodayAttendanceStatus == "Absent" ? 1 : 0;
                ViewBag.MonthAbsentCount = empData.MonthAbsentDays;
                ViewBag.PendingLeaves = empData.PendingLeavesCount;
                ViewBag.TotalLeaveTypes = await _dashboardService.GetLeaveTypeCountForHrAsync(empData.Employee.HrUserId);
                ViewBag.EmployeeData = empData;

                if (_appraisalService != null)
                {
                    var empAppraisals = await _appraisalService.GetNotificationsForEmployeeAsync(empData.Employee.Id);
                    ViewBag.EmployeeAppraisalNotifications = empAppraisals.Where(x => !x.IsReadByEmployee || x.Status == "Due").Take(3).ToList();
                    ViewBag.EmployeeAppraisalUnreadCount = empAppraisals.Count(x => !x.IsReadByEmployee);
                }
            }
            else
            {
                ViewBag.Employees = 0;
                ViewBag.TodayPresent = 0;
                ViewBag.TodayAbsent = 0;
                ViewBag.PendingLeaves = 0;
                ViewBag.TotalLeaveTypes = 0;
                ViewBag.EmployeeData = empData;
            }
        }
        else
        {
            ViewBag.Employees = 0;
            ViewBag.TodayPresent = 0;
            ViewBag.TodayAbsent = 0;
            ViewBag.PendingLeaves = 0;
            ViewBag.TotalLeaveTypes = 0;
        }

        return View();
    }
}
