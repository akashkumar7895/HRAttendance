using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Application.Services;

public class AppraisalNotificationService : IAppraisalNotificationService
{
    public const int AppraisalCycleDays = 365;
    public const string StatusDue = "Due";
    public const string StatusCompleted = "Completed";

    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public AppraisalNotificationService(IUnitOfWork unitOfWork, TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<int> EnsureDueAppraisalNotificationsAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var today = TimeHelper.NowFrom(_timeProvider).Date;
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        var activeEmployees = await _unitOfWork.Employees.GetActiveEmployeesOrderedByNameAsync(hrUserId, cancellationToken);
        var existingAll = await _unitOfWork.AppraisalNotifications.GetByHrUserAsync(hrUserId, cancellationToken);
        var existingByEmployee = existingAll
            .GroupBy(x => x.EmployeeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        int createdCount = 0;
        bool dirty = false;

        foreach (var emp in activeEmployees)
        {
            var anchorDate = (emp.LastAppraisalDate ?? emp.JoiningDate).Date;
            var anchorLabel = emp.LastAppraisalDate.HasValue ? "last appraisal" : "joining date";
            existingByEmployee.TryGetValue(emp.Id, out var empNotes);

            bool isDue = false;
            DateTime targetMilestoneDate;
            int targetYearNumber;
            int displayDays;

            if (emp.NextAppraisalDate.HasValue)
            {
                var overrideDate = emp.NextAppraisalDate.Value.Date;
                if (today >= overrideDate)
                {
                    bool completedThisDate = empNotes != null && empNotes.Any(n =>
                        n.MilestoneDate.Date == overrideDate &&
                        string.Equals(n.Status, StatusCompleted, StringComparison.OrdinalIgnoreCase));

                    if (!completedThisDate)
                    {
                        isDue = true;
                    }
                }
                targetMilestoneDate = overrideDate;
                displayDays = Math.Max(0, (overrideDate - anchorDate).Days);
                var completedMax = empNotes?.Where(n => string.Equals(n.Status, StatusCompleted, StringComparison.OrdinalIgnoreCase))
                    .Select(n => n.AppraisalYear)
                    .DefaultIfEmpty(0)
                    .Max() ?? 0;
                targetYearNumber = completedMax + 1;
            }
            else
            {
                var daysSinceAnchor = (today - anchorDate).Days;
                var completedCycles = daysSinceAnchor >= AppraisalCycleDays ? (daysSinceAnchor / AppraisalCycleDays) : 0;

                if (completedCycles < 1)
                {
                    // Remove any stale "Due" notifications since anchor moved or 365 days not reached yet
                    if (empNotes != null)
                    {
                        foreach (var stale in empNotes.Where(n => string.Equals(n.Status, StatusDue, StringComparison.OrdinalIgnoreCase)))
                        {
                            _unitOfWork.AppraisalNotifications.Delete(stale);
                            dirty = true;
                        }
                    }
                    continue;
                }

                targetMilestoneDate = anchorDate.AddDays(AppraisalCycleDays * completedCycles);
                displayDays = AppraisalCycleDays * completedCycles;

                // Determine cycle year cleanly without colliding with already completed years when LastAppraisalDate changed
                var completedMax = empNotes?.Where(n => string.Equals(n.Status, StatusCompleted, StringComparison.OrdinalIgnoreCase))
                    .Select(n => n.AppraisalYear)
                    .DefaultIfEmpty(0)
                    .Max() ?? 0;

                targetYearNumber = completedCycles > completedMax ? completedCycles : completedMax + 1;

                bool completedThisDate = empNotes != null && empNotes.Any(n =>
                    n.MilestoneDate.Date == targetMilestoneDate &&
                    string.Equals(n.Status, StatusCompleted, StringComparison.OrdinalIgnoreCase));

                isDue = !completedThisDate;
            }

            if (!isDue)
            {
                if (empNotes != null)
                {
                    foreach (var stale in empNotes.Where(n => string.Equals(n.Status, StatusDue, StringComparison.OrdinalIgnoreCase)))
                    {
                        _unitOfWork.AppraisalNotifications.Delete(stale);
                        dirty = true;
                    }
                }
                continue;
            }

            // Check if a "Due" notification already exists for this employee
            var existingDue = empNotes?.FirstOrDefault(n => string.Equals(n.Status, StatusDue, StringComparison.OrdinalIgnoreCase));
            var yearOrdinal = FormatOrdinal(targetYearNumber);
            var yearLabel = targetYearNumber == 1 ? "year" : "years";
            var title = emp.NextAppraisalDate.HasValue
                ? $"Appraisal Due ({targetMilestoneDate:dd-MM-yyyy})"
                : $"{yearOrdinal} Year Appraisal Milestone ({displayDays} Days)";
            var empMessage = emp.NextAppraisalDate.HasValue
                ? $"Hello {emp.FirstName}! Your appraisal date ({targetMilestoneDate:dd-MM-yyyy}) has arrived ({displayDays} days since {anchorLabel} on {anchorDate:dd-MM-yyyy}). Please complete your self-appraisal."
                : $"Congratulations {emp.FirstName}! You have completed {targetYearNumber} {yearLabel} ({displayDays} days) since your {anchorLabel} ({anchorDate:dd-MM-yyyy}). Your automatic appraisal notification has been triggered.";
            var hrMessage = $"Appraisal Due: {emp.FullName} ({emp.EmployeeCode}, {emp.Department}) reached appraisal date {targetMilestoneDate:dd-MM-yyyy} ({displayDays} days since {anchorLabel} {anchorDate:dd-MM-yyyy}). Please review and conduct their appraisal.";

            if (existingDue != null)
            {
                if (existingDue.MilestoneDate.Date != targetMilestoneDate || existingDue.JoiningDateSnapshot.Date != anchorDate)
                {
                    existingDue.AppraisalYear = targetYearNumber;
                    existingDue.DaysCompleted = displayDays;
                    existingDue.JoiningDateSnapshot = anchorDate;
                    existingDue.MilestoneDate = targetMilestoneDate;
                    existingDue.Title = title;
                    existingDue.EmployeeMessage = empMessage;
                    existingDue.HrMessage = hrMessage;
                    existingDue.IsReadByEmployee = false;
                    existingDue.ReadByEmployeeAtUtc = null;
                    existingDue.IsReadByHr = false;
                    existingDue.ReadByHrAtUtc = null;
                    _unitOfWork.AppraisalNotifications.Update(existingDue);
                    createdCount++;
                    dirty = true;
                }
                continue;
            }

            var notification = new AppraisalNotification
            {
                EmployeeId = emp.Id,
                HrUserId = emp.HrUserId,
                AppraisalYear = targetYearNumber,
                DaysCompleted = displayDays,
                JoiningDateSnapshot = anchorDate,
                MilestoneDate = targetMilestoneDate,
                Title = title,
                EmployeeMessage = empMessage,
                HrMessage = hrMessage,
                IsReadByEmployee = false,
                IsReadByHr = false,
                Status = StatusDue,
                CreatedAtUtc = utcNow
            };

            await _unitOfWork.AppraisalNotifications.AddAsync(notification, cancellationToken);
            createdCount++;
            dirty = true;
        }

        if (dirty)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return createdCount;
    }

    public async Task<IReadOnlyList<AppraisalNotification>> GetNotificationsForHrAsync(
        int? hrUserId,
        bool unreadOnly = false,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureDueAppraisalNotificationsAsync(hrUserId, cancellationToken);
        var items = await _unitOfWork.AppraisalNotifications.GetByHrUserAsync(hrUserId, cancellationToken);

        IEnumerable<AppraisalNotification> filtered = items;
        if (unreadOnly)
        {
            filtered = filtered.Where(x => !x.IsReadByHr);
        }
        if (!string.IsNullOrWhiteSpace(status))
        {
            filtered = filtered.Where(x => string.Equals(x.Status, status.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        return filtered.ToList();
    }

    public async Task<IReadOnlyList<AppraisalNotification>> GetNotificationsForEmployeeAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        var emp = await _unitOfWork.Employees.GetByIdAsync(employeeId, cancellationToken);
        if (emp != null && emp.IsActive)
        {
            await EnsureDueAppraisalNotificationsAsync(emp.HrUserId, cancellationToken);
        }

        return await _unitOfWork.AppraisalNotifications.GetByEmployeeIdAsync(employeeId, cancellationToken);
    }

    public async Task<IReadOnlyList<AppraisalUpcomingDto>> GetUpcomingMilestonesForHrAsync(
        int? hrUserId,
        int withinDays = 30,
        CancellationToken cancellationToken = default)
    {
        var all = await GetEmployeeAppraisalScheduleForHrAsync(hrUserId, cancellationToken);
        return all
            .Where(x => x.DaysRemaining > 0 && x.DaysRemaining <= withinDays)
            .OrderBy(x => x.DaysRemaining)
            .ThenBy(x => x.EmployeeName)
            .ToList();
    }

    public async Task<IReadOnlyList<AppraisalUpcomingDto>> GetEmployeeAppraisalScheduleForHrAsync(
        int? hrUserId,
        CancellationToken cancellationToken = default)
    {
        var today = TimeHelper.NowFrom(_timeProvider).Date;
        var activeEmployees = await _unitOfWork.Employees.GetActiveEmployeesOrderedByNameAsync(hrUserId, cancellationToken);
        var existingAll = await _unitOfWork.AppraisalNotifications.GetByHrUserAsync(hrUserId, cancellationToken);
        var existingByEmployee = existingAll
            .GroupBy(x => x.EmployeeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var schedule = new List<AppraisalUpcomingDto>();
        foreach (var emp in activeEmployees)
        {
            var anchor = (emp.LastAppraisalDate ?? emp.JoiningDate).Date;
            var daysCompleted = Math.Max(0, (today - anchor).Days);
            existingByEmployee.TryGetValue(emp.Id, out var notes);
            var completedCount = notes?.Count(n => string.Equals(n.Status, StatusCompleted, StringComparison.OrdinalIgnoreCase)) ?? 0;

            DateTime effectiveNextDate;
            int upcomingYear;
            if (emp.NextAppraisalDate.HasValue)
            {
                effectiveNextDate = emp.NextAppraisalDate.Value.Date;
                upcomingYear = completedCount + 1;
            }
            else
            {
                var nextCycle = Math.Max(1, (daysCompleted / AppraisalCycleDays) + 1);
                // If an earlier cycle is still Due (already passed), highlight that or next milestone
                var hasDue = notes?.FirstOrDefault(n => string.Equals(n.Status, StatusDue, StringComparison.OrdinalIgnoreCase));
                if (hasDue != null)
                {
                    effectiveNextDate = hasDue.MilestoneDate.Date;
                    upcomingYear = hasDue.AppraisalYear;
                }
                else
                {
                    effectiveNextDate = anchor.AddDays(AppraisalCycleDays * nextCycle);
                    upcomingYear = Math.Max(completedCount + 1, nextCycle);
                }
            }

            var daysRemaining = (effectiveNextDate - today).Days;
            schedule.Add(new AppraisalUpcomingDto
            {
                EmployeeId = emp.Id,
                EmployeeName = emp.FullName,
                EmployeeCode = emp.EmployeeCode,
                Department = emp.Department,
                Designation = emp.Designation,
                JoiningDate = emp.JoiningDate.Date,
                LastAppraisalDate = emp.LastAppraisalDate?.Date,
                NextAppraisalDateOverride = emp.NextAppraisalDate?.Date,
                NextMilestoneDate = effectiveNextDate,
                DaysCompleted = daysCompleted,
                DaysRemaining = Math.Max(0, daysRemaining),
                UpcomingYear = upcomingYear,
                IsDueNow = daysRemaining <= 0
            });
        }

        return schedule
            .OrderByDescending(x => x.IsDueNow)
            .ThenBy(x => x.DaysRemaining)
            .ThenBy(x => x.EmployeeName)
            .ToList();
    }

    public async Task<int> GetUnreadCountForHrAsync(int? hrUserId, CancellationToken cancellationToken = default)
    {
        var items = await GetNotificationsForHrAsync(hrUserId, unreadOnly: true, cancellationToken: cancellationToken);
        return items.Count;
    }

    public async Task<int> GetUnreadCountForEmployeeAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        var items = await GetNotificationsForEmployeeAsync(employeeId, cancellationToken);
        return items.Count(x => !x.IsReadByEmployee);
    }

    public async Task<ServiceResult> MarkAsReadByHrAsync(int notificationId, int? hrUserId, CancellationToken cancellationToken = default)
    {
        var item = await _unitOfWork.AppraisalNotifications.GetByIdAsync(notificationId, cancellationToken);
        if (item == null || (hrUserId.HasValue && item.HrUserId != hrUserId.Value))
        {
            return ServiceResult.Failed("Appraisal notification not found.");
        }

        if (!item.IsReadByHr)
        {
            item.IsReadByHr = true;
            item.ReadByHrAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
            _unitOfWork.AppraisalNotifications.Update(item);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return ServiceResult.Ok("Notification marked as read.");
    }

    public async Task<ServiceResult> MarkAllAsReadByHrAsync(int? hrUserId, CancellationToken cancellationToken = default)
    {
        var items = await _unitOfWork.AppraisalNotifications.GetByHrUserAsync(hrUserId, cancellationToken);
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        bool dirty = false;

        foreach (var item in items)
        {
            if (!item.IsReadByHr)
            {
                item.IsReadByHr = true;
                item.ReadByHrAtUtc = nowUtc;
                _unitOfWork.AppraisalNotifications.Update(item);
                dirty = true;
            }
        }

        if (dirty)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return ServiceResult.Ok("All appraisal notifications marked as read.");
    }

    public async Task<ServiceResult> MarkAsReadByEmployeeAsync(int notificationId, int employeeId, CancellationToken cancellationToken = default)
    {
        var item = await _unitOfWork.AppraisalNotifications.GetByIdAsync(notificationId, cancellationToken);
        if (item == null || item.EmployeeId != employeeId)
        {
            return ServiceResult.Failed("Appraisal notification not found.");
        }

        if (!item.IsReadByEmployee)
        {
            item.IsReadByEmployee = true;
            item.ReadByEmployeeAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
            _unitOfWork.AppraisalNotifications.Update(item);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return ServiceResult.Ok("Notification marked as read.");
    }

    public async Task<ServiceResult> MarkAllAsReadByEmployeeAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        var items = await _unitOfWork.AppraisalNotifications.GetByEmployeeIdAsync(employeeId, cancellationToken);
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        bool dirty = false;

        foreach (var item in items)
        {
            if (!item.IsReadByEmployee)
            {
                item.IsReadByEmployee = true;
                item.ReadByEmployeeAtUtc = nowUtc;
                _unitOfWork.AppraisalNotifications.Update(item);
                dirty = true;
            }
        }

        if (dirty)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return ServiceResult.Ok("All appraisal notifications marked as read.");
    }

    public async Task<ServiceResult> MarkAppraisalCompletedAsync(int notificationId, int? hrUserId, CancellationToken cancellationToken = default)
    {
        var item = await _unitOfWork.AppraisalNotifications.GetByIdAsync(notificationId, cancellationToken);
        if (item == null || (hrUserId.HasValue && item.HrUserId != hrUserId.Value))
        {
            return ServiceResult.Failed("Appraisal notification not found.");
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        item.Status = StatusCompleted;
        if (!item.IsReadByHr)
        {
            item.IsReadByHr = true;
            item.ReadByHrAtUtc = nowUtc;
        }
        _unitOfWork.AppraisalNotifications.Update(item);

        var emp = await _unitOfWork.Employees.GetByIdAsync(item.EmployeeId, cancellationToken);
        if (emp != null)
        {
            emp.LastAppraisalDate = item.MilestoneDate.Date;
            emp.NextAppraisalDate = null;
            _unitOfWork.Employees.Update(emp);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return ServiceResult.Ok("Appraisal marked as completed.");
    }

    private static string FormatOrdinal(int number)
    {
        if (number <= 0) return number.ToString();
        return (number % 100) switch
        {
            11 or 12 or 13 => $"{number}th",
            _ => (number % 10) switch
            {
                1 => $"{number}st",
                2 => $"{number}nd",
                3 => $"{number}rd",
                _ => $"{number}th"
            }
        };
    }
}
