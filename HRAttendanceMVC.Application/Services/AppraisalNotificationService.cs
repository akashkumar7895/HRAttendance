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
            var joiningDate = emp.JoiningDate.Date;
            var daysCompleted = (today - joiningDate).Days;
            var completedYears = daysCompleted >= AppraisalCycleDays ? (daysCompleted / AppraisalCycleDays) : 0;

            existingByEmployee.TryGetValue(emp.Id, out var empNotes);

            // If HR corrected JoiningDate forward and a pending "Due" notification is no longer earned, clean it up
            if (empNotes != null)
            {
                foreach (var oldNote in empNotes)
                {
                    if (string.Equals(oldNote.Status, StatusDue, StringComparison.OrdinalIgnoreCase)
                        && (oldNote.AppraisalYear > completedYears || oldNote.JoiningDateSnapshot.Date != joiningDate))
                    {
                        _unitOfWork.AppraisalNotifications.Delete(oldNote);
                        dirty = true;
                    }
                }
            }

            if (completedYears < 1)
            {
                continue;
            }

            bool alreadyExistsForCurrentCycle = empNotes != null && empNotes.Any(n =>
                n.AppraisalYear == completedYears &&
                n.JoiningDateSnapshot.Date == joiningDate);

            if (alreadyExistsForCurrentCycle)
            {
                continue;
            }

            var milestoneDays = AppraisalCycleDays * completedYears;
            var milestoneDate = joiningDate.AddDays(milestoneDays);
            var yearOrdinal = FormatOrdinal(completedYears);
            var yearLabel = completedYears == 1 ? "year" : "years";

            var notification = new AppraisalNotification
            {
                EmployeeId = emp.Id,
                HrUserId = emp.HrUserId,
                AppraisalYear = completedYears,
                DaysCompleted = milestoneDays,
                JoiningDateSnapshot = joiningDate,
                MilestoneDate = milestoneDate,
                Title = $"{yearOrdinal} Year Appraisal Milestone ({milestoneDays} Days)",
                EmployeeMessage = $"Congratulations {emp.FirstName}! You have completed {completedYears} {yearLabel} ({milestoneDays} days) in the organization since {joiningDate:dd-MM-yyyy}. Your automatic appraisal notification has been triggered.",
                HrMessage = $"Appraisal Due: {emp.FullName} ({emp.EmployeeCode}, {emp.Department}) has completed {milestoneDays} days ({completedYears} {yearLabel}) in the organization since {joiningDate:dd-MM-yyyy}. Please review and conduct their appraisal.",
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
        var today = TimeHelper.NowFrom(_timeProvider).Date;
        var activeEmployees = await _unitOfWork.Employees.GetActiveEmployeesOrderedByNameAsync(hrUserId, cancellationToken);

        var upcoming = new List<AppraisalUpcomingDto>();
        foreach (var emp in activeEmployees)
        {
            var joining = emp.JoiningDate.Date;
            var daysCompleted = Math.Max(0, (today - joining).Days);
            var nextYear = (daysCompleted / AppraisalCycleDays) + 1;
            var nextMilestoneDays = AppraisalCycleDays * nextYear;
            var daysRemaining = nextMilestoneDays - daysCompleted;

            if (daysRemaining > 0 && daysRemaining <= withinDays)
            {
                upcoming.Add(new AppraisalUpcomingDto
                {
                    EmployeeId = emp.Id,
                    EmployeeName = emp.FullName,
                    EmployeeCode = emp.EmployeeCode,
                    Department = emp.Department,
                    Designation = emp.Designation,
                    JoiningDate = joining,
                    NextMilestoneDate = joining.AddDays(nextMilestoneDays),
                    DaysCompleted = daysCompleted,
                    DaysRemaining = daysRemaining,
                    UpcomingYear = nextYear
                });
            }
        }

        return upcoming.OrderBy(x => x.DaysRemaining).ThenBy(x => x.EmployeeName).ToList();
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
