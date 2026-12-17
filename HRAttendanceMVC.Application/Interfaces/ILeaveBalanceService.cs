using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Interfaces;

public interface ILeaveBalanceService
{
    Task<int> EnsureMonthlyAccrualAsync(int? hrUserId = null, int? employeeId = null, CancellationToken cancellationToken = default);
    Task<EmployeeLeaveSummaryDto?> GetEmployeeLeaveSummaryAsync(int employeeId, int? year = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeLeaveSummaryDto>> GetOrganizationLeaveSummariesAsync(int? hrUserId = null, int? year = null, string? category = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LeaveBalanceTransaction>> GetTransactionsAsync(int? hrUserId = null, int? employeeId = null, int? year = null, int take = 100, CancellationToken cancellationToken = default);
    Task<ServiceResult<EmployeeLeaveBalance>> AdjustBalanceManuallyAsync(int employeeId, int leaveTypeId, decimal daysDelta, string? notes, string? actorName, int? year = null);
    Task ApplyLeaveApprovalImpactAsync(LeaveRequest request, bool isApproved, string? actorName = null, string? customNote = null);
    Task<decimal> GetAvailableBalanceAsync(int employeeId, LeaveType leaveType, int year, int? excludeRequestId = null);
}
