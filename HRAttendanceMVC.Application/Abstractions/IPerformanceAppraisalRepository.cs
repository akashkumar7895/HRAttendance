using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface IPerformanceAppraisalRepository : IRepository<PerformanceAppraisal>
{
    Task<PerformanceAppraisal?> GetByNotificationIdAsync(int notificationId, CancellationToken cancellationToken = default);
    Task<PerformanceAppraisal?> GetByIdWithDetailsAsync(int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PerformanceAppraisal>> GetByEmployeeIdWithDetailsAsync(int employeeId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PerformanceAppraisal>> GetByHrUserWithDetailsAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
}
