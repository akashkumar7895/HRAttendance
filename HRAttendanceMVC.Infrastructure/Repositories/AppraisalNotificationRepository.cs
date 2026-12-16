using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class AppraisalNotificationRepository : Repository<AppraisalNotification>, IAppraisalNotificationRepository
{
    public AppraisalNotificationRepository(AppDbContext context) : base(context) { }

    public async Task<IReadOnlyList<AppraisalNotification>> GetByHrUserAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var query = DbSet
            .Include(x => x.Employee)
            .AsQueryable();

        if (hrUserId.HasValue)
        {
            query = query.Where(x => x.HrUserId == hrUserId.Value);
        }

        return await query
            .OrderByDescending(x => x.MilestoneDate)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AppraisalNotification>> GetByEmployeeIdAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(x => x.Employee)
            .Where(x => x.EmployeeId == employeeId)
            .OrderByDescending(x => x.MilestoneDate)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<AppraisalNotification?> GetByIdWithEmployeeAsync(int id, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(x => x.Employee)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }
}
