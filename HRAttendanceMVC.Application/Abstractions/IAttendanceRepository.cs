using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface IAttendanceRepository : IRepository<Attendance>
{
    Task<IReadOnlyList<Attendance>> GetByDateWithEmployeeAsync(DateTime date, int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<Attendance?> GetByIdWithEmployeeAsync(int id, CancellationToken cancellationToken = default);
    Task<Attendance?> GetByEmployeeAndDateAsync(int employeeId, DateTime date, CancellationToken cancellationToken = default);
    Task<bool> ExistsForEmployeeAndDateAsync(int employeeId, DateTime date, int? excludeId = null, CancellationToken cancellationToken = default);
    Task<int> GetPresentCountByDateAsync(DateTime date, int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Attendance>> GetAllWithEmployeeAsync(int? employeeId = null, int? hrUserId = null, int count = 50, CancellationToken cancellationToken = default);
}
