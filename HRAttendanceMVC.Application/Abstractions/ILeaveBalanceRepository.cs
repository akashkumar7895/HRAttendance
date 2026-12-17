using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface ILeaveBalanceRepository
{
    Task<EmployeeLeaveBalance?> GetBalanceAsync(int employeeId, int leaveTypeId, int year, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeLeaveBalance>> GetBalancesByEmployeeAsync(int employeeId, int year, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeLeaveBalance>> GetBalancesByScopeAsync(int? hrUserId, int year, CancellationToken cancellationToken = default);
    Task AddBalanceAsync(EmployeeLeaveBalance balance, CancellationToken cancellationToken = default);
    void UpdateBalance(EmployeeLeaveBalance balance);

    Task<bool> HasTransactionAsync(int employeeId, int leaveTypeId, int year, int? month, string transactionType, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LeaveBalanceTransaction>> GetTransactionsByEmployeeAsync(int employeeId, int? year = null, int take = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LeaveBalanceTransaction>> GetTransactionsByScopeAsync(int? hrUserId, int? year = null, int take = 100, CancellationToken cancellationToken = default);
    Task AddTransactionAsync(LeaveBalanceTransaction transaction, CancellationToken cancellationToken = default);

    Task<LeaveCategoryPolicySetting?> GetCategorySettingAsync(int hrUserId, string employeeCategory, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LeaveCategoryPolicySetting>> GetCategorySettingsByHrAsync(int? hrUserId, CancellationToken cancellationToken = default);
    Task UpsertCategorySettingAsync(LeaveCategoryPolicySetting setting, CancellationToken cancellationToken = default);
}
