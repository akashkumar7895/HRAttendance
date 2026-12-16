using System.Security.Claims;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Application.Services;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Admin,HR,Employee")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class PerformanceAppraisalController : Controller
{
    private readonly IPerformanceAppraisalService _appraisalWorkflowService;
    private readonly IEmployeeService _employeeService;

    public PerformanceAppraisalController(
        IPerformanceAppraisalService appraisalWorkflowService,
        IEmployeeService employeeService)
    {
        _appraisalWorkflowService = appraisalWorkflowService;
        _employeeService = employeeService;
    }

    private bool IsEmployeeRole => User.IsInRole("Employee");
    private bool IsHrOrAdminRole => User.IsInRole("Admin") || User.IsInRole("HR");
    private int? HrScopeId => PermissionConstants.GetOrganizationScopeId(User);
    private int CurrentUserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
    private string CurrentUserName => User.FindFirst(ClaimTypes.Name)?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "HR";

    private async Task<HRAttendanceMVC.Domain.Enities.Employee?> GetCurrentEmployeeAsync()
    {
        var email = User.FindFirst(ClaimTypes.Email)?.Value;
        if (string.IsNullOrWhiteSpace(email)) return null;
        return await _employeeService.GetEmployeeByEmailAsync(email);
    }

    public async Task<IActionResult> Index(string? status = null)
    {
        if (IsEmployeeRole)
        {
            var emp = await GetCurrentEmployeeAsync();
            if (emp == null)
            {
                ViewBag.IsEmployeeView = true;
                ViewBag.EmployeeNotFound = true;
                return View(new List<AppraisalWorkflowItemDto>());
            }

            var items = await _appraisalWorkflowService.GetEmployeeWorkflowAsync(emp.Id);
            ViewBag.IsEmployeeView = true;
            ViewBag.EmployeeProfile = emp;
            ViewBag.StatusFilter = status ?? "all";
            return View(items);
        }

        if (!IsHrOrAdminRole)
        {
            return Forbid();
        }

        var scopeId = HrScopeId;
        var allItems = await _appraisalWorkflowService.GetHrWorkflowAsync(scopeId);
        var normalizedFilter = (status ?? "all").Trim().ToLowerInvariant();
        var filteredItems = normalizedFilter == "all"
            ? allItems
            : await _appraisalWorkflowService.GetHrWorkflowAsync(scopeId, normalizedFilter);

        ViewBag.IsEmployeeView = false;
        ViewBag.StatusFilter = normalizedFilter;
        ViewBag.TotalCount = allItems.Count;
        ViewBag.PendingSubmissionCount = allItems.Count(x => x.EffectiveStatus is PerformanceAppraisalService.StatusPendingSubmission or PerformanceAppraisalService.StatusDraft);
        ViewBag.SubmittedCount = allItems.Count(x => x.EffectiveStatus == PerformanceAppraisalService.StatusSubmitted);
        ViewBag.UnderReviewCount = allItems.Count(x => x.EffectiveStatus == PerformanceAppraisalService.StatusUnderReview);
        ViewBag.CompletedCount = allItems.Count(x => x.EffectiveStatus == PerformanceAppraisalService.StatusCompleted);

        return View(filteredItems);
    }

    [HttpGet]
    public async Task<IActionResult> Submit(int notificationId)
    {
        var emp = await GetCurrentEmployeeAsync();
        if (emp == null)
        {
            if (TempData != null) TempData["Error"] = "Employee profile not found for your account.";
            return RedirectToAction(nameof(Index));
        }

        var result = await _appraisalWorkflowService.GetOrInitializeForEmployeeAsync(notificationId, emp.Id);
        if (!result.Success || result.Data == null)
        {
            if (TempData != null) TempData["Error"] = result.Message ?? "Unable to open self-appraisal form.";
            return RedirectToAction(nameof(Index));
        }

        if (result.Data.Id > 0 && result.Data.Status is PerformanceAppraisalService.StatusSubmitted or PerformanceAppraisalService.StatusUnderReview or PerformanceAppraisalService.StatusCompleted)
        {
            return RedirectToAction(nameof(Details), new { id = result.Data.Id });
        }

        return View(result.Data);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit(int notificationId, PerformanceAppraisal model, string? actionType = "submit")
    {
        var emp = await GetCurrentEmployeeAsync();
        if (emp == null)
        {
            return Forbid();
        }

        bool submitFinal = !string.Equals(actionType, "draft", StringComparison.OrdinalIgnoreCase);

        if (!submitFinal)
        {
            ModelState.Remove(nameof(model.KeyAchievements));
            ModelState.Remove(nameof(model.GoalsCompleted));
        }

        var result = await _appraisalWorkflowService.SaveOrSubmitSelfAppraisalAsync(notificationId, emp.Id, model, submitFinal);
        if (!result.Success)
        {
            foreach (var err in result.Errors)
            {
                ModelState.AddModelError(err.Key, err.Value);
            }
            if (result.Errors.Count == 0 && !string.IsNullOrEmpty(result.Message))
            {
                ModelState.AddModelError(string.Empty, result.Message);
            }

            var reloaded = await _appraisalWorkflowService.GetOrInitializeForEmployeeAsync(notificationId, emp.Id);
            if (reloaded.Data != null)
            {
                model.AppraisalNotification = reloaded.Data.AppraisalNotification;
                model.Employee = reloaded.Data.Employee;
                model.AppraisalYear = reloaded.Data.AppraisalYear;
            }
            model.AppraisalNotificationId = notificationId;
            return View(model);
        }

        if (TempData != null) TempData["Success"] = result.Message;
        return submitFinal && result.Data != null
            ? RedirectToAction(nameof(Details), new { id = result.Data.Id })
            : RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        if (IsEmployeeRole)
        {
            var emp = await GetCurrentEmployeeAsync();
            if (emp == null) return Forbid();
            var empRes = await _appraisalWorkflowService.GetByIdForEmployeeAsync(id, emp.Id);
            if (!empRes.Success || empRes.Data == null) return NotFound();
            ViewBag.IsHrOrAdmin = false;
            return View(empRes.Data);
        }

        if (!IsHrOrAdminRole) return Forbid();

        var hrRes = await _appraisalWorkflowService.GetByIdForHrAsync(id, HrScopeId);
        if (!hrRes.Success || hrRes.Data == null) return NotFound();
        ViewBag.IsHrOrAdmin = true;
        return View(hrRes.Data);
    }

    [HttpGet]
    [Authorize(Roles = "Admin,HR")]
    public async Task<IActionResult> Review(int id)
    {
        var res = await _appraisalWorkflowService.GetByIdForHrAsync(id, HrScopeId);
        if (!res.Success || res.Data == null)
        {
            return NotFound();
        }

        if (res.Data.Status == PerformanceAppraisalService.StatusDraft)
        {
            if (TempData != null) TempData["Error"] = "Employee has saved a draft but has not submitted the self-appraisal yet.";
            return RedirectToAction(nameof(Index));
        }

        ViewBag.OutcomeOptions = PerformanceAppraisalService.AppraisalOutcomes;
        return View(res.Data);
    }

    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(
        int id,
        int hrRating,
        string hrReviewComments,
        string? appraisalOutcome,
        decimal? recommendedIncrementPercent,
        string? actionType = "complete")
    {
        bool finalize = !string.Equals(actionType, "save", StringComparison.OrdinalIgnoreCase);

        var res = await _appraisalWorkflowService.SaveHrReviewAsync(
            id,
            HrScopeId,
            CurrentUserId,
            CurrentUserName,
            hrRating,
            hrReviewComments,
            appraisalOutcome,
            recommendedIncrementPercent,
            finalize);

        if (!res.Success)
        {
            foreach (var err in res.Errors)
            {
                ModelState.AddModelError(err.Key, err.Value);
            }
            if (res.Errors.Count == 0 && !string.IsNullOrEmpty(res.Message))
            {
                ModelState.AddModelError(string.Empty, res.Message);
            }

            var existing = await _appraisalWorkflowService.GetByIdForHrAsync(id, HrScopeId);
            if (existing.Data == null) return NotFound();
            existing.Data.HrRating = hrRating;
            existing.Data.HrReviewComments = hrReviewComments;
            existing.Data.AppraisalOutcome = appraisalOutcome;
            existing.Data.RecommendedIncrementPercent = recommendedIncrementPercent;
            ViewBag.OutcomeOptions = PerformanceAppraisalService.AppraisalOutcomes;
            return View(existing.Data);
        }

        if (TempData != null) TempData["Success"] = res.Message;
        return RedirectToAction(nameof(Details), new { id });
    }
}
