using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Application.Interfaces;

public interface IPayrollService
{
    Task<IReadOnlyList<Payroll>> GetAllPayrollsAsync(int? hrUserId = null);
    Task<IReadOnlyList<Payroll>> GetPayrollsByEmployeeIdAsync(int employeeId);
    Task<Payroll?> GetPayrollByIdAsync(int id);
    Task<ServiceResult<Payroll>> CreatePayrollAsync(Payroll payroll);
    Task<ServiceResult<Payroll>> UpdatePayrollAsync(int id, Payroll payroll);
    Task<ServiceResult> DeletePayrollAsync(int id);
    Task<ServiceResult> MarkAsPaidAsync(int id);
}
