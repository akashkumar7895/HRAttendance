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

        var employeeExists = await _unitOfWork.Employees.ExistsAsync(x => x.Id == request.EmployeeId);
        if (!employeeExists)
        {
            return ServiceResult<LeaveRequest>.Failed("Selected employee does not exist.", nameof(request.EmployeeId));
        }

        var leaveTypeExists = await _unitOfWork.LeaveTypes.ExistsAsync(x => x.Id == request.LeaveTypeId);
        if (!leaveTypeExists)
        {
            return ServiceResult<LeaveRequest>.Failed("Selected leave type does not exist.", nameof(request.LeaveTypeId));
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

        var employeeExists = await _unitOfWork.Employees.ExistsAsync(x => x.Id == request.EmployeeId);
        if (!employeeExists)
        {
            return ServiceResult<LeaveRequest>.Failed("Selected employee does not exist.", nameof(request.EmployeeId));
        }

        var leaveTypeExists = await _unitOfWork.LeaveTypes.ExistsAsync(x => x.Id == request.LeaveTypeId);
        if (!leaveTypeExists)
        {
            return ServiceResult<LeaveRequest>.Failed("Selected leave type does not exist.", nameof(request.LeaveTypeId));
        }

        existing.EmployeeId = request.EmployeeId;
        existing.LeaveTypeId = request.LeaveTypeId;
        existing.FromDate = request.FromDate;
        existing.ToDate = request.ToDate;
        existing.Reason = request.Reason?.Trim();
        if (!string.IsNullOrWhiteSpace(request.Status) && ValidStatuses.Contains(request.Status))
        {
            existing.Status = request.Status.Trim();
        }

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

        item.Status = status;
        _unitOfWork.LeaveRequests.Update(item);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult.Ok($"Leave request {status.ToLowerInvariant()}.");
    }

    public async Task<int> GetPendingLeaveCountAsync(int? hrUserId = null)
    {
        return await _unitOfWork.LeaveRequests.GetPendingCountAsync(hrUserId);
    }
}
