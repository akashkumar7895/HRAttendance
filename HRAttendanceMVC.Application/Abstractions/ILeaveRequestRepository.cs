using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface ILeaveRequestRepository : IRepository<LeaveRequest>
{
    Task<IReadOnlyList<LeaveRequest>> GetAllWithDetailsAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<LeaveRequest?> GetByIdWithDetailsAsync(int id, CancellationToken cancellationToken = default);
    Task<int> GetPendingCountAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<bool> HasRequestsForLeaveTypeAsync(int leaveTypeId, CancellationToken cancellationToken = default);
    Task<bool> HasRequestsForEmployeeAsync(int employeeId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LeaveRequest>> GetByEmployeeIdWithDetailsAsync(int employeeId, CancellationToken cancellationToken = default);
}
