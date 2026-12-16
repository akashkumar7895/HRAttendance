using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface IAppraisalNotificationRepository : IRepository<AppraisalNotification>
{
    Task<IReadOnlyList<AppraisalNotification>> GetByHrUserAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AppraisalNotification>> GetByEmployeeIdAsync(int employeeId, CancellationToken cancellationToken = default);
    Task<AppraisalNotification?> GetByIdWithEmployeeAsync(int id, CancellationToken cancellationToken = default);
}
