using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Admin,HR")]
[RequirePermission(PermissionConstants.LeaveTypes)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class LeaveTypeController : Controller
{
    private readonly ILeaveTypeService _leaveTypeService;

    public LeaveTypeController(ILeaveTypeService leaveTypeService)
    {
        _leaveTypeService = leaveTypeService;
    }

    private bool IsSuperAdmin => User.IsInRole("SuperAdmin");
    private bool IsAdminOrSuperAdmin => IsSuperAdmin || User.IsInRole("Admin");
    private int CurrentHrUserId => PermissionConstants.GetOrganizationScopeId(User) ?? 0;
    private int? EffectiveHrScopeId => PermissionConstants.GetOrganizationScopeId(User);

    [RequirePermission(PermissionConstants.LeaveTypes, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> Index(string? category = null)
    {
        var leaveTypes = await _leaveTypeService.GetAllLeaveTypesAsync(EffectiveHrScopeId);
        var selectedCategory = DomainStatusNames.TryNormalizeEmployeeCategory(category, out var normalized)
            ? normalized
            : "All";

        var categoryCounts = DomainStatusNames.EmployeeCategories
            .ToDictionary(
                cat => cat,
                cat => leaveTypes.Count(x => string.Equals(x.EmployeeCategory, cat, StringComparison.OrdinalIgnoreCase)));

        var filtered = string.Equals(selectedCategory, "All", StringComparison.OrdinalIgnoreCase)
            ? leaveTypes
            : leaveTypes.Where(x => string.Equals(x.EmployeeCategory, selectedCategory, StringComparison.OrdinalIgnoreCase)).ToList();

        ViewBag.SelectedCategory = selectedCategory;
        ViewBag.CategoryCounts = categoryCounts;
        ViewBag.TotalPolicyCount = leaveTypes.Count;

        return View(filtered);
    }

    [RequirePermission(PermissionConstants.LeaveTypes, PermissionConstants.PermissionAccess.Edit)]
    public IActionResult Create(string? category = null)
    {
        var model = new LeaveType
        {
            EmployeeCategory = DomainStatusNames.TryNormalizeEmployeeCategory(category, out var normalized)
                ? normalized
                : string.Empty
        };
        return View(model);
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveTypes, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Create(LeaveType model)
    {
        model.HrUserId = CurrentHrUserId > 0 ? CurrentHrUserId : 1;

        if (!ModelState.IsValid) return View(model);

        var result = await _leaveTypeService.CreateLeaveTypeAsync(model);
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
            return View(model);
        }

        TempData["Success"] = result.Message;
        return RedirectToAction(nameof(Index));
    }

    [RequirePermission(PermissionConstants.LeaveTypes, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Edit(int id)
    {
        var item = await _leaveTypeService.GetLeaveTypeByIdAsync(id);
        if (item == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && item.HrUserId != CurrentHrUserId) return NotFound();
        return View(item);
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveTypes, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Edit(int id, LeaveType model)
    {
        if (id != model.Id) return BadRequest();
        var existing = await _leaveTypeService.GetLeaveTypeByIdAsync(id);
        if (existing == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && existing.HrUserId != CurrentHrUserId) return NotFound();
        model.HrUserId = existing.HrUserId;
        if (!ModelState.IsValid) return View(model);

        var result = await _leaveTypeService.UpdateLeaveTypeAsync(id, model);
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
            return View(model);
        }

        TempData["Success"] = result.Message;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveTypes, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Delete(int id)
    {
        var item = await _leaveTypeService.GetLeaveTypeByIdAsync(id);
        if (item == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && item.HrUserId != CurrentHrUserId) return NotFound();

        var result = IsAdminOrSuperAdmin
            ? await _leaveTypeService.ForceDeleteLeaveTypeAsync(id)
            : await _leaveTypeService.DeleteLeaveTypeAsync(id);
        if (!result.Success)
        {
            TempData["Error"] = result.Message;
        }
        else
        {
            TempData["Success"] = result.Message;
        }

        return RedirectToAction(nameof(Index));
    }
}
