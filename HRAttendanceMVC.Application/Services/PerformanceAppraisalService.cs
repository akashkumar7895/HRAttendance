using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Services;

public class PerformanceAppraisalService : IPerformanceAppraisalService
{
    public const string StatusPendingSubmission = "Pending Employee Submission";
    public const string StatusDraft = "Draft";
    public const string StatusSubmitted = "Submitted";
    public const string StatusUnderReview = "Under Review";
    public const string StatusCompleted = "Completed";

    public static readonly IReadOnlyList<string> AppraisalOutcomes = new[]
    {
        "Meets Expectations",
        "Exceeds Expectations",
        "Increment Recommended",
        "Promotion Recommended",
        "Performance Improvement Plan",
        "No Change"
    };

    private readonly IUnitOfWork _unitOfWork;
    private readonly IAppraisalNotificationService _notificationService;
    private readonly TimeProvider _timeProvider;

    public PerformanceAppraisalService(
        IUnitOfWork unitOfWork,
        IAppraisalNotificationService notificationService,
        TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _notificationService = notificationService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<AppraisalWorkflowItemDto>> GetEmployeeWorkflowAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        var notifications = await _notificationService.GetNotificationsForEmployeeAsync(employeeId, cancellationToken);
        var appraisals = await _unitOfWork.PerformanceAppraisals.GetByEmployeeIdWithDetailsAsync(employeeId, cancellationToken);
        var byNotificationId = appraisals.ToDictionary(x => x.AppraisalNotificationId, x => x);

        return notifications
            .Select(n => BuildWorkflowItem(n, byNotificationId.GetValueOrDefault(n.Id)))
            .ToList();
    }

    public async Task<IReadOnlyList<AppraisalWorkflowItemDto>> GetHrWorkflowAsync(
        int? hrUserId,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        var notifications = await _notificationService.GetNotificationsForHrAsync(hrUserId, cancellationToken: cancellationToken);
        var appraisals = await _unitOfWork.PerformanceAppraisals.GetByHrUserWithDetailsAsync(hrUserId, cancellationToken);
        var byNotificationId = appraisals.ToDictionary(x => x.AppraisalNotificationId, x => x);

        var items = notifications
            .Select(n => BuildWorkflowItem(n, byNotificationId.GetValueOrDefault(n.Id)))
            .ToList();

        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
        {
            var normalized = status.Trim();
            items = normalized.ToLowerInvariant() switch
            {
                "pending" => items.Where(x => x.EffectiveStatus is StatusPendingSubmission or StatusDraft).ToList(),
                "submitted" => items.Where(x => x.EffectiveStatus == StatusSubmitted).ToList(),
                "review" or "underreview" => items.Where(x => x.EffectiveStatus is StatusSubmitted or StatusUnderReview).ToList(),
                "completed" => items.Where(x => x.EffectiveStatus == StatusCompleted).ToList(),
                _ => items.Where(x => string.Equals(x.EffectiveStatus, normalized, StringComparison.OrdinalIgnoreCase)).ToList()
            };
        }

        return items;
    }

    public async Task<ServiceResult<PerformanceAppraisal>> GetOrInitializeForEmployeeAsync(
        int notificationId,
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        var notification = await _unitOfWork.AppraisalNotifications.GetByIdWithEmployeeAsync(notificationId, cancellationToken);
        if (notification == null || notification.EmployeeId != employeeId)
        {
            return ServiceResult<PerformanceAppraisal>.Failed("Appraisal notification not found for your profile.");
        }

        var existing = await _unitOfWork.PerformanceAppraisals.GetByNotificationIdAsync(notificationId, cancellationToken);
        if (existing != null)
        {
            return ServiceResult<PerformanceAppraisal>.Ok(existing);
        }

        var draftModel = new PerformanceAppraisal
        {
            AppraisalNotificationId = notification.Id,
            AppraisalNotification = notification,
            EmployeeId = notification.EmployeeId,
            Employee = notification.Employee,
            HrUserId = notification.HrUserId,
            AppraisalYear = notification.AppraisalYear,
            Status = StatusDraft,
            SelfRating = 3
        };

        return ServiceResult<PerformanceAppraisal>.Ok(draftModel);
    }

    public async Task<ServiceResult<PerformanceAppraisal>> SaveOrSubmitSelfAppraisalAsync(
        int notificationId,
        int employeeId,
        PerformanceAppraisal input,
        bool submitFinal,
        CancellationToken cancellationToken = default)
    {
        var notification = await _unitOfWork.AppraisalNotifications.GetByIdWithEmployeeAsync(notificationId, cancellationToken);
        if (notification == null || notification.EmployeeId != employeeId)
        {
            return ServiceResult<PerformanceAppraisal>.Failed("Appraisal notification not found or does not belong to you.");
        }

        if (string.Equals(notification.Status, AppraisalNotificationService.StatusCompleted, StringComparison.OrdinalIgnoreCase))
        {
            return ServiceResult<PerformanceAppraisal>.Failed("This appraisal cycle has already been completed by HR.");
        }

        var existing = await _unitOfWork.PerformanceAppraisals.GetByNotificationIdAsync(notificationId, cancellationToken);
        if (existing != null && existing.Status is StatusSubmitted or StatusUnderReview or StatusCompleted)
        {
            return ServiceResult<PerformanceAppraisal>.Failed("Self-appraisal has already been submitted and cannot be modified.");
        }

        var achievements = (input.KeyAchievements ?? string.Empty).Trim();
        var goalsDone = (input.GoalsCompleted ?? string.Empty).Trim();

        if (submitFinal)
        {
            if (string.IsNullOrWhiteSpace(achievements))
            {
                return ServiceResult<PerformanceAppraisal>.Failed("Please describe your key achievements before submitting.", nameof(input.KeyAchievements));
            }
            if (string.IsNullOrWhiteSpace(goalsDone))
            {
                return ServiceResult<PerformanceAppraisal>.Failed("Please describe your accomplished goals before submitting.", nameof(input.GoalsCompleted));
            }
            if (input.SelfRating is < 1 or > 5)
            {
                return ServiceResult<PerformanceAppraisal>.Failed("Self-rating must be between 1 and 5.", nameof(input.SelfRating));
            }
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var rating = input.SelfRating is >= 1 and <= 5 ? input.SelfRating : 3;

        if (existing == null)
        {
            existing = new PerformanceAppraisal
            {
                AppraisalNotificationId = notification.Id,
                EmployeeId = notification.EmployeeId,
                HrUserId = notification.HrUserId,
                AppraisalYear = notification.AppraisalYear,
                KeyAchievements = achievements,
                GoalsCompleted = goalsDone,
                Strengths = TrimOrNull(input.Strengths),
                AreasForImprovement = TrimOrNull(input.AreasForImprovement),
                FutureGoals = TrimOrNull(input.FutureGoals),
                SelfRating = rating,
                EmployeeComments = TrimOrNull(input.EmployeeComments),
                Status = submitFinal ? StatusSubmitted : StatusDraft,
                SubmittedAtUtc = submitFinal ? nowUtc : null,
                CreatedAtUtc = nowUtc,
                UpdatedAtUtc = nowUtc
            };
            await _unitOfWork.PerformanceAppraisals.AddAsync(existing, cancellationToken);
        }
        else
        {
            existing.KeyAchievements = achievements;
            existing.GoalsCompleted = goalsDone;
            existing.Strengths = TrimOrNull(input.Strengths);
            existing.AreasForImprovement = TrimOrNull(input.AreasForImprovement);
            existing.FutureGoals = TrimOrNull(input.FutureGoals);
            existing.SelfRating = rating;
            existing.EmployeeComments = TrimOrNull(input.EmployeeComments);
            existing.Status = submitFinal ? StatusSubmitted : StatusDraft;
            if (submitFinal)
            {
                existing.SubmittedAtUtc = nowUtc;
            }
            existing.UpdatedAtUtc = nowUtc;
            _unitOfWork.PerformanceAppraisals.Update(existing);
        }

        if (!notification.IsReadByEmployee)
        {
            notification.IsReadByEmployee = true;
            notification.ReadByEmployeeAtUtc = nowUtc;
        }

        if (submitFinal)
        {
            // Alert HR that employee submitted their self-appraisal for review
            var empName = notification.Employee?.FullName ?? $"Employee #{notification.EmployeeId}";
            notification.HrMessage = $"Self-Appraisal Submitted by {empName} ({notification.Employee?.EmployeeCode ?? ""}) for {notification.DaysCompleted} Days (Year {notification.AppraisalYear}). Ready for HR review.";
            notification.IsReadByHr = false;
            notification.ReadByHrAtUtc = null;
        }

        _unitOfWork.AppraisalNotifications.Update(notification);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return ServiceResult<PerformanceAppraisal>.Ok(
            existing,
            submitFinal
                ? "Self-appraisal submitted successfully! Sent to HR for review."
                : "Self-appraisal saved as draft.");
    }

    public async Task<ServiceResult<PerformanceAppraisal>> GetByIdForEmployeeAsync(
        int appraisalId,
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        var item = await _unitOfWork.PerformanceAppraisals.GetByIdWithDetailsAsync(appraisalId, cancellationToken);
        if (item == null || item.EmployeeId != employeeId)
        {
            return ServiceResult<PerformanceAppraisal>.Failed("Appraisal record not found.");
        }
        return ServiceResult<PerformanceAppraisal>.Ok(item);
    }

    public async Task<ServiceResult<PerformanceAppraisal>> GetByIdForHrAsync(
        int appraisalId,
        int? hrUserId,
        CancellationToken cancellationToken = default)
    {
        var item = await _unitOfWork.PerformanceAppraisals.GetByIdWithDetailsAsync(appraisalId, cancellationToken);
        if (item == null || (hrUserId.HasValue && item.HrUserId != hrUserId.Value))
        {
            return ServiceResult<PerformanceAppraisal>.Failed("Appraisal record not found.");
        }
        return ServiceResult<PerformanceAppraisal>.Ok(item);
    }

    public async Task<ServiceResult<PerformanceAppraisal>> SaveHrReviewAsync(
        int appraisalId,
        int? hrUserId,
        int reviewerUserId,
        string reviewerName,
        int hrRating,
        string hrComments,
        string? outcome,
        decimal? incrementPercent,
        bool finalizeReview,
        CancellationToken cancellationToken = default)
    {
        var item = await _unitOfWork.PerformanceAppraisals.GetByIdWithDetailsAsync(appraisalId, cancellationToken);
        if (item == null || (hrUserId.HasValue && item.HrUserId != hrUserId.Value))
        {
            return ServiceResult<PerformanceAppraisal>.Failed("Appraisal record not found.");
        }

        if (item.Status == StatusDraft)
        {
            return ServiceResult<PerformanceAppraisal>.Failed("Employee has not submitted their self-appraisal yet.");
        }

        if (hrRating is < 1 or > 5)
        {
            return ServiceResult<PerformanceAppraisal>.Failed("HR rating must be between 1 and 5.", nameof(hrRating));
        }

        var trimmedComments = (hrComments ?? string.Empty).Trim();
        if (finalizeReview && string.IsNullOrWhiteSpace(trimmedComments))
        {
            return ServiceResult<PerformanceAppraisal>.Failed("Please enter HR review feedback before completing the appraisal.", nameof(hrComments));
        }

        if (incrementPercent.HasValue && (incrementPercent.Value < 0 || incrementPercent.Value > 100))
        {
            return ServiceResult<PerformanceAppraisal>.Failed("Recommended increment must be between 0% and 100%.", nameof(incrementPercent));
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        item.HrReviewerUserId = reviewerUserId > 0 ? reviewerUserId : null;
        item.HrReviewerName = string.IsNullOrWhiteSpace(reviewerName) ? "HR" : reviewerName.Trim();
        item.HrRating = hrRating;
        item.HrReviewComments = trimmedComments;
        item.AppraisalOutcome = TrimOrNull(outcome);
        item.RecommendedIncrementPercent = incrementPercent;
        item.Status = finalizeReview ? StatusCompleted : StatusUnderReview;
        item.ReviewedAtUtc = finalizeReview ? nowUtc : item.ReviewedAtUtc;
        item.UpdatedAtUtc = nowUtc;
        _unitOfWork.PerformanceAppraisals.Update(item);

        var notification = await _unitOfWork.AppraisalNotifications.GetByIdAsync(item.AppraisalNotificationId, cancellationToken);
        if (notification != null)
        {
            notification.IsReadByHr = true;
            notification.ReadByHrAtUtc ??= nowUtc;
            if (finalizeReview)
            {
                notification.Status = AppraisalNotificationService.StatusCompleted;
                notification.IsReadByEmployee = false;
                notification.ReadByEmployeeAtUtc = null;
                notification.EmployeeMessage = $"Your Year {item.AppraisalYear} appraisal review has been completed by HR (Rating: {hrRating}/5"
                    + (!string.IsNullOrWhiteSpace(item.AppraisalOutcome) ? $", Outcome: {item.AppraisalOutcome}" : "")
                    + "). Open Performance Appraisals to view HR feedback.";

                var emp = await _unitOfWork.Employees.GetByIdAsync(item.EmployeeId, cancellationToken);
                if (emp != null)
                {
                    emp.LastAppraisalDate = notification.MilestoneDate.Date;
                    emp.NextAppraisalDate = null;
                    _unitOfWork.Employees.Update(emp);
                }
            }
            _unitOfWork.AppraisalNotifications.Update(notification);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return ServiceResult<PerformanceAppraisal>.Ok(
            item,
            finalizeReview
                ? "Appraisal review completed and shared with the employee."
                : "HR review saved as Under Review.");
    }

    private static AppraisalWorkflowItemDto BuildWorkflowItem(AppraisalNotification notification, PerformanceAppraisal? appraisal)
    {
        var effectiveStatus = appraisal != null
            ? appraisal.Status
            : (string.Equals(notification.Status, AppraisalNotificationService.StatusCompleted, StringComparison.OrdinalIgnoreCase)
                ? StatusCompleted
                : StatusPendingSubmission);

        return new AppraisalWorkflowItemDto
        {
            Notification = notification,
            Appraisal = appraisal,
            EmployeeName = notification.Employee?.FullName ?? $"Employee #{notification.EmployeeId}",
            EmployeeCode = notification.Employee?.EmployeeCode ?? "",
            Department = notification.Employee?.Department ?? "-",
            Designation = notification.Employee?.Designation ?? "-",
            JoiningDate = notification.Employee?.JoiningDate ?? notification.JoiningDateSnapshot,
            EffectiveStatus = effectiveStatus
        };
    }

    private static string? TrimOrNull(string? val) =>
        string.IsNullOrWhiteSpace(val) ? null : val.Trim();
}
