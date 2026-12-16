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

    public DashboardController(
        IDashboardService dashboardService,
        IEmployeeService? employeeService = null,
        AppDbContext? db = null,
        BiometricLiveService? biometricService = null,
        IServiceProvider? serviceProvider = null,
        IAppraisalNotificationService? appraisalService = null)
    {
        _dashboardService = dashboardService;
        _employeeService = employeeService;
        _db = db;
        _biometricService = biometricService;
        _serviceProvider = serviceProvider;
        _appraisalService = appraisalService;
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

            var summary = await _dashboardService.GetDashboardSummaryAsync(orgId);
            ViewBag.Employees = summary.ActiveEmployees;
            ViewBag.TodayPresent = summary.TodayPresent;
            ViewBag.TodayAbsent = Math.Max(0, summary.ActiveEmployees - summary.TodayPresent);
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
                var empHrId = await _db.Employees.AsNoTracking()
                    .Where(e => e.Email.ToLower() == userEmail.Trim().ToLower())
                    .OrderByDescending(e => e.IsActive)
                    .Select(e => (int?)e.HrUserId)
                    .FirstOrDefaultAsync();
                if (empHrId.HasValue && empHrId.Value > 0)
                {
                    bioOrgId = await OrganizationAttendancePolicyHelper.ResolveOrgAdminUserIdAsync(_db, empHrId.Value);
                }
            }
            if (_biometricService != null && _serviceProvider != null && bioOrgId > 0)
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
