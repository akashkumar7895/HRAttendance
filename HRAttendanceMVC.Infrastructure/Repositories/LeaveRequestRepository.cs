using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class LeaveRequestRepository : Repository<LeaveRequest>, ILeaveRequestRepository
{
    public LeaveRequestRepository(AppDbContext context) : base(context) { }

    public async Task<IReadOnlyList<LeaveRequest>> GetAllWithDetailsAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var query = DbSet
            .AsNoTracking()
            .Include(x => x.Employee)
            .Include(x => x.LeaveType)
            .AsQueryable();

        if (hrUserId.HasValue)
        {
            query = query.Where(x => x.Employee != null && x.Employee.HrUserId == hrUserId.Value);
        }

        return await query
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<LeaveRequest?> GetByIdWithDetailsAsync(int id, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(x => x.Employee)
            .Include(x => x.LeaveType)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<int> GetPendingCountAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var query = DbSet.AsNoTracking().Where(x => x.Status == DomainStatusNames.LeavePending);

        if (hrUserId.HasValue)
        {
            query = query.Where(x => x.Employee != null && x.Employee.HrUserId == hrUserId.Value);
        }

        return await query.CountAsync(cancellationToken);
    }

    public async Task<bool> HasRequestsForLeaveTypeAsync(int leaveTypeId, CancellationToken cancellationToken = default)
    {
        return await DbSet.AnyAsync(x => x.LeaveTypeId == leaveTypeId, cancellationToken);
    }

    public async Task<bool> HasRequestsForEmployeeAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        return await DbSet.AnyAsync(x => x.EmployeeId == employeeId, cancellationToken);
    }

    public async Task<IReadOnlyList<LeaveRequest>> GetByEmployeeIdWithDetailsAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .AsNoTracking()
            .Include(x => x.LeaveType)
            .Where(x => x.EmployeeId == employeeId)
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
    }
}
