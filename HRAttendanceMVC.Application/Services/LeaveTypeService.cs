using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Enums;

namespace HRAttendanceMVC.Application.Services;

public class LeaveTypeService : ILeaveTypeService
{
    private readonly IUnitOfWork _unitOfWork;

    public LeaveTypeService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IReadOnlyList<LeaveType>> GetAllLeaveTypesAsync(int? hrUserId = null)
    {
        return await _unitOfWork.LeaveTypes.GetAllOrderedByNameAsync(hrUserId);
    }

    public async Task<LeaveType?> GetLeaveTypeByIdAsync(int id)
    {
        return await _unitOfWork.LeaveTypes.GetByIdAsync(id);
    }

    public async Task<ServiceResult<LeaveType>> CreateLeaveTypeAsync(LeaveType leaveType)
    {
        if (!DomainStatusNames.TryNormalizeEmployeeCategory(leaveType.EmployeeCategory, out var normalizedCategory))
        {
            return ServiceResult<LeaveType>.Failed("Please select a valid employee category.", nameof(leaveType.EmployeeCategory));
        }

        if (string.IsNullOrWhiteSpace(leaveType.Name))
        {
            return ServiceResult<LeaveType>.Failed("Leave policy name is required.", nameof(leaveType.Name));
        }

        if (leaveType.MonthlyAccrualDays < 0m || leaveType.MonthlyAccrualDays > 31m)
        {
            return ServiceResult<LeaveType>.Failed("Monthly accrual must be between 0 and 31 days.", nameof(leaveType.MonthlyAccrualDays));
        }

        var trimmedName = leaveType.Name.Trim();
        var isUnique = await _unitOfWork.LeaveTypes.IsNameUniqueAsync(trimmedName, null, leaveType.HrUserId, normalizedCategory);
        if (!isUnique)
        {
            return ServiceResult<LeaveType>.Failed($"Leave policy already exists for {normalizedCategory}.", nameof(leaveType.Name));
        }

        leaveType.EmployeeCategory = normalizedCategory;
        leaveType.Name = trimmedName;
        leaveType.Code = (leaveType.Code ?? string.Empty).Trim().ToUpperInvariant();
        leaveType.AccrualFrequency = NormalizeAccrualFrequency(leaveType.AccrualFrequency);
        leaveType.AccrualStart = NormalizeAccrualStart(leaveType.AccrualStart);

        await _unitOfWork.LeaveTypes.AddAsync(leaveType);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<LeaveType>.Ok(leaveType, "Leave policy created successfully.");
    }

    public async Task<ServiceResult<LeaveType>> UpdateLeaveTypeAsync(int id, LeaveType leaveType)
    {
        if (id != leaveType.Id)
        {
            return ServiceResult<LeaveType>.Failed("Leave type ID mismatch.");
        }

        if (!DomainStatusNames.TryNormalizeEmployeeCategory(leaveType.EmployeeCategory, out var normalizedCategory))
        {
            return ServiceResult<LeaveType>.Failed("Please select a valid employee category.", nameof(leaveType.EmployeeCategory));
        }

        if (string.IsNullOrWhiteSpace(leaveType.Name))
        {
            return ServiceResult<LeaveType>.Failed("Leave policy name is required.", nameof(leaveType.Name));
        }

        if (leaveType.MonthlyAccrualDays < 0m || leaveType.MonthlyAccrualDays > 31m)
        {
            return ServiceResult<LeaveType>.Failed("Monthly accrual must be between 0 and 31 days.", nameof(leaveType.MonthlyAccrualDays));
        }

        var existing = await _unitOfWork.LeaveTypes.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult<LeaveType>.Failed("Leave type not found.");
        }

        var trimmedName = leaveType.Name.Trim();
        var isUnique = await _unitOfWork.LeaveTypes.IsNameUniqueAsync(trimmedName, id, existing.HrUserId, normalizedCategory);
        if (!isUnique)
        {
            return ServiceResult<LeaveType>.Failed($"Leave policy already exists for {normalizedCategory}.", nameof(leaveType.Name));
        }

        existing.EmployeeCategory = normalizedCategory;
        existing.Name = trimmedName;
        existing.Code = (leaveType.Code ?? string.Empty).Trim().ToUpperInvariant();
        existing.TotalDays = leaveType.TotalDays;
        existing.MonthlyAccrualDays = leaveType.MonthlyAccrualDays;
        existing.AccrualFrequency = NormalizeAccrualFrequency(leaveType.AccrualFrequency);
        existing.AccrualStart = NormalizeAccrualStart(leaveType.AccrualStart);
        existing.AutoAccrual = leaveType.AutoAccrual;
        existing.AdjustOnLeaveTaken = leaveType.AdjustOnLeaveTaken;
        existing.CarryForward = leaveType.CarryForward;
        existing.IsActive = leaveType.IsActive;

        _unitOfWork.LeaveTypes.Update(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<LeaveType>.Ok(existing, "Leave policy updated successfully.");
    }

    public async Task<ServiceResult> DeleteLeaveTypeAsync(int id)
    {
        var existing = await _unitOfWork.LeaveTypes.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult.Failed("Leave type not found.");
        }

        var hasRequests = await _unitOfWork.LeaveTypes.HasLeaveRequestsAsync(id);
        if (hasRequests)
        {
            return ServiceResult.Failed("Leave type cannot be deleted because leave requests exist.");
        }

        _unitOfWork.LeaveTypes.Delete(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult.Ok("Leave type deleted successfully.");
    }

    public async Task<ServiceResult> ForceDeleteLeaveTypeAsync(int id)
    {
        var deleted = await _unitOfWork.LeaveTypes.ForceDeleteWithRequestsAsync(id);
        return deleted
            ? ServiceResult.Ok("Leave type and linked leave requests deleted successfully.")
            : ServiceResult.Failed("Leave type not found.");
    }

    public async Task<ServiceResult<LeaveType>> ToggleActiveStatusAsync(int id)
    {
        var existing = await _unitOfWork.LeaveTypes.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult<LeaveType>.Failed("Leave policy not found.");
        }

        existing.IsActive = !existing.IsActive;
        _unitOfWork.LeaveTypes.Update(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<LeaveType>.Ok(
            existing,
            $"{existing.Name} is now {(existing.IsActive ? "Active" : "Inactive")}.");
    }

    public async Task<IReadOnlyList<LeaveCategoryPolicySetting>> GetCategoryPolicySettingsAsync(int? hrUserId = null)
    {
        return await _unitOfWork.LeaveBalances.GetCategorySettingsByHrAsync(hrUserId);
    }

    public async Task<ServiceResult<LeaveCategoryPolicySetting>> SaveCategoryPolicySettingAsync(LeaveCategoryPolicySetting setting)
    {
        if (!DomainStatusNames.TryNormalizeEmployeeCategory(setting.EmployeeCategory, out var normalizedCategory))
        {
            return ServiceResult<LeaveCategoryPolicySetting>.Failed("Please select a valid employee category.");
        }

        setting.EmployeeCategory = normalizedCategory;
        setting.AccrualFrequency = NormalizeAccrualFrequency(setting.AccrualFrequency);
        setting.AccrualStart = NormalizeAccrualStart(setting.AccrualStart);
        setting.UpdatedAtUtc = DateTime.UtcNow;

        await _unitOfWork.LeaveBalances.UpsertCategorySettingAsync(setting);

        // Apply settings to policies in this category for this HR/organization
        var policies = await _unitOfWork.LeaveTypes.FindAsync(
            lt => lt.HrUserId == setting.HrUserId && lt.EmployeeCategory == normalizedCategory);

        foreach (var policyItem in policies)
        {
            var policy = await _unitOfWork.LeaveTypes.GetByIdAsync(policyItem.Id);
            if (policy == null) continue;
            policy.AccrualFrequency = setting.AccrualFrequency;
            policy.AccrualStart = setting.AccrualStart;
            policy.AutoAccrual = setting.AutoAccrual;
            policy.AdjustOnLeaveTaken = setting.AdjustOnLeaveTaken;
            policy.CarryForward = setting.CarryForward;
            if (policy.AutoAccrual && policy.MonthlyAccrualDays == 0m && policy.TotalDays > 0)
            {
                policy.MonthlyAccrualDays = Math.Round(policy.TotalDays / 12m, 2);
            }
            _unitOfWork.LeaveTypes.Update(policy);
        }

        await _unitOfWork.SaveChangesAsync();
        return ServiceResult<LeaveCategoryPolicySetting>.Ok(
            setting,
            $"Policy settings saved for {normalizedCategory}.");
    }

    private static string NormalizeAccrualFrequency(string? value)
    {
        return string.Equals(value?.Trim(), DomainStatusNames.AccrualFrequencyAnnual, StringComparison.OrdinalIgnoreCase)
            ? DomainStatusNames.AccrualFrequencyAnnual
            : DomainStatusNames.AccrualFrequencyMonthly;
    }

    private static string NormalizeAccrualStart(string? value)
    {
        return string.Equals(value?.Trim(), DomainStatusNames.AccrualStartCalendarYear, StringComparison.OrdinalIgnoreCase)
            ? DomainStatusNames.AccrualStartCalendarYear
            : DomainStatusNames.AccrualStartFromJoiningDate;
    }
}
