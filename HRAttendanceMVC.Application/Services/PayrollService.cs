using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Application.Services;

public class PayrollService : IPayrollService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public PayrollService(IUnitOfWork unitOfWork, TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<Payroll>> GetAllPayrollsAsync(int? hrUserId = null)
    {
        return await _unitOfWork.Payrolls.GetAllWithEmployeeAsync(hrUserId);
    }

    public async Task<IReadOnlyList<Payroll>> GetPayrollsByEmployeeIdAsync(int employeeId)
    {
        return await _unitOfWork.Payrolls.GetByEmployeeIdWithEmployeeAsync(employeeId);
    }

    public async Task<Payroll?> GetPayrollByIdAsync(int id)
    {
        return await _unitOfWork.Payrolls.GetByIdWithEmployeeAsync(id);
    }

    public async Task<ServiceResult<Payroll>> CreatePayrollAsync(Payroll payroll)
    {
        bool exists = await _unitOfWork.Payrolls.ExistsForEmployeeAndMonthAsync(
            payroll.EmployeeId, payroll.Month, payroll.Year);

        if (exists)
        {
            return ServiceResult<Payroll>.Failed(
                "Payroll already exists for this employee for the selected month and year.");
        }

        payroll.CreatedAt = TimeHelper.NowFrom(_timeProvider);
        payroll.Status = DomainStatusNames.PayrollPending;
        payroll.CustomFieldsJson = Payroll.NormalizeCustomFieldsJson(payroll.CustomFieldsJson);

        await _unitOfWork.Payrolls.AddAsync(payroll);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<Payroll>.Ok(payroll, "Payroll created successfully.");
    }

    public async Task<ServiceResult<Payroll>> UpdatePayrollAsync(int id, Payroll payroll)
    {
        if (id != payroll.Id)
        {
            return ServiceResult<Payroll>.Failed("Payroll ID mismatch.");
        }

        var existing = await _unitOfWork.Payrolls.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult<Payroll>.Failed("Payroll record not found.");
        }

        bool existsDuplicate = await _unitOfWork.Payrolls.ExistsForEmployeeAndMonthAsync(
            payroll.EmployeeId, payroll.Month, payroll.Year, id);

        if (existsDuplicate)
        {
            return ServiceResult<Payroll>.Failed(
                "Another payroll record already exists for this employee for the selected month and year.");
        }

        existing.EmployeeId = payroll.EmployeeId;
        existing.Month = payroll.Month;
        existing.Year = payroll.Year;
        existing.BasicSalary = payroll.BasicSalary;
        existing.HRA = payroll.HRA;
        existing.OtherAllowances = payroll.OtherAllowances;
        existing.Deductions = payroll.Deductions;
        existing.Remarks = payroll.Remarks;
        existing.CustomFieldsJson = Payroll.NormalizeCustomFieldsJson(payroll.CustomFieldsJson);

        _unitOfWork.Payrolls.Update(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<Payroll>.Ok(existing, "Payroll updated successfully.");
    }

    public async Task<ServiceResult> DeletePayrollAsync(int id)
    {
        var existing = await _unitOfWork.Payrolls.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult.Failed("Payroll record not found.");
        }

        _unitOfWork.Payrolls.Delete(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult.Ok("Payroll deleted successfully.");
    }

    public async Task<ServiceResult> MarkAsPaidAsync(int id)
    {
        var existing = await _unitOfWork.Payrolls.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult.Failed("Payroll record not found.");
        }

        existing.Status = DomainStatusNames.PayrollPaid;
        _unitOfWork.Payrolls.Update(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult.Ok("Payroll marked as Paid.");
    }
}
