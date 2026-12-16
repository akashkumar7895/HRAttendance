using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Interfaces;

public sealed class AppraisalWorkflowItemDto
{
    public AppraisalNotification Notification { get; set; } = new();
    public PerformanceAppraisal? Appraisal { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string EmployeeCode { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public string Designation { get; set; } = string.Empty;
    public DateTime JoiningDate { get; set; }
    public string EffectiveStatus { get; set; } = "Pending Employee Submission";
    public bool IsSubmitted => Appraisal != null && (Appraisal.Status is "Submitted" or "Under Review" or "Completed");
    public bool IsUnderReview => Appraisal != null && Appraisal.Status == "Under Review";
    public bool IsCompleted => Appraisal?.Status == "Completed" || Notification.Status == "Completed";
}

public interface IPerformanceAppraisalService
{
    Task<IReadOnlyList<AppraisalWorkflowItemDto>> GetEmployeeWorkflowAsync(int employeeId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AppraisalWorkflowItemDto>> GetHrWorkflowAsync(int? hrUserId, string? status = null, CancellationToken cancellationToken = default);
    Task<ServiceResult<PerformanceAppraisal>> GetOrInitializeForEmployeeAsync(int notificationId, int employeeId, CancellationToken cancellationToken = default);
    Task<ServiceResult<PerformanceAppraisal>> SaveOrSubmitSelfAppraisalAsync(int notificationId, int employeeId, PerformanceAppraisal input, bool submitFinal, CancellationToken cancellationToken = default);
    Task<ServiceResult<PerformanceAppraisal>> GetByIdForEmployeeAsync(int appraisalId, int employeeId, CancellationToken cancellationToken = default);
    Task<ServiceResult<PerformanceAppraisal>> GetByIdForHrAsync(int appraisalId, int? hrUserId, CancellationToken cancellationToken = default);
    Task<ServiceResult<PerformanceAppraisal>> SaveHrReviewAsync(int appraisalId, int? hrUserId, int reviewerUserId, string reviewerName, int hrRating, string hrComments, string? outcome, decimal? incrementPercent, bool finalizeReview, CancellationToken cancellationToken = default);
}
