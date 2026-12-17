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
    private readonly ILeaveBalanceService _leaveBalanceService;

    public LeaveRequestService(
        IUnitOfWork unitOfWork,
        ISystemSettingRepository? settingRepository = null,
        TimeProvider? timeProvider = null,
        ILeaveBalanceService? leaveBalanceService = null)
    {
        _unitOfWork = unitOfWork;
        _settingRepository = settingRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _leaveBalanceService = leaveBalanceService ?? new LeaveBalanceService(unitOfWork, _timeProvider);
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

        if (!leaveType.IsActive)
        {
            return ServiceResult<LeaveRequest>.Failed(
                $"Leave policy '{leaveType.Name}' is currently inactive.",
                nameof(request.LeaveTypeId));
        }

        if (!string.Equals(employee.EmployeeCategory, leaveType.EmployeeCategory, StringComparison.OrdinalIgnoreCase))
        {
            return ServiceResult<LeaveRequest>.Failed(
                $"Selected leave policy '{leaveType.Name}' is for {leaveType.EmployeeCategory}, but {employee.FullName} belongs to {employee.EmployeeCategory}.",
                nameof(request.LeaveTypeId));
        }

        var balanceCheck = await ValidateAvailableBalanceAsync(request.EmployeeId, leaveType, request.TotalDays, request.FromDate.Year);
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

        bool wasApproved = string.Equals(existing.Status, DomainStatusNames.LeaveApproved, StringComparison.OrdinalIgnoreCase);
        bool isNowApproved = string.Equals(effectiveStatus, DomainStatusNames.LeaveApproved, StringComparison.OrdinalIgnoreCase);

        if (isNowApproved)
        {
            var balanceCheck = await ValidateAvailableBalanceAsync(request.EmployeeId, leaveType, request.TotalDays, request.FromDate.Year, id);
            if (!balanceCheck.Success)
            {
                return ServiceResult<LeaveRequest>.Failed(balanceCheck.Message ?? "Insufficient leave balance.", nameof(request.LeaveTypeId));
            }
        }

        int oldEmployeeId = existing.EmployeeId;
        int oldLeaveTypeId = existing.LeaveTypeId;
        DateTime oldFromDate = existing.FromDate;
        DateTime oldToDate = existing.ToDate;
        int oldTotalDays = existing.TotalDays;

        existing.EmployeeId = request.EmployeeId;
        existing.LeaveTypeId = request.LeaveTypeId;
        existing.FromDate = request.FromDate;
        existing.ToDate = request.ToDate;
        existing.Reason = request.Reason?.Trim();
        existing.Status = effectiveStatus;

        _unitOfWork.LeaveRequests.Update(existing);

        bool impactChanged = wasApproved != isNowApproved
            || oldEmployeeId != existing.EmployeeId
            || oldLeaveTypeId != existing.LeaveTypeId
            || oldFromDate.Year != existing.FromDate.Year
            || oldTotalDays != existing.TotalDays;

        if (impactChanged)
        {
            if (wasApproved)
            {
                await _leaveBalanceService.ApplyLeaveApprovalImpactAsync(
                    new LeaveRequest
                    {
                        Id = existing.Id,
                        EmployeeId = oldEmployeeId,
                        LeaveTypeId = oldLeaveTypeId,
                        FromDate = oldFromDate,
                        ToDate = oldToDate
                    },
                    isApproved: false,
                    customNote: $"Leave request #{existing.Id} updated ({effectiveStatus})");
            }

            if (isNowApproved)
            {
                await _leaveBalanceService.ApplyLeaveApprovalImpactAsync(existing, isApproved: true);
            }
        }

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

        if (string.Equals(existing.Status, DomainStatusNames.LeaveApproved, StringComparison.OrdinalIgnoreCase))
        {
            await _leaveBalanceService.ApplyLeaveApprovalImpactAsync(
                existing,
                isApproved: false,
                customNote: $"Approved leave #{existing.Id} deleted ({existing.FromDate:dd MMM} - {existing.ToDate:dd MMM yyyy})");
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

        bool wasApproved = string.Equals(item.Status, DomainStatusNames.LeaveApproved, StringComparison.OrdinalIgnoreCase);
        bool isNowApproved = string.Equals(status, DomainStatusNames.LeaveApproved, StringComparison.OrdinalIgnoreCase);

        if (!wasApproved && isNowApproved)
        {
            var leaveType = await _unitOfWork.LeaveTypes.GetByIdAsync(item.LeaveTypeId);
            if (leaveType != null)
            {
                var balanceCheck = await ValidateAvailableBalanceAsync(item.EmployeeId, leaveType, item.TotalDays, item.FromDate.Year, item.Id);
                if (!balanceCheck.Success)
                {
                    return balanceCheck;
                }
            }
        }

        item.Status = status;
        _unitOfWork.LeaveRequests.Update(item);

        if (!wasApproved && isNowApproved)
        {
            await _leaveBalanceService.ApplyLeaveApprovalImpactAsync(item, isApproved: true);
        }
        else if (wasApproved && !isNowApproved)
        {
            await _leaveBalanceService.ApplyLeaveApprovalImpactAsync(
                item,
                isApproved: false,
                customNote: $"Leave #{item.Id} status changed to {status}");
        }

        await _unitOfWork.SaveChangesAsync();

        return ServiceResult.Ok($"Leave request {status.ToLowerInvariant()}.");
    }

    private async Task<ServiceResult> ValidateAvailableBalanceAsync(
        int employeeId,
        LeaveType leaveType,
        int requestedDays,
        int year,
        int? excludeRequestId = null)
    {
        bool usesMonthlyAccrual = leaveType.AutoAccrual && leaveType.MonthlyAccrualDays > 0m;
        if (!usesMonthlyAccrual && leaveType.TotalDays <= 0)
        {
            return ServiceResult.Ok();
        }

        var remainingDays = await _leaveBalanceService.GetAvailableBalanceAsync(employeeId, leaveType, year, excludeRequestId);

        if (requestedDays > remainingDays)
        {
            var remainingText = remainingDays % 1m == 0m
                ? ((int)remainingDays).ToString()
                : remainingDays.ToString("0.##");

            return ServiceResult.Failed(
                $"Insufficient {leaveType.Name} balance. Remaining: {remainingText} day(s), Requested: {requestedDays} day(s).");
        }

        return ServiceResult.Ok();
    }
}
