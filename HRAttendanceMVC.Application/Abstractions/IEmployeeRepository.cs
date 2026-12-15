using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface IEmployeeRepository : IRepository<Employee>
{
    Task<IReadOnlyList<Employee>> GetAllOrderedByNameAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Employee>> GetActiveEmployeesOrderedByNameAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<bool> IsCodeUniqueAsync(string employeeCode, int? excludeId = null, int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<bool> IsSerialNumberUniqueAsync(string employeeSerialNumber, int? excludeId = null, int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<bool> IsPhoneUniqueAsync(string phone, int? excludeId = null, int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<bool> HasRelatedRecordsAsync(int employeeId, CancellationToken cancellationToken = default);
    Task<int> GetActiveCountAsync(int? hrUserId = null, CancellationToken cancellationToken = default);
    Task<Employee?> GetByEmailAsync(string email, CancellationToken cancellationToken = default);
    Task<Employee?> GetByBiometricIdentifierAsync(string employeeSerialOrName, int? hrUserId = null, string? employeeName = null, CancellationToken cancellationToken = default);
    Task<bool> ForceDeleteWithRelatedAsync(int employeeId, CancellationToken cancellationToken = default);
}
