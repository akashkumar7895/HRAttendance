using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class PayrollRepository : Repository<Payroll>, IPayrollRepository
{
    public PayrollRepository(AppDbContext context) : base(context)
    {
    }

    public async Task<IReadOnlyList<Payroll>> GetAllWithEmployeeAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var query = DbSet.AsNoTracking().Include(p => p.Employee).AsQueryable();

        if (hrUserId.HasValue)
            query = query.Where(p => p.HrUserId == hrUserId.Value || (p.Employee != null && p.Employee.HrUserId == hrUserId.Value));

        return await query
            .OrderByDescending(p => p.Year)
            .ThenByDescending(p => p.Month)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Payroll>> GetByEmployeeIdWithEmployeeAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .AsNoTracking()
            .Include(p => p.Employee)
            .Where(p => p.EmployeeId == employeeId)
            .OrderByDescending(p => p.Year)
            .ThenByDescending(p => p.Month)
            .ToListAsync(cancellationToken);
    }

    public async Task<Payroll?> GetByIdWithEmployeeAsync(int id, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(p => p.Employee)
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
    }

    public async Task<bool> ExistsForEmployeeAndMonthAsync(int employeeId, int month, int year, int? excludeId = null, CancellationToken cancellationToken = default)
    {
        return await DbSet.AnyAsync(p =>
            p.EmployeeId == employeeId &&
            p.Month == month &&
            p.Year == year &&
            (excludeId == null || p.Id != excludeId.Value), cancellationToken);
    }
}
