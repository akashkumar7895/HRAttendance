using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Application.Services;

public class LeaveRequestService : ILeaveRequestService
{
    private static readonly HashSet<string> ValidStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        DomainStatusNames.LeavePending,
        DomainStatusNames.LeaveApproved,
        DomainStatusNames.LeaveRejected
    };

    private readonly IUnitOfWork _unitOfWork;
    private readonly ISystemSettingRepository? _settingRepository;
    private readonly TimeProvider _timeProvider;

    public LeaveRequestService(
        IUnitOfWork unitOfWork,
        ISystemSettingRepository? settingRepository = null,
        TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _settingRepository = settingRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<LeaveRequest>> GetAllLeaveRequestsAsync(int? hrUserId = null)
    {
        return await _unitOfWork.LeaveRequests.GetAllWithDetailsAsync(hrUserId);
    }

    public async Task<LeaveRequest?> GetLeaveRequestByIdAsync(int id)
    {
        return await _unitOfWork.LeaveRequests.GetByIdWithDetailsAsync(id);
    }

    public async Task<ServiceResult<LeaveRequest>> CreateLeaveRequestAsync(LeaveRequest request)
    {
        if (request.ToDate < request.FromDate)
        {
            return ServiceResult<LeaveRequest>.Failed(
                "To Date must be greater than or equal to From Date.",
                nameof(request.ToDate));
        }

        if (_settingRepository != null)
        {
            var settings = await _settingRepository.GetOrCreateAsync();
            if (settings.MaxLeaveDaysPerRequest > 0 && request.TotalDays > settings.MaxLeaveDaysPerRequest)
            {
                return ServiceResult<LeaveRequest>.Failed(
                    $"Leave duration cannot exceed {settings.MaxLeaveDaysPerRequest} days per request.",
                    nameof(request.ToDate));
            }
        }

        var employee = await _unitOfWork.Employees.GetByIdAsync(request.EmployeeId);
        if (employee == null)
        {
            return ServiceResult<LeaveRequest>.Failed("Selected employee does not exist.", nameof(request.EmployeeId));
        }

        var leaveType = await _unitOfWork.LeaveTypes.GetByIdAsync(request.LeaveTypeId);
        if (leaveType == null)
        {
            return ServiceResult<LeaveRequest>.Failed("Selected leave type does not exist.", nameof(request.LeaveTypeId));
        }

        if (!string.Equals(employee.EmployeeCategory, leaveType.EmployeeCategory, StringComparison.OrdinalIgnoreCase))
        {
            return ServiceResult<LeaveRequest>.Failed(
                $"Selected leave policy '{leaveType.Name}' is for {leaveType.EmployeeCategory}, but {employee.FullName} belongs to {employee.EmployeeCategory}.",
                nameof(request.LeaveTypeId));
        }

        var balanceCheck = await ValidateAvailableBalanceAsync(request.EmployeeId, leaveType, request.TotalDays);
        if (!balanceCheck.Success)
        {
            return ServiceResult<LeaveRequest>.Failed(balanceCheck.Message ?? "Insufficient leave balance.", nameof(request.LeaveTypeId));
        }

        // Prevent status overposting from browser requests
        request.Status = DomainStatusNames.LeavePending;
        request.CreatedAt = TimeHelper.NowFrom(_timeProvider);

        await _unitOfWork.LeaveRequests.AddAsync(request);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<LeaveRequest>.Ok(request, "Leave request created successfully.");
    }

    public async Task<ServiceResult<LeaveRequest>> UpdateLeaveRequestAsync(int id, LeaveRequest request)
    {
        if (id != request.Id)
        {
            return ServiceResult<LeaveRequest>.Failed("Leave request ID mismatch.");
        }

        if (request.ToDate < request.FromDate)
        {
            return ServiceResult<LeaveRequest>.Failed(
                "To Date must be greater than or equal to From Date.",
                nameof(request.ToDate));
        }

        if (_settingRepository != null)
        {
            var settings = await _settingRepository.GetOrCreateAsync();
            if (settings.MaxLeaveDaysPerRequest > 0 && request.TotalDays > settings.MaxLeaveDaysPerRequest)
            {
                return ServiceResult<LeaveRequest>.Failed(
                    $"Leave duration cannot exceed {settings.MaxLeaveDaysPerRequest} days per request.",
                    nameof(request.ToDate));
            }
        }

        var existing = await _unitOfWork.LeaveRequests.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult<LeaveRequest>.Failed("Leave request not found.");
        }

        var employee = await _unitOfWork.Employees.GetByIdAsync(request.EmployeeId);
        if (employee == null)
        {
            return ServiceResult<LeaveRequest>.Failed("Selected employee does not exist.", nameof(request.EmployeeId));
        }

        var leaveType = await _unitOfWork.LeaveTypes.GetByIdAsync(request.LeaveTypeId);
        if (leaveType == null)
        {
            return ServiceResult<LeaveRequest>.Failed("Selected leave type does not exist.", nameof(request.LeaveTypeId));
        }

        if (!string.Equals(employee.EmployeeCategory, leaveType.EmployeeCategory, StringComparison.OrdinalIgnoreCase))
        {
            return ServiceResult<LeaveRequest>.Failed(
                $"Selected leave policy '{leaveType.Name}' is for {leaveType.EmployeeCategory}, but {employee.FullName} belongs to {employee.EmployeeCategory}.",
                nameof(request.LeaveTypeId));
        }

        var effectiveStatus = !string.IsNullOrWhiteSpace(request.Status) && ValidStatuses.Contains(request.Status)
            ? request.Status.Trim()
            : existing.Status;

        if (string.Equals(effectiveStatus, DomainStatusNames.LeaveApproved, StringComparison.OrdinalIgnoreCase))
        {
            var balanceCheck = await ValidateAvailableBalanceAsync(request.EmployeeId, leaveType, request.TotalDays, id);
            if (!balanceCheck.Success)
            {
                return ServiceResult<LeaveRequest>.Failed(balanceCheck.Message ?? "Insufficient leave balance.", nameof(request.LeaveTypeId));
            }
        }

        existing.EmployeeId = request.EmployeeId;
        existing.LeaveTypeId = request.LeaveTypeId;
        existing.FromDate = request.FromDate;
        existing.ToDate = request.ToDate;
        existing.Reason = request.Reason?.Trim();
        existing.Status = effectiveStatus;

        _unitOfWork.LeaveRequests.Update(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<LeaveRequest>.Ok(existing, "Leave request updated successfully.");
    }

    public async Task<ServiceResult> DeleteLeaveRequestAsync(int id)
    {
        var existing = await _unitOfWork.LeaveRequests.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult.Failed("Leave request not found.");
        }

        _unitOfWork.LeaveRequests.Delete(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult.Ok("Leave request deleted successfully.");
    }

    public async Task<ServiceResult> UpdateStatusAsync(int id, string status)
    {
        if (string.IsNullOrWhiteSpace(status) || !ValidStatuses.Contains(status))
        {
            return ServiceResult.Failed("Invalid leave status.");
        }

        var item = await _unitOfWork.LeaveRequests.GetByIdAsync(id);
        if (item == null)
        {
            return ServiceResult.Failed("Leave request not found.");
        }

        if (string.Equals(status, DomainStatusNames.LeaveApproved, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(item.Status, DomainStatusNames.LeaveApproved, StringComparison.OrdinalIgnoreCase))
        {
            var leaveType = await _unitOfWork.LeaveTypes.GetByIdAsync(item.LeaveTypeId);
            if (leaveType != null)
            {
                var balanceCheck = await ValidateAvailableBalanceAsync(item.EmployeeId, leaveType, item.TotalDays, item.Id);
                if (!balanceCheck.Success)
                {
                    return balanceCheck;
                }
            }
        }

        item.Status = status;
        _unitOfWork.LeaveRequests.Update(item);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult.Ok($"Leave request {status.ToLowerInvariant()}.");
    }

    private async Task<ServiceResult> ValidateAvailableBalanceAsync(
        int employeeId,
        LeaveType leaveType,
        int requestedDays,
        int? excludeRequestId = null)
    {
        // Leave types with TotalDays == 0 have no configured cap (preserve existing behavior)
        if (leaveType.TotalDays <= 0)
        {
            return ServiceResult.Ok();
        }

        var approvedRequests = await _unitOfWork.LeaveRequests.FindAsync(x =>
            x.EmployeeId == employeeId
            && x.LeaveTypeId == leaveType.Id
            && x.Status == DomainStatusNames.LeaveApproved
            && (!excludeRequestId.HasValue || x.Id != excludeRequestId.Value));

        var usedDays = approvedRequests.Sum(x => x.TotalDays);
        var remainingDays = Math.Max(0, leaveType.TotalDays - usedDays);

        if (requestedDays > remainingDays)
        {
            return ServiceResult.Failed(
                $"Insufficient {leaveType.Name} balance. Remaining: {remainingDays} day(s), Requested: {requestedDays} day(s).");
        }

        return ServiceResult.Ok();
    }
}
