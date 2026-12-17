using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Interfaces;

public interface ILeaveTypeService
{
    Task<IReadOnlyList<LeaveType>> GetAllLeaveTypesAsync(int? hrUserId = null);
    Task<LeaveType?> GetLeaveTypeByIdAsync(int id);
    Task<ServiceResult<LeaveType>> CreateLeaveTypeAsync(LeaveType leaveType);
    Task<ServiceResult<LeaveType>> UpdateLeaveTypeAsync(int id, LeaveType leaveType);
    Task<ServiceResult> DeleteLeaveTypeAsync(int id);
    Task<ServiceResult> ForceDeleteLeaveTypeAsync(int id);
    Task<ServiceResult<LeaveType>> ToggleActiveStatusAsync(int id);
    Task<IReadOnlyList<LeaveCategoryPolicySetting>> GetCategoryPolicySettingsAsync(int? hrUserId = null);
    Task<ServiceResult<LeaveCategoryPolicySetting>> SaveCategoryPolicySettingAsync(LeaveCategoryPolicySetting setting);
}
