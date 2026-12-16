using System.Security.Claims;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Admin,HR,Employee")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AppraisalNotificationController : Controller
{
    private readonly IAppraisalNotificationService _appraisalService;
    private readonly IEmployeeService _employeeService;
    private readonly TimeProvider _timeProvider;
    private readonly IPerformanceAppraisalService? _performanceAppraisalService;

    public AppraisalNotificationController(
        IAppraisalNotificationService appraisalService,
        IEmployeeService employeeService,
        TimeProvider? timeProvider = null,
        IPerformanceAppraisalService? performanceAppraisalService = null)
    {
        _appraisalService = appraisalService;
        _employeeService = employeeService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _performanceAppraisalService = performanceAppraisalService;
    }

    private bool IsEmployeeRole => User.IsInRole("Employee");
    private bool IsHrOrAdminRole => User.IsInRole("Admin") || User.IsInRole("HR");
    private int? HrScopeId => PermissionConstants.GetOrganizationScopeId(User);

    private async Task<HRAttendanceMVC.Domain.Enities.Employee?> GetCurrentEmployeeAsync()
    {
        var email = User.FindFirst(ClaimTypes.Email)?.Value;
        if (string.IsNullOrWhiteSpace(email)) return null;
        return await _employeeService.GetEmployeeByEmailAsync(email);
    }

    public async Task<IActionResult> Index(string? filter = null)
    {
        var today = TimeHelper.NowFrom(_timeProvider).Date;
        ViewBag.TodayDate = today;

        if (IsEmployeeRole)
        {
            var emp = await GetCurrentEmployeeAsync();
            if (emp == null)
            {
                ViewBag.IsEmployeeView = true;
                ViewBag.EmployeeNotFound = true;
                ViewBag.UnreadCount = 0;
                return View(new List<AppraisalNotification>());
            }

            var items = await _appraisalService.GetNotificationsForEmployeeAsync(emp.Id);
            var anchor = (emp.LastAppraisalDate ?? emp.JoiningDate).Date;
            var daysSinceAnchor = Math.Max(0, (today - anchor).Days);
            var nextYear = (daysSinceAnchor / 365) + 1;
            var nextMilestoneDays = nextYear * 365;
            var effectiveNextDate = emp.NextAppraisalDate?.Date ?? anchor.AddDays(nextMilestoneDays);

            ViewBag.IsEmployeeView = true;
            ViewBag.EmployeeProfile = emp;
            ViewBag.DaysInOrg = Math.Max(0, (today - emp.JoiningDate.Date).Days);
            ViewBag.DaysRemaining = Math.Max(0, (effectiveNextDate - today).Days);
            ViewBag.NextMilestoneDate = effectiveNextDate;
            ViewBag.NextAppraisalYear = nextYear;
            ViewBag.UnreadCount = items.Count(x => !x.IsReadByEmployee);
            ViewBag.Filter = filter ?? "all";
            if (_performanceAppraisalService != null)
            {
                var wf = await _performanceAppraisalService.GetEmployeeWorkflowAsync(emp.Id);
                ViewBag.AppraisalMap = wf.Where(x => x.Appraisal != null).ToDictionary(x => x.Notification.Id, x => x.Appraisal!);
            }
            return View(items);
        }

        if (!IsHrOrAdminRole)
        {
            return Forbid();
        }

        var scopeId = HrScopeId;
        var allHrNotifications = await _appraisalService.GetNotificationsForHrAsync(scopeId);
        var normalizedFilter = (filter ?? "all").Trim().ToLowerInvariant();

        IReadOnlyList<AppraisalNotification> displayList = normalizedFilter switch
        {
            "unread" => allHrNotifications.Where(x => !x.IsReadByHr).ToList(),
            "due" => allHrNotifications.Where(x => string.Equals(x.Status, "Due", StringComparison.OrdinalIgnoreCase)).ToList(),
            "completed" => allHrNotifications.Where(x => string.Equals(x.Status, "Completed", StringComparison.OrdinalIgnoreCase)).ToList(),
            _ => allHrNotifications
        };

        var upcoming = await _appraisalService.GetUpcomingMilestonesForHrAsync(scopeId, withinDays: 30);
        var schedule = await _appraisalService.GetEmployeeAppraisalScheduleForHrAsync(scopeId);

        ViewBag.IsEmployeeView = false;
        ViewBag.Filter = normalizedFilter;
        ViewBag.TotalCount = allHrNotifications.Count;
        ViewBag.UnreadCount = allHrNotifications.Count(x => !x.IsReadByHr);
        ViewBag.DueCount = allHrNotifications.Count(x => string.Equals(x.Status, "Due", StringComparison.OrdinalIgnoreCase));
        ViewBag.CompletedCount = allHrNotifications.Count(x => string.Equals(x.Status, "Completed", StringComparison.OrdinalIgnoreCase));
        ViewBag.UpcomingMilestones = upcoming;
        ViewBag.EmployeeSchedule = schedule;
        if (_performanceAppraisalService != null)
        {
            var hrWf = await _performanceAppraisalService.GetHrWorkflowAsync(scopeId);
            ViewBag.AppraisalMap = hrWf.Where(x => x.Appraisal != null).ToDictionary(x => x.Notification.Id, x => x.Appraisal!);
        }

        return View(displayList);
    }

    [HttpGet]
    public async Task<IActionResult> Summary()
    {
        if (IsEmployeeRole)
        {
            var emp = await GetCurrentEmployeeAsync();
            if (emp == null)
            {
                return Json(new { unreadCount = 0, items = Array.Empty<object>() });
            }

            var items = await _appraisalService.GetNotificationsForEmployeeAsync(emp.Id);
            var unread = items.Count(x => !x.IsReadByEmployee);
            var payload = items.Take(8).Select(n => new
            {
                id = n.Id,
                title = n.Title,
                message = n.EmployeeMessage,
                employeeName = emp.FullName,
                milestoneDate = n.MilestoneDate.ToString("dd-MM-yyyy"),
                daysCompleted = n.DaysCompleted,
                isRead = n.IsReadByEmployee,
                status = n.Status
            });

            return Json(new { unreadCount = unread, isEmployee = true, items = payload });
        }

        if (!IsHrOrAdminRole)
        {
            return Json(new { unreadCount = 0, items = Array.Empty<object>() });
        }

        var hrItems = await _appraisalService.GetNotificationsForHrAsync(HrScopeId);
        var hrUnread = hrItems.Count(x => !x.IsReadByHr);
        var hrPayload = hrItems.Take(8).Select(n => new
        {
            id = n.Id,
            title = n.Title,
            message = n.HrMessage,
            employeeName = n.Employee?.FullName ?? $"Employee #{n.EmployeeId}",
            employeeCode = n.Employee?.EmployeeCode ?? "",
            milestoneDate = n.MilestoneDate.ToString("dd-MM-yyyy"),
            daysCompleted = n.DaysCompleted,
            isRead = n.IsReadByHr,
            status = n.Status
        });

        return Json(new { unreadCount = hrUnread, isEmployee = false, items = hrPayload });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkRead(int id, string? returnUrl = null)
    {
        ServiceResult result;
        if (IsEmployeeRole)
        {
            var emp = await GetCurrentEmployeeAsync();
            if (emp == null) return NotFound();
            result = await _appraisalService.MarkAsReadByEmployeeAsync(id, emp.Id);
        }
        else if (IsHrOrAdminRole)
        {
            result = await _appraisalService.MarkAsReadByHrAsync(id, HrScopeId);
        }
        else
        {
            return Forbid();
        }

        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            return Json(new { success = result.Success, message = result.Message });
        }

        if (TempData != null)
        {
            TempData[result.Success ? "Success" : "Error"] = result.Message;
        }
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllRead(string? returnUrl = null)
    {
        ServiceResult result;
        if (IsEmployeeRole)
        {
            var emp = await GetCurrentEmployeeAsync();
            if (emp == null) return NotFound();
            result = await _appraisalService.MarkAllAsReadByEmployeeAsync(emp.Id);
        }
        else if (IsHrOrAdminRole)
        {
            result = await _appraisalService.MarkAllAsReadByHrAsync(HrScopeId);
        }
        else
        {
            return Forbid();
        }

        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            return Json(new { success = result.Success, message = result.Message });
        }

        if (TempData != null)
        {
            TempData[result.Success ? "Success" : "Error"] = result.Message;
        }
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkCompleted(int id, string? returnUrl = null)
    {
        var result = await _appraisalService.MarkAppraisalCompletedAsync(id, HrScopeId);
        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            return Json(new { success = result.Success, message = result.Message });
        }

        if (TempData != null)
        {
            TempData[result.Success ? "Success" : "Error"] = result.Message;
        }
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }
        return RedirectToAction(nameof(Index));
    }
}
