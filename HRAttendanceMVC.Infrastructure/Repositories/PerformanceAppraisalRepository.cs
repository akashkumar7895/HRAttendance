using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class PerformanceAppraisalRepository : Repository<PerformanceAppraisal>, IPerformanceAppraisalRepository
{
    public PerformanceAppraisalRepository(AppDbContext context) : base(context) { }

    public async Task<PerformanceAppraisal?> GetByNotificationIdAsync(int notificationId, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(x => x.Employee)
            .Include(x => x.AppraisalNotification)
            .FirstOrDefaultAsync(x => x.AppraisalNotificationId == notificationId, cancellationToken);
    }

    public async Task<PerformanceAppraisal?> GetByIdWithDetailsAsync(int id, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(x => x.Employee)
            .Include(x => x.AppraisalNotification)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<IReadOnlyList<PerformanceAppraisal>> GetByEmployeeIdWithDetailsAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(x => x.Employee)
            .Include(x => x.AppraisalNotification)
            .Where(x => x.EmployeeId == employeeId)
            .OrderByDescending(x => x.AppraisalYear)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PerformanceAppraisal>> GetByHrUserWithDetailsAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var query = DbSet
            .Include(x => x.Employee)
            .Include(x => x.AppraisalNotification)
            .AsQueryable();

        if (hrUserId.HasValue)
        {
            query = query.Where(x => x.HrUserId == hrUserId.Value);
        }

        return await query
            .OrderByDescending(x => x.UpdatedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);
    }
}
