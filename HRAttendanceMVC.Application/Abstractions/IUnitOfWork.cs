namespace HRAttendanceMVC.Application.Abstractions;

public interface IUnitOfWork : IDisposable
{
    IEmployeeRepository Employees { get; }
    IAttendanceRepository Attendances { get; }
    ILeaveRequestRepository LeaveRequests { get; }
    ILeaveTypeRepository LeaveTypes { get; }
    ILeaveBalanceRepository LeaveBalances { get; }
    IPayrollRepository Payrolls { get; }
    IAppraisalNotificationRepository AppraisalNotifications { get; }
    IPerformanceAppraisalRepository PerformanceAppraisals { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
