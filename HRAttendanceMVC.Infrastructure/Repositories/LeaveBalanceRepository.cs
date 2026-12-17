using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class LeaveBalanceRepository : ILeaveBalanceRepository
{
    private readonly AppDbContext _context;

    public LeaveBalanceRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<EmployeeLeaveBalance?> GetBalanceAsync(int employeeId, int leaveTypeId, int year, CancellationToken cancellationToken = default)
    {
        return await _context.EmployeeLeaveBalances
            .Include(b => b.LeaveType)
            .Include(b => b.Employee)
            .FirstOrDefaultAsync(b => b.EmployeeId == employeeId && b.LeaveTypeId == leaveTypeId && b.Year == year, cancellationToken);
    }

    public async Task<IReadOnlyList<EmployeeLeaveBalance>> GetBalancesByEmployeeAsync(int employeeId, int year, CancellationToken cancellationToken = default)
    {
        return await _context.EmployeeLeaveBalances
            .AsNoTracking()
            .Include(b => b.LeaveType)
            .Include(b => b.Employee)
            .Where(b => b.EmployeeId == employeeId && b.Year == year)
            .OrderBy(b => b.LeaveType != null ? b.LeaveType.Name : "")
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<EmployeeLeaveBalance>> GetBalancesByScopeAsync(int? hrUserId, int year, CancellationToken cancellationToken = default)
    {
        var query = _context.EmployeeLeaveBalances
            .AsNoTracking()
            .Include(b => b.Employee)
            .Include(b => b.LeaveType)
            .Where(b => b.Year == year);

        if (hrUserId.HasValue)
        {
            query = query.Where(b => b.Employee != null && b.Employee.HrUserId == hrUserId.Value);
        }

        return await query
            .OrderBy(b => b.Employee != null ? b.Employee.FirstName : "")
            .ThenBy(b => b.LeaveType != null ? b.LeaveType.Name : "")
            .ToListAsync(cancellationToken);
    }

    public async Task AddBalanceAsync(EmployeeLeaveBalance balance, CancellationToken cancellationToken = default)
    {
        await _context.EmployeeLeaveBalances.AddAsync(balance, cancellationToken);
    }

    public void UpdateBalance(EmployeeLeaveBalance balance)
    {
        var entry = _context.Entry(balance);
        if (entry.State == EntityState.Added)
        {
            return;
        }
        if (entry.State == EntityState.Detached)
        {
            _context.EmployeeLeaveBalances.Update(balance);
        }
    }

    public async Task<bool> HasTransactionAsync(int employeeId, int leaveTypeId, int year, int? month, string transactionType, CancellationToken cancellationToken = default)
    {
        return await _context.LeaveBalanceTransactions
            .AsNoTracking()
            .AnyAsync(t =>
                t.EmployeeId == employeeId
                && t.LeaveTypeId == leaveTypeId
                && t.Year == year
                && t.Month == month
                && t.TransactionType == transactionType,
                cancellationToken);
    }

    public async Task<IReadOnlyList<LeaveBalanceTransaction>> GetTransactionsByEmployeeAsync(int employeeId, int? year = null, int take = 50, CancellationToken cancellationToken = default)
    {
        var query = _context.LeaveBalanceTransactions
            .AsNoTracking()
            .Include(t => t.LeaveType)
            .Include(t => t.Employee)
            .Where(t => t.EmployeeId == employeeId);

        if (year.HasValue)
        {
            query = query.Where(t => t.Year == year.Value);
        }

        return await query
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<LeaveBalanceTransaction>> GetTransactionsByScopeAsync(int? hrUserId, int? year = null, int take = 100, CancellationToken cancellationToken = default)
    {
        var query = _context.LeaveBalanceTransactions
            .AsNoTracking()
            .Include(t => t.Employee)
            .Include(t => t.LeaveType)
            .AsQueryable();

        if (hrUserId.HasValue)
        {
            query = query.Where(t => t.Employee != null && t.Employee.HrUserId == hrUserId.Value);
        }

        if (year.HasValue)
        {
            query = query.Where(t => t.Year == year.Value);
        }

        return await query
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task AddTransactionAsync(LeaveBalanceTransaction transaction, CancellationToken cancellationToken = default)
    {
        await _context.LeaveBalanceTransactions.AddAsync(transaction, cancellationToken);
    }

    public async Task<LeaveCategoryPolicySetting?> GetCategorySettingAsync(int hrUserId, string employeeCategory, CancellationToken cancellationToken = default)
    {
        return await _context.LeaveCategoryPolicySettings
            .FirstOrDefaultAsync(s => s.HrUserId == hrUserId && s.EmployeeCategory == employeeCategory, cancellationToken);
    }

    public async Task<IReadOnlyList<LeaveCategoryPolicySetting>> GetCategorySettingsByHrAsync(int? hrUserId, CancellationToken cancellationToken = default)
    {
        var query = _context.LeaveCategoryPolicySettings.AsNoTracking();
        if (hrUserId.HasValue)
        {
            query = query.Where(s => s.HrUserId == hrUserId.Value);
        }
        return await query.ToListAsync(cancellationToken);
    }

    public async Task UpsertCategorySettingAsync(LeaveCategoryPolicySetting setting, CancellationToken cancellationToken = default)
    {
        var existing = await _context.LeaveCategoryPolicySettings
            .FirstOrDefaultAsync(s => s.HrUserId == setting.HrUserId && s.EmployeeCategory == setting.EmployeeCategory, cancellationToken);

        if (existing == null)
        {
            await _context.LeaveCategoryPolicySettings.AddAsync(setting, cancellationToken);
        }
        else
        {
            existing.AccrualFrequency = setting.AccrualFrequency;
            existing.AccrualStart = setting.AccrualStart;
            existing.AutoAccrual = setting.AutoAccrual;
            existing.AdjustOnLeaveTaken = setting.AdjustOnLeaveTaken;
            existing.CarryForward = setting.CarryForward;
            existing.UpdatedAtUtc = setting.UpdatedAtUtc;
            _context.LeaveCategoryPolicySettings.Update(existing);
        }
    }
}
