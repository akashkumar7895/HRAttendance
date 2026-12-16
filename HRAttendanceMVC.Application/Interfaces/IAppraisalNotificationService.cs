using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Interfaces;

public sealed class AppraisalUpcomingDto
{
    public int EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string EmployeeCode { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public string Designation { get; set; } = string.Empty;
    public DateTime JoiningDate { get; set; }
    public DateTime? LastAppraisalDate { get; set; }
    public DateTime? NextAppraisalDateOverride { get; set; }
    public DateTime NextMilestoneDate { get; set; }
    public int DaysCompleted { get; set; }
    public int DaysRemaining { get; set; }
    public int UpcomingYear { get; set; }
    public bool IsDueNow { get; set; }
}

public interface IAppraisalNotificationService
{
    Task<int> EnsureDueAppraisalNotificationsAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AppraisalNotification>> GetNotificationsForHrAsync(int? hrUserId, bool unreadOnly = false, string? status = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AppraisalNotification>> GetNotificationsForEmployeeAsync(int employeeId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AppraisalUpcomingDto>> GetUpcomingMilestonesForHrAsync(int? hrUserId, int withinDays = 30, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AppraisalUpcomingDto>> GetEmployeeAppraisalScheduleForHrAsync(int? hrUserId, CancellationToken cancellationToken = default);
    Task<int> GetUnreadCountForHrAsync(int? hrUserId, CancellationToken cancellationToken = default);
    Task<int> GetUnreadCountForEmployeeAsync(int employeeId, CancellationToken cancellationToken = default);
    Task<ServiceResult> MarkAsReadByHrAsync(int notificationId, int? hrUserId, CancellationToken cancellationToken = default);
    Task<ServiceResult> MarkAllAsReadByHrAsync(int? hrUserId, CancellationToken cancellationToken = default);
    Task<ServiceResult> MarkAsReadByEmployeeAsync(int notificationId, int employeeId, CancellationToken cancellationToken = default);
    Task<ServiceResult> MarkAllAsReadByEmployeeAsync(int employeeId, CancellationToken cancellationToken = default);
    Task<ServiceResult> MarkAppraisalCompletedAsync(int notificationId, int? hrUserId, CancellationToken cancellationToken = default);
}
