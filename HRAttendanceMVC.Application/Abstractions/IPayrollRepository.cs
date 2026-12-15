using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface IPayrollRepository : IRepository<Payroll>
{
    Task<IReadOnlyList<Payroll>> GetAllWithEmployeeAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Payroll>> GetByEmployeeIdWithEmployeeAsync(int employeeId, CancellationToken cancellationToken = default);
    Task<Payroll?> GetByIdWithEmployeeAsync(int id, CancellationToken cancellationToken = default);
    Task<bool> ExistsForEmployeeAndMonthAsync(int employeeId, int month, int year, int? excludeId = null, CancellationToken cancellationToken = default);
}
