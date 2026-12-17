using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Admin,HR")]
[RequirePermission(PermissionConstants.LeaveTypes)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class LeaveTypeController : Controller
{
    private readonly ILeaveTypeService _leaveTypeService;
    private readonly IEmployeeService? _employeeService;

    public LeaveTypeController(ILeaveTypeService leaveTypeService, IEmployeeService? employeeService = null)
    {
        _leaveTypeService = leaveTypeService;
        _employeeService = employeeService;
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

        var savedSettings = await _leaveTypeService.GetCategoryPolicySettingsAsync(EffectiveHrScopeId);
        var settingsMap = DomainStatusNames.EmployeeCategories.ToDictionary(
            cat => cat,
            cat =>
            {
                var found = savedSettings.FirstOrDefault(s => string.Equals(s.EmployeeCategory, cat, StringComparison.OrdinalIgnoreCase));
                if (found != null) return found;

                var firstPolicy = leaveTypes.FirstOrDefault(lt => string.Equals(lt.EmployeeCategory, cat, StringComparison.OrdinalIgnoreCase));
                return new LeaveCategoryPolicySetting
                {
                    HrUserId = CurrentHrUserId > 0 ? CurrentHrUserId : 1,
                    EmployeeCategory = cat,
                    AccrualFrequency = firstPolicy?.AccrualFrequency ?? DomainStatusNames.AccrualFrequencyMonthly,
                    AccrualStart = firstPolicy?.AccrualStart ?? DomainStatusNames.AccrualStartFromJoiningDate,
                    AutoAccrual = firstPolicy?.AutoAccrual ?? true,
                    AdjustOnLeaveTaken = firstPolicy?.AdjustOnLeaveTaken ?? true,
                    CarryForward = firstPolicy?.CarryForward ?? false
                };
            });

        var empCounts = DomainStatusNames.EmployeeCategories.ToDictionary(cat => cat, _ => 0);
        if (_employeeService != null)
        {
            var activeEmps = await _employeeService.GetActiveEmployeesAsync(EffectiveHrScopeId);
            foreach (var cat in DomainStatusNames.EmployeeCategories)
            {
                empCounts[cat] = activeEmps.Count(e => string.Equals(e.EmployeeCategory, cat, StringComparison.OrdinalIgnoreCase));
            }
        }

        ViewBag.SelectedCategory = selectedCategory;
        ViewBag.CategoryCounts = categoryCounts;
        ViewBag.TotalPolicyCount = leaveTypes.Count;
        ViewBag.CategorySettings = settingsMap;
        ViewBag.CategoryEmployeeCounts = empCounts;

        return View(filtered);
    }

    [RequirePermission(PermissionConstants.LeaveTypes, PermissionConstants.PermissionAccess.Edit)]
    public IActionResult Create(string? category = null)
    {
        var model = new LeaveType
        {
            EmployeeCategory = DomainStatusNames.TryNormalizeEmployeeCategory(category, out var normalized)
                ? normalized
                : string.Empty,
            AutoAccrual = true,
            AdjustOnLeaveTaken = true,
            IsActive = true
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

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveTypes, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> ToggleStatus(int id, string? category = null)
    {
        var item = await _leaveTypeService.GetLeaveTypeByIdAsync(id);
        if (item == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && item.HrUserId != CurrentHrUserId) return NotFound();

        var result = await _leaveTypeService.ToggleActiveStatusAsync(id);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(Index), string.IsNullOrWhiteSpace(category) || category == "All" ? null : new { category });
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveTypes, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> SavePolicySettings(
        string employeeCategory,
        string accrualFrequency,
        string accrualStart,
        bool autoAccrual,
        bool adjustOnLeaveTaken,
        bool carryForward,
        string? returnCategory = null)
    {
        var setting = new LeaveCategoryPolicySetting
        {
            HrUserId = CurrentHrUserId > 0 ? CurrentHrUserId : 1,
            EmployeeCategory = employeeCategory,
            AccrualFrequency = accrualFrequency,
            AccrualStart = accrualStart,
            AutoAccrual = autoAccrual,
            AdjustOnLeaveTaken = adjustOnLeaveTaken,
            CarryForward = carryForward
        };

        var result = await _leaveTypeService.SaveCategoryPolicySettingAsync(setting);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        var redirectCat = !string.IsNullOrWhiteSpace(returnCategory) && returnCategory != "All"
            ? returnCategory
            : employeeCategory;
        return RedirectToAction(nameof(Index), new { category = redirectCat });
    }
}
