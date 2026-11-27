using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class AttendanceRepository : Repository<Attendance>, IAttendanceRepository
{
    public AttendanceRepository(AppDbContext context) : base(context) { }

    public async Task<IReadOnlyList<Attendance>> GetByDateWithEmployeeAsync(DateTime date, int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var start = date.Date;
        var end = start.AddDays(1);
        var query = DbSet
            .AsNoTracking()
            .Include(x => x.Employee)
            .Where(x => x.AttendanceDate >= start && x.AttendanceDate < end);

        if (hrUserId.HasValue)
        {
            query = query.Where(x => x.Employee != null && x.Employee.HrUserId == hrUserId.Value);
        }

        return await query
            .OrderBy(x => x.Employee != null ? x.Employee.FirstName : string.Empty)
            .ToListAsync(cancellationToken);
    }

    public async Task<Attendance?> GetByIdWithEmployeeAsync(int id, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(x => x.Employee)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<Attendance?> GetByEmployeeAndDateAsync(int employeeId, DateTime date, CancellationToken cancellationToken = default)
    {
        var start = date.Date;
        var end = start.AddDays(1);
        return await DbSet
            .Include(x => x.Employee)
            .FirstOrDefaultAsync(x => x.EmployeeId == employeeId && x.AttendanceDate >= start && x.AttendanceDate < end, cancellationToken);
    }

    public async Task<bool> ExistsForEmployeeAndDateAsync(int employeeId, DateTime date, int? excludeId = null, CancellationToken cancellationToken = default)
    {
        var start = date.Date;
        var end = start.AddDays(1);
        return await DbSet.AnyAsync(x =>
            x.EmployeeId == employeeId &&
            x.AttendanceDate >= start && x.AttendanceDate < end &&
            (!excludeId.HasValue || x.Id != excludeId.Value), cancellationToken);
    }

    public async Task<int> GetPresentCountByDateAsync(DateTime date, int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var start = date.Date;
        var end = start.AddDays(1);
        var query = DbSet
            .AsNoTracking()
            .Where(x => x.AttendanceDate >= start && x.AttendanceDate < end &&
                (x.Status == DomainStatusNames.AttendancePresent ||
                 x.Status == DomainStatusNames.AttendanceHalfDay ||
                 x.Status == DomainStatusNames.AttendanceWfh));

        if (hrUserId.HasValue)
        {
            query = query.Where(x => x.Employee != null && x.Employee.HrUserId == hrUserId.Value);
        }

        return await query.CountAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Attendance>> GetAllWithEmployeeAsync(int? employeeId = null, int? hrUserId = null, int count = 50, CancellationToken cancellationToken = default)
    {
        var query = DbSet.AsNoTracking().Include(x => x.Employee).AsQueryable();

        if (employeeId.HasValue)
        {
            query = query.Where(x => x.EmployeeId == employeeId.Value);
        }
        else if (hrUserId.HasValue)
        {
            query = query.Where(x => x.Employee != null && x.Employee.HrUserId == hrUserId.Value);
        }

        return await query
            .OrderByDescending(x => x.AttendanceDate)
            .ThenByDescending(x => x.CheckIn)
            .Take(count)
            .ToListAsync(cancellationToken);
    }
}
