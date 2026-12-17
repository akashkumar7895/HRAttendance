using System.Security.Claims;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Admin,HR,Employee")]
[RequirePermission(PermissionConstants.LeaveRequests)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class LeaveBalanceController : Controller
{
    private readonly ILeaveBalanceService _leaveBalanceService;
    private readonly IEmployeeService _employeeService;
    private readonly ILeaveTypeService _leaveTypeService;
    private readonly IAuditLogService _auditLogService;
    private readonly TimeProvider _timeProvider;

    public LeaveBalanceController(
        ILeaveBalanceService leaveBalanceService,
        IEmployeeService employeeService,
        ILeaveTypeService leaveTypeService,
        IAuditLogService auditLogService,
        TimeProvider? timeProvider = null)
    {
        _leaveBalanceService = leaveBalanceService;
        _employeeService = employeeService;
        _leaveTypeService = leaveTypeService;
        _auditLogService = auditLogService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private bool IsEmployeeRole => User.IsInRole("Employee");
    private bool IsSuperAdmin => User.IsInRole("SuperAdmin");
    private int CurrentActorUserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
    private int CurrentHrUserId => PermissionConstants.GetOrganizationScopeId(User) ?? 0;
    private int? EffectiveHrScopeId => (!IsSuperAdmin && !IsEmployeeRole) ? PermissionConstants.GetOrganizationScopeId(User) : null;

    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> Index(string? category = null, int? year = null, string? search = null)
    {
        int currentYear = TimeHelper.NowFrom(_timeProvider).Year;
        int targetYear = year ?? currentYear;

        ViewBag.SelectedYear = targetYear;
        ViewBag.CurrentYear = currentYear;
        ViewBag.SearchTerm = search ?? string.Empty;

        if (IsEmployeeRole)
        {
            var email = User.FindFirst(ClaimTypes.Email)?.Value ?? string.Empty;
            var myEmp = string.IsNullOrWhiteSpace(email) ? null : await _employeeService.GetEmployeeByEmailAsync(email);

            ViewBag.IsEmployeeView = true;
            if (myEmp == null)
            {
                ViewBag.EmployeeNotFound = true;
                ViewBag.Transactions = Array.Empty<Domain.Entities.LeaveBalanceTransaction>();
                return View(Array.Empty<Application.DTOs.EmployeeLeaveSummaryDto>());
            }

            var summary = await _leaveBalanceService.GetEmployeeLeaveSummaryAsync(myEmp.Id, targetYear);
            var transactions = await _leaveBalanceService.GetTransactionsAsync(null, myEmp.Id, targetYear, 50);

            ViewBag.EmployeeNotFound = false;
            ViewBag.Transactions = transactions;
            return View(summary != null ? new[] { summary } : Array.Empty<Application.DTOs.EmployeeLeaveSummaryDto>());
        }

        var selectedCategory = DomainStatusNames.TryNormalizeEmployeeCategory(category, out var normalizedCat)
            ? normalizedCat
            : "All";

        var summaries = await _leaveBalanceService.GetOrganizationLeaveSummariesAsync(
            EffectiveHrScopeId,
            targetYear,
            selectedCategory == "All" ? null : selectedCategory);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            summaries = summaries
                .Where(s => s.EmployeeName.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || s.EmployeeCode.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || s.Department.Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var orgTransactions = await _leaveBalanceService.GetTransactionsAsync(EffectiveHrScopeId, null, targetYear, 60);
        var activePolicies = (await _leaveTypeService.GetAllLeaveTypesAsync(EffectiveHrScopeId))
            .Where(lt => lt.IsActive)
            .ToList();

        ViewBag.IsEmployeeView = false;
        ViewBag.SelectedCategory = selectedCategory;
        ViewBag.Transactions = orgTransactions;
        ViewBag.ActivePolicies = activePolicies;

        return View(summaries);
    }

    [Authorize(Roles = "Admin,HR")]
    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> RunMonthlyAccrual(string? category = null, int? year = null)
    {
        int credited = await _leaveBalanceService.EnsureMonthlyAccrualAsync(EffectiveHrScopeId);
        TempData["Success"] = credited > 0
            ? $"Monthly leave accrual completed: {credited} balance credit(s) added."
            : "All employees are already up to date with monthly leave accruals.";

        return RedirectToAction(nameof(Index), new { category, year });
    }

    [Authorize(Roles = "Admin,HR")]
    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> AdjustBalance(
        int employeeId,
        int leaveTypeId,
        string direction,
        decimal days,
        string? notes = null,
        string? category = null,
        int? year = null)
    {
        if (days <= 0m)
        {
            TempData["Error"] = "Adjustment days must be greater than 0.";
            return RedirectToAction(nameof(Index), new { category, year });
        }

        var employee = await _employeeService.GetEmployeeByIdAsync(employeeId);
        if (employee == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && employee.HrUserId != CurrentHrUserId)
        {
            TempData["Error"] = "Unauthorized to adjust balance for this employee.";
            return RedirectToAction(nameof(Index), new { category, year });
        }

        decimal delta = string.Equals(direction, "decrease", StringComparison.OrdinalIgnoreCase)
            ? -Math.Abs(days)
            : Math.Abs(days);

        var actorName = User.Identity?.Name ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "HR";
        var result = await _leaveBalanceService.AdjustBalanceManuallyAsync(
            employeeId,
            leaveTypeId,
            delta,
            notes,
            actorName,
            year);

        if (result.Success)
        {
            await _auditLogService.LogAsync(
                "LeaveBalanceAdjusted",
                userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
                actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                entityType: "EmployeeLeaveBalance",
                entityId: $"{employeeId}:{leaveTypeId}",
                details: $"Adjusted leave balance for {employee.FullName} by {delta:+0.##;-0.##}d. Reason: {notes ?? "Manual HR adjustment"}");
            TempData["Success"] = result.Message;
        }
        else
        {
            TempData["Error"] = result.Message;
        }

        return RedirectToAction(nameof(Index), new { category, year });
    }

    [HttpGet]
    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> EmployeeLedger(int employeeId, int? year = null)
    {
        var employee = await _employeeService.GetEmployeeByIdAsync(employeeId);
        if (employee == null) return NotFound();

        if (IsEmployeeRole)
        {
            var email = (User.FindFirst(ClaimTypes.Email)?.Value ?? "").Trim();
            if (!string.Equals(employee.Email, email, StringComparison.OrdinalIgnoreCase))
            {
                return Forbid();
            }
        }
        else if (!IsSuperAdmin && CurrentHrUserId > 0 && employee.HrUserId != CurrentHrUserId)
        {
            return Forbid();
        }

        var txs = await _leaveBalanceService.GetTransactionsAsync(null, employeeId, year, 60);
        return Json(new
        {
            employeeName = employee.FullName,
            employeeCode = employee.EmployeeCode,
            category = employee.EmployeeCategory,
            items = txs.Select(t => new
            {
                id = t.Id,
                leaveType = t.LeaveType?.Name ?? "Leave",
                leaveCode = t.LeaveType?.EffectiveCode ?? "LV",
                type = t.TransactionType,
                delta = t.DaysDelta,
                balanceAfter = t.BalanceAfter,
                notes = t.Notes ?? "",
                createdBy = t.CreatedBy ?? "",
                createdAt = t.CreatedAt.ToString("dd MMM yyyy, hh:mm tt")
            })
        });
    }
}
