using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "SuperAdmin,Admin,HR")]
[RequirePermission(PermissionConstants.Employees)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class EmployeeController : Controller
{
    private readonly IEmployeeService _employeeService;
    private readonly IAuditLogService _auditLogService;

    public EmployeeController(IEmployeeService employeeService, IAuditLogService auditLogService)
    {
        _employeeService = employeeService;
        _auditLogService = auditLogService;
    }

    private bool IsSuperAdmin => User.IsInRole("SuperAdmin");
    private int CurrentHrUserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
    private int? EffectiveHrScopeId => (!IsSuperAdmin && CurrentHrUserId > 0) ? CurrentHrUserId : null;

    public async Task<IActionResult> Index()
    {
        var employees = await _employeeService.GetAllEmployeesAsync(EffectiveHrScopeId);
        return View(employees);
    }

    public IActionResult Create() => View(new Employee());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create([Bind("EmployeeCode,FirstName,LastName,Email,Phone,Department,Designation,JoiningDate,IsActive")] Employee employee)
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

        await _auditLogService.LogAsync(
            "EmployeeCreated",
            userId: CurrentHrUserId > 0 ? CurrentHrUserId : null,
            actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
            actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
            entityType: "Employee",
            entityId: result.Data?.Id.ToString(),
            details: $"Created employee {employee.EmployeeCode} ({employee.Email}).");

        TempData["Success"] = result.Message;
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Edit(int id, string? returnUrl = null)
    {
        var employee = await _employeeService.GetEmployeeByIdAsync(id);
        if (employee == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && employee.HrUserId != CurrentHrUserId) return NotFound();
        ViewBag.ReturnUrl = returnUrl;
        return View(employee);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, Employee employee, string? returnUrl = null)
    {
        if (id != employee.Id) return BadRequest();
        var existing = await _employeeService.GetEmployeeByIdAsync(id);
        if (existing == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && existing.HrUserId != CurrentHrUserId) return NotFound();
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

        await _auditLogService.LogAsync(
            "EmployeeUpdated",
            userId: CurrentHrUserId > 0 ? CurrentHrUserId : null,
            actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
            actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
            entityType: "Employee",
            entityId: id.ToString(),
            details: $"Updated employee {employee.EmployeeCode} ({employee.Email}).");

        TempData["Success"] = result.Message;
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, string? returnUrl = null)
    {
        var employee = await _employeeService.GetEmployeeByIdAsync(id);
        if (employee == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && employee.HrUserId != CurrentHrUserId) return NotFound();

        var result = IsSuperAdmin
            ? await _employeeService.ForceDeleteEmployeeAsync(id)
            : await _employeeService.DeleteEmployeeAsync(id);

        if (!result.Success)
        {
            TempData["Error"] = result.Message;
        }
        else
        {
            await _auditLogService.LogAsync(
                "EmployeeDeleted",
                userId: CurrentHrUserId > 0 ? CurrentHrUserId : null,
                actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                entityType: "Employee",
                entityId: id.ToString(),
                details: $"Deleted employee {employee.EmployeeCode} ({employee.Email}).");
            TempData["Success"] = result.Message;
        }

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }
}
