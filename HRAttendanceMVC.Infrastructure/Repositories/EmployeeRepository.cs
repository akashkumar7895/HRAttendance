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

    public async Task<bool> IsSerialNumberUniqueAsync(string employeeSerialNumber, int? excludeId = null, int? hrUserId = null, CancellationToken cancellationToken = default)
    {
        var normalized = employeeSerialNumber.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized)) return true;

        var query = DbSet.AsNoTracking().Where(x => x.EmployeeSerialNumber != null && x.EmployeeSerialNumber.Trim().ToLower() == normalized);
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

    public async Task<Employee?> GetByBiometricIdentifierAsync(string employeeSerialOrName, int? hrUserId = null, string? employeeName = null, CancellationToken cancellationToken = default)
    {
        var trimmed = employeeSerialOrName?.Trim() ?? string.Empty;
        var trimmedName = NormalizeName(employeeName);
        if (IsPlaceholderName(trimmedName)) trimmedName = string.Empty;

        if (string.IsNullOrEmpty(trimmed) && string.IsNullOrEmpty(trimmedName))
        {
            return null;
        }

        var query = DbSet.AsNoTracking().Where(e => e.IsActive);
        if (hrUserId.HasValue)
        {
            query = query.Where(e => e.HrUserId == hrUserId.Value);
        }

        var activeEmployees = await query.ToListAsync(cancellationToken);

        // 1. Collect all active employees matching EmployeeSerialNumber (exact or leading-zero-stripped)
        var serialMatches = new List<Employee>();
        if (!string.IsNullOrEmpty(trimmed))
        {
            serialMatches = activeEmployees
                .Where(e => !string.IsNullOrWhiteSpace(e.EmployeeSerialNumber) &&
                    string.Equals(e.EmployeeSerialNumber.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (serialMatches.Count == 0)
            {
                var strippedSerial = trimmed.TrimStart('0');
                if (!string.IsNullOrEmpty(strippedSerial))
                {
                    serialMatches = activeEmployees
                        .Where(e => !string.IsNullOrWhiteSpace(e.EmployeeSerialNumber) &&
                            string.Equals(e.EmployeeSerialNumber.Trim().TrimStart('0'), strippedSerial, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }
            }
        }

        // 2. When a real employee name is supplied alongside serial/ID, BOTH serial and name must match
        if (!string.IsNullOrEmpty(trimmedName))
        {
            if (serialMatches.Count > 0)
            {
                var exactSerialAndName = serialMatches
                    .Where(e => string.Equals(NormalizeName(e.FullName), trimmedName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (exactSerialAndName.Count == 1) return exactSerialAndName[0];

                if (!trimmedName.Contains(' '))
                {
                    var firstSerialAndName = serialMatches
                        .Where(e => string.Equals(NormalizeName(e.FirstName), trimmedName, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (firstSerialAndName.Count == 1) return firstSerialAndName[0];
                }

                // Serial belongs to a differently-named employee -> reject cross-attribution
                return null;
            }

            // No SQL employee holds that serial -> match only employees with unassigned serial number
            var unassignedPool = activeEmployees.Where(e => string.IsNullOrWhiteSpace(e.EmployeeSerialNumber)).ToList();
            if (string.IsNullOrEmpty(trimmed))
            {
                // Pure name lookup (no serial passed) can check all active employees if unambiguous
                unassignedPool = activeEmployees;
            }

            var nameMatches = unassignedPool
                .Where(e => string.Equals(NormalizeName(e.FullName), trimmedName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (nameMatches.Count == 1) return nameMatches[0];

            if (!trimmedName.Contains(' '))
            {
                var firstMatches = unassignedPool
                    .Where(e => string.Equals(NormalizeName(e.FirstName), trimmedName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (firstMatches.Count == 1) return firstMatches[0];
            }

            return null;
        }

        // 3. No name supplied: allow unambiguous serial match only, or name lookup if trimmed is non-numeric
        if (serialMatches.Count == 1)
        {
            return serialMatches[0];
        }
        if (serialMatches.Count > 1)
        {
            return null;
        }

        var fallbackName = NormalizeName(trimmed);
        if (!string.IsNullOrEmpty(fallbackName) && !fallbackName.All(char.IsDigit))
        {
            var fullNameMatches = activeEmployees
                .Where(e => string.Equals(NormalizeName(e.FullName), fallbackName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (fullNameMatches.Count == 1) return fullNameMatches[0];

            if (!fallbackName.Contains(' '))
            {
                var firstNameMatches = activeEmployees
                    .Where(e => string.Equals(NormalizeName(e.FirstName), fallbackName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (firstNameMatches.Count == 1) return firstNameMatches[0];
            }
        }

        return null;
    }

    private static bool IsPlaceholderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (string.Equals(name, "Demo", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.All(char.IsDigit)) return true;
        return name.StartsWith("User ", StringComparison.OrdinalIgnoreCase) && name.Length > 5 && name.Substring(5).Trim().All(char.IsDigit);
    }

    private static string NormalizeName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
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

        var performanceAppraisals = await Context.PerformanceAppraisals.Where(a => a.EmployeeId == employeeId).ToListAsync(cancellationToken);
        if (performanceAppraisals.Count > 0) Context.PerformanceAppraisals.RemoveRange(performanceAppraisals);

        var appraisals = await Context.AppraisalNotifications.Where(a => a.EmployeeId == employeeId).ToListAsync(cancellationToken);
        if (appraisals.Count > 0) Context.AppraisalNotifications.RemoveRange(appraisals);

        var balanceTx = await Context.LeaveBalanceTransactions.Where(t => t.EmployeeId == employeeId).ToListAsync(cancellationToken);
        if (balanceTx.Count > 0) Context.LeaveBalanceTransactions.RemoveRange(balanceTx);

        var balances = await Context.EmployeeLeaveBalances.Where(b => b.EmployeeId == employeeId).ToListAsync(cancellationToken);
        if (balances.Count > 0) Context.EmployeeLeaveBalances.RemoveRange(balances);

        Context.Employees.Remove(employee);
        await Context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
