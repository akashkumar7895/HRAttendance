using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Application.Services;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Admin,HR")]
[RequirePermission(PermissionConstants.Employees)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class EmployeeController : Controller
{
    private readonly IEmployeeService _employeeService;
    private readonly IAuditLogService _auditLogService;
    private readonly IUserRepository? _userRepository;
    private readonly IAppraisalNotificationService? _appraisalNotificationService;

    public EmployeeController(
        IEmployeeService employeeService,
        IAuditLogService auditLogService,
        IUserRepository? userRepository = null,
        IAppraisalNotificationService? appraisalNotificationService = null)
    {
        _employeeService = employeeService;
        _auditLogService = auditLogService;
        _userRepository = userRepository;
        _appraisalNotificationService = appraisalNotificationService;
    }

    private async Task SyncLinkedEmployeeUserNameAsync(string email, string fullName)
    {
        if (_userRepository == null || string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(fullName))
            return;

        var linkedUser = await _userRepository.GetByEmailAsync(email);
        if (linkedUser != null
            && string.Equals(linkedUser.Role, DomainStatusNames.RoleEmployee, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(linkedUser.Name, fullName.Trim(), StringComparison.Ordinal))
        {
            linkedUser.Name = fullName.Trim();
            await _userRepository.UpdateUserAsync(linkedUser);
        }
    }

    private async Task<Employee?> GetAuthorizedEmployeeAsync(int id)
    {
        var employee = await _employeeService.GetEmployeeByIdAsync(id);
        if (employee == null) return null;
        if (!IsSuperAdmin && CurrentHrUserId > 0 && employee.HrUserId != CurrentHrUserId) return null;
        return employee;
    }

    private async Task InvalidateLinkedEmployeeSessionAsync(string email)
    {
        if (_userRepository == null || string.IsNullOrWhiteSpace(email))
            return;

        var linkedUser = await _userRepository.GetByEmailAsync(email);
        if (linkedUser != null && string.Equals(linkedUser.Role, DomainStatusNames.RoleEmployee, StringComparison.OrdinalIgnoreCase))
        {
            linkedUser.SecurityStamp = Guid.NewGuid().ToString("N");
            await _userRepository.UpdateUserAsync(linkedUser);
        }
    }

    private IActionResult RedirectToReturnOrIndex(string? returnUrl, string? defaultStatus = null)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return string.IsNullOrWhiteSpace(defaultStatus)
            ? RedirectToAction(nameof(Index))
            : RedirectToAction(nameof(Index), new { status = defaultStatus });
    }

    private async Task<IActionResult> ChangeEmployeeActiveStatusAsync(int id, bool isActive, string? returnUrl)
    {
        var employee = await GetAuthorizedEmployeeAsync(id);
        if (employee == null) return NotFound();

        var result = await _employeeService.SetActiveStatusAsync(id, isActive);
        if (!result.Success)
        {
            TempData["Error"] = result.Message;
        }
        else
        {
            if (!isActive)
            {
                await InvalidateLinkedEmployeeSessionAsync(employee.Email);
            }

            await _auditLogService.LogAsync(
                isActive ? "EmployeeActivated" : "EmployeeDeactivated",
                userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
                actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                entityType: "Employee",
                entityId: id.ToString(),
                details: $"{(isActive ? "Reactivated" : "Deactivated/Archived")} employee {employee.EmployeeCode} ({employee.Email}).");

            TempData["Success"] = result.Message;
        }

        return RedirectToReturnOrIndex(returnUrl, isActive ? "archived" : null);
    }

    private bool IsSuperAdmin => User.IsInRole("SuperAdmin");
    private bool IsAdminOrSuperAdmin => IsSuperAdmin || User.IsInRole("Admin");
    private int CurrentActorUserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
    private int CurrentHrUserId => PermissionConstants.GetOrganizationScopeId(User) ?? CurrentActorUserId;
    private int? EffectiveHrScopeId => PermissionConstants.GetOrganizationScopeId(User);

    [RequirePermission(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> Index(string? status = null)
    {
        var allEmployees = await _employeeService.GetAllEmployeesAsync(EffectiveHrScopeId);
        bool showArchived = string.Equals(status, "archived", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "inactive", StringComparison.OrdinalIgnoreCase);

        var activeEmployees = allEmployees.Where(e => e.IsActive).ToList();
        var archivedEmployees = allEmployees.Where(e => !e.IsActive).ToList();

        ViewBag.ShowArchived = showArchived;
        ViewBag.ActiveCount = activeEmployees.Count;
        ViewBag.ArchivedCount = archivedEmployees.Count;

        return View(showArchived ? archivedEmployees : activeEmployees);
    }

    [RequirePermission(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Edit)]
    public IActionResult Create() => View(new Employee());

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Create([Bind("EmployeeCode,EmployeeSerialNumber,FirstName,LastName,Email,Phone,Department,Designation,EmployeeCategory,JoiningDate,LastAppraisalDate,NextAppraisalDate,IsActive")] Employee employee)
    {
        if (!IsSuperAdmin && CurrentHrUserId <= 0) return Challenge();
        employee.HrUserId = CurrentHrUserId > 0 ? CurrentHrUserId : 1;

        if (!ModelState.IsValid) return View(employee);

        var result = await _employeeService.CreateEmployeeAsync(employee);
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
            return View(employee);
        }

        await SyncLinkedEmployeeUserNameAsync(employee.Email, employee.FullName);
        if (_appraisalNotificationService != null)
        {
            await _appraisalNotificationService.EnsureDueAppraisalNotificationsAsync(employee.HrUserId);
        }

        await _auditLogService.LogAsync(
            "EmployeeCreated",
            userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
            actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
            actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
            entityType: "Employee",
            entityId: result.Data?.Id.ToString(),
            details: $"Created employee {employee.EmployeeCode} ({employee.Email}).");

        TempData["Success"] = result.Message;
        return RedirectToAction(nameof(Index));
    }

    [RequirePermission(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Edit(int id, string? returnUrl = null)
    {
        var employee = await GetAuthorizedEmployeeAsync(id);
        if (employee == null) return NotFound();
        ViewBag.ReturnUrl = returnUrl;
        return View(employee);
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Edit(int id, Employee employee, string? returnUrl = null)
    {
        if (id != employee.Id) return BadRequest();
        var existing = await GetAuthorizedEmployeeAsync(id);
        if (existing == null) return NotFound();
        employee.HrUserId = existing.HrUserId;
        if (!ModelState.IsValid)
        {
            ViewBag.ReturnUrl = returnUrl;
            return View(employee);
        }

        var result = await _employeeService.UpdateEmployeeAsync(id, employee);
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
            ViewBag.ReturnUrl = returnUrl;
            return View(employee);
        }

        await SyncLinkedEmployeeUserNameAsync(employee.Email, employee.FullName);
        if (_appraisalNotificationService != null)
        {
            await _appraisalNotificationService.EnsureDueAppraisalNotificationsAsync(employee.HrUserId);
        }
        if (!employee.IsActive)
        {
            await InvalidateLinkedEmployeeSessionAsync(employee.Email);
        }

        await _auditLogService.LogAsync(
            "EmployeeUpdated",
            userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
            actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
            actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
            entityType: "Employee",
            entityId: id.ToString(),
            details: $"Updated employee {employee.EmployeeCode} ({employee.Email}).");

        TempData["Success"] = result.Message;
        return RedirectToReturnOrIndex(returnUrl);
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> AdjustAppraisalDate(
        int id,
        int? daysDelta = null,
        int? monthsDelta = null,
        DateTime? customAppraisalDate = null,
        DateTime? lastAppraisalDate = null,
        bool clearCustomAppraisalDate = false,
        string? returnUrl = null)
    {
        var employee = await GetAuthorizedEmployeeAsync(id);
        if (employee == null) return NotFound();

        if (lastAppraisalDate.HasValue)
        {
            employee.LastAppraisalDate = lastAppraisalDate.Value.Date;
        }

        if (clearCustomAppraisalDate)
        {
            employee.NextAppraisalDate = null;
        }
        else if (customAppraisalDate.HasValue)
        {
            employee.NextAppraisalDate = customAppraisalDate.Value.Date;
        }
        else if (daysDelta.HasValue || monthsDelta.HasValue)
        {
            var baseTarget = employee.NextAppraisalDate?.Date
                ?? (employee.LastAppraisalDate ?? employee.JoiningDate).Date.AddDays(AppraisalNotificationService.AppraisalCycleDays);
            employee.NextAppraisalDate = baseTarget
                .AddMonths(monthsDelta ?? 0)
                .AddDays(daysDelta ?? 0);
        }

        var result = await _employeeService.UpdateEmployeeAsync(id, employee);
        if (!result.Success)
        {
            if (TempData != null) TempData["Error"] = result.Message;
            return RedirectToReturnOrIndex(returnUrl);
        }

        if (_appraisalNotificationService != null)
        {
            await _appraisalNotificationService.EnsureDueAppraisalNotificationsAsync(employee.HrUserId);
        }

        await _auditLogService.LogAsync(
            "EmployeeAppraisalDateAdjusted",
            userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
            actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
            actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
            entityType: "Employee",
            entityId: id.ToString(),
            details: $"Updated appraisal dates for {employee.EmployeeCode}: Last={employee.LastAppraisalDate:yyyy-MM-dd}, Next={employee.NextAppraisalDate:yyyy-MM-dd}.");

        if (TempData != null)
        {
            var effectiveNext = (employee.NextAppraisalDate
                ?? (employee.LastAppraisalDate ?? employee.JoiningDate).AddDays(AppraisalNotificationService.AppraisalCycleDays)).Date;
            TempData["Success"] = $"Appraisal date for {employee.FullName} updated to {effectiveNext:dd-MM-yyyy}.";
        }

        return RedirectToReturnOrIndex(returnUrl);
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Edit)]
    public Task<IActionResult> Deactivate(int id, string? returnUrl = null)
        => ChangeEmployeeActiveStatusAsync(id, isActive: false, returnUrl);

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Edit)]
    public Task<IActionResult> Activate(int id, string? returnUrl = null)
        => ChangeEmployeeActiveStatusAsync(id, isActive: true, returnUrl);

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Delete(int id, string? returnUrl = null)
    {
        var employee = await GetAuthorizedEmployeeAsync(id);
        if (employee == null) return NotFound();

        ServiceResult result;
        try
        {
            result = await _employeeService.ForceDeleteEmployeeAsync(id);
        }
        catch (Exception)
        {
            result = ServiceResult.Failed("Unable to delete employee due to database constraints. Please use Deactivate / Archive instead.");
        }

        if (!result.Success)
        {
            TempData["Error"] = result.Message;
        }
        else
        {
            await InvalidateLinkedEmployeeSessionAsync(employee.Email);

            await _auditLogService.LogAsync(
                "EmployeeDeleted",
                userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
                actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                entityType: "Employee",
                entityId: id.ToString(),
                details: $"Deleted employee {employee.EmployeeCode} ({employee.Email}).");
            TempData["Success"] = result.Message;
        }

        return RedirectToReturnOrIndex(returnUrl);
    }
}
