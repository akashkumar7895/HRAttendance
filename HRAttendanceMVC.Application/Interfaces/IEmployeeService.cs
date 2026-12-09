using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Application.Interfaces;

public interface IEmployeeService
{
    Task<IReadOnlyList<Employee>> GetAllEmployeesAsync(int? hrUserId = null);
    Task<IReadOnlyList<Employee>> GetActiveEmployeesAsync(int? hrUserId = null);
    Task<Employee?> GetEmployeeByIdAsync(int id);
    Task<Employee?> GetEmployeeByEmailAsync(string email);
    Task<Employee?> EnsureEmployeeProfileForHrAsync(int hrAccountId, string email, string? fullName, int orgScopeId);
    Task<ServiceResult<Employee>> CreateEmployeeAsync(Employee employee);
    Task<ServiceResult<Employee>> UpdateEmployeeAsync(int id, Employee employee);
    Task<ServiceResult> SetActiveStatusAsync(int id, bool isActive);
    Task<ServiceResult> DeleteEmployeeAsync(int id);
    Task<ServiceResult> ForceDeleteEmployeeAsync(int id);
}
