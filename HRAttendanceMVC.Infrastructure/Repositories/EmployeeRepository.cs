using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class EmployeeRepository : Repository<Employee>, IEmployeeRepository
{
    public EmployeeRepository(AppDbContext context) : base(context) { }

    public async Task<IReadOnlyList<Employee>> GetAllOrderedByNameAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var query = DbSet.AsNoTracking();
        if (hrUserId.HasValue) query = query.Where(x => x.HrUserId == hrUserId.Value);
        return await query.OrderBy(x => x.FirstName).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Employee>> GetActiveEmployeesOrderedByNameAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var query = DbSet.AsNoTracking().Where(x => x.IsActive);
        if (hrUserId.HasValue) query = query.Where(x => x.HrUserId == hrUserId.Value);
        return await query.OrderBy(x => x.FirstName).ToListAsync(cancellationToken);
    }

    public async Task<bool> IsCodeUniqueAsync(string employeeCode, int? excludeId = null, int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var normalized = employeeCode.Trim();
        var query = DbSet.AsNoTracking().Where(x => x.EmployeeCode == normalized);
        if (excludeId.HasValue) query = query.Where(x => x.Id != excludeId.Value);
        if (hrUserId.HasValue) query = query.Where(x => x.HrUserId == hrUserId.Value);
        return !await query.AnyAsync(cancellationToken);
    }

    public async Task<bool> IsPhoneUniqueAsync(string phone, int? excludeId = null, int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var normalized = phone.Trim();
        if (string.IsNullOrEmpty(normalized)) return true;

        var query = DbSet.AsNoTracking().Where(x => x.Phone != null && x.Phone.Trim() == normalized);
        if (excludeId.HasValue) query = query.Where(x => x.Id != excludeId.Value);
        if (hrUserId.HasValue) query = query.Where(x => x.HrUserId == hrUserId.Value);
        return !await query.AnyAsync(cancellationToken);
    }

    public async Task<bool> HasRelatedRecordsAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        var hasAttendance = await Context.Attendances.AnyAsync(x => x.EmployeeId == employeeId, cancellationToken);
        if (hasAttendance) return true;

        var hasLeaves = await Context.LeaveRequests.AnyAsync(x => x.EmployeeId == employeeId, cancellationToken);
        if (hasLeaves) return true;

        return await Context.Payrolls.AnyAsync(x => x.EmployeeId == employeeId, cancellationToken);
    }

    public async Task<int> GetActiveCountAsync(int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var query = DbSet.AsNoTracking().Where(x => x.IsActive);
        if (hrUserId.HasValue) query = query.Where(x => x.HrUserId == hrUserId.Value);
        return await query.CountAsync(cancellationToken);
    }

    public async Task<Employee?> GetByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        var normalized = email.Trim().ToLowerInvariant();
        return await DbSet.AsNoTracking()
            .Where(x => x.Email.ToLower() == normalized)
            .OrderByDescending(x => x.IsActive)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Employee?> GetByBiometricIdentifierAsync(string employeeCodeOrId, int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var trimmed = employeeCodeOrId.Trim();
        var query = DbSet.AsNoTracking().Where(e => e.IsActive);
        if (hrUserId.HasValue)
        {
            query = query.Where(e => e.HrUserId == hrUserId.Value);
        }

        var normalizedLower = trimmed.ToLowerInvariant();
        var byCode = await query.FirstOrDefaultAsync(e => e.EmployeeCode.ToLower() == normalizedLower, cancellationToken);
        if (byCode != null) return byCode;

        if (int.TryParse(trimmed, out var numericId))
        {
            return await query.FirstOrDefaultAsync(e => e.Id == numericId, cancellationToken);
        }

        return null;
    }

    public async Task<bool> ForceDeleteWithRelatedAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        var employee = await Context.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, cancellationToken);
        if (employee == null) return false;

        var attendances = await Context.Attendances.Where(a => a.EmployeeId == employeeId).ToListAsync(cancellationToken);
        if (attendances.Count > 0) Context.Attendances.RemoveRange(attendances);

        var leaves = await Context.LeaveRequests.Where(l => l.EmployeeId == employeeId).ToListAsync(cancellationToken);
        if (leaves.Count > 0) Context.LeaveRequests.RemoveRange(leaves);

        var payrolls = await Context.Payrolls.Where(p => p.EmployeeId == employeeId).ToListAsync(cancellationToken);
        if (payrolls.Count > 0) Context.Payrolls.RemoveRange(payrolls);

        Context.Employees.Remove(employee);
        await Context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
