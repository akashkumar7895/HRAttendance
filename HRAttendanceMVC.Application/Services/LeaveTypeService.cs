using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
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

        var trimmedName = leaveType.Name.Trim();
        var isUnique = await _unitOfWork.LeaveTypes.IsNameUniqueAsync(trimmedName, null, leaveType.HrUserId, normalizedCategory);
        if (!isUnique)
        {
            return ServiceResult<LeaveType>.Failed($"Leave policy already exists for {normalizedCategory}.", nameof(leaveType.Name));
        }

        leaveType.EmployeeCategory = normalizedCategory;
        leaveType.Name = trimmedName;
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
        existing.TotalDays = leaveType.TotalDays;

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
}
