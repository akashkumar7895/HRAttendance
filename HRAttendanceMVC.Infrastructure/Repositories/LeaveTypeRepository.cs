using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class LeaveTypeRepository : Repository<LeaveType>, ILeaveTypeRepository
{
    public LeaveTypeRepository(AppDbContext context) : base(context) { }

    public async Task<IReadOnlyList<LeaveType>> GetAllOrderedByNameAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var query = DbSet.AsNoTracking();
        if (hrUserId.HasValue) query = query.Where(x => x.HrUserId == hrUserId.Value);
        return await query.OrderBy(x => x.EmployeeCategory).ThenBy(x => x.Name).ToListAsync(cancellationToken);
    }

    public async Task<bool> IsNameUniqueAsync(string name, int? excludeId = null, int? hrUserId = null, string? employeeCategory = null, CancellationToken cancellationToken = default)
    {
        var normalized = name.Trim();
        var query = DbSet.AsNoTracking().Where(x => x.Name == normalized);
        if (!string.IsNullOrWhiteSpace(employeeCategory))
        {
            var normalizedCategory = employeeCategory.Trim();
            query = query.Where(x => x.EmployeeCategory == normalizedCategory);
        }
        if (excludeId.HasValue) query = query.Where(x => x.Id != excludeId.Value);
        if (hrUserId.HasValue) query = query.Where(x => x.HrUserId == hrUserId.Value);
        return !await query.AnyAsync(cancellationToken);
    }

    public async Task<bool> HasLeaveRequestsAsync(int leaveTypeId, CancellationToken cancellationToken = default)
    {
        return await Context.LeaveRequests.AnyAsync(x => x.LeaveTypeId == leaveTypeId, cancellationToken);
    }

    public async Task<int> GetCountAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var query = DbSet.AsNoTracking();
        if (hrUserId.HasValue) query = query.Where(x => x.HrUserId == hrUserId.Value);
        return await query.CountAsync(cancellationToken);
    }

    public async Task<bool> ForceDeleteWithRequestsAsync(int leaveTypeId, CancellationToken cancellationToken = default)
    {
        var leaveType = await Context.LeaveTypes.FirstOrDefaultAsync(l => l.Id == leaveTypeId, cancellationToken);
        if (leaveType == null) return false;

        var requests = await Context.LeaveRequests.Where(r => r.LeaveTypeId == leaveTypeId).ToListAsync(cancellationToken);
        if (requests.Count > 0) Context.LeaveRequests.RemoveRange(requests);

        var balanceTx = await Context.LeaveBalanceTransactions.Where(t => t.LeaveTypeId == leaveTypeId).ToListAsync(cancellationToken);
        if (balanceTx.Count > 0) Context.LeaveBalanceTransactions.RemoveRange(balanceTx);

        var balances = await Context.EmployeeLeaveBalances.Where(b => b.LeaveTypeId == leaveTypeId).ToListAsync(cancellationToken);
        if (balances.Count > 0) Context.EmployeeLeaveBalances.RemoveRange(balances);

        Context.LeaveTypes.Remove(leaveType);
        await Context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
