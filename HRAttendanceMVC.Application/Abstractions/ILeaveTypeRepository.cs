using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface ILeaveTypeRepository : IRepository<LeaveType>
{
    Task<IReadOnlyList<LeaveType>> GetAllOrderedByNameAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<bool> IsNameUniqueAsync(string name, int? excludeId = null, int? hrUserId = null, string? employeeCategory = null, CancellationToken cancellationToken = default);
    Task<bool> HasLeaveRequestsAsync(int leaveTypeId, CancellationToken cancellationToken = default);
    Task<int> GetCountAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<bool> ForceDeleteWithRequestsAsync(int leaveTypeId, CancellationToken cancellationToken = default);
}
