using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Infrastructure.Data;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class UnitOfWork : IUnitOfWork
{
    private readonly AppDbContext _context;
    private IEmployeeRepository? _employees;
    private IAttendanceRepository? _attendances;
    private ILeaveRequestRepository? _leaveRequests;
    private ILeaveTypeRepository? _leaveTypes;
    private ILeaveBalanceRepository? _leaveBalances;
    private IPayrollRepository? _payrolls;
    private IAppraisalNotificationRepository? _appraisalNotifications;
    private IPerformanceAppraisalRepository? _performanceAppraisals;
    private bool _disposed;

    public UnitOfWork(AppDbContext context)
    {
        _context = context;
    }

    public IEmployeeRepository Employees =>
        _employees ??= new EmployeeRepository(_context);

    public IAttendanceRepository Attendances =>
        _attendances ??= new AttendanceRepository(_context);

    public ILeaveRequestRepository LeaveRequests =>
        _leaveRequests ??= new LeaveRequestRepository(_context);

    public ILeaveTypeRepository LeaveTypes =>
        _leaveTypes ??= new LeaveTypeRepository(_context);

    public ILeaveBalanceRepository LeaveBalances =>
        _leaveBalances ??= new LeaveBalanceRepository(_context);

    public IPayrollRepository Payrolls =>
        _payrolls ??= new PayrollRepository(_context);

    public IAppraisalNotificationRepository AppraisalNotifications =>
        _appraisalNotifications ??= new AppraisalNotificationRepository(_context);

    public IPerformanceAppraisalRepository PerformanceAppraisals =>
        _performanceAppraisals ??= new PerformanceAppraisalRepository(_context);

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        return await _context.SaveChangesAsync(cancellationToken);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            if (disposing)
            {
                _context.Dispose();
            }
            _disposed = true;
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }
}
