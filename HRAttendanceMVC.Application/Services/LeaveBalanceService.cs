using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Application.Services;

public class LeaveBalanceService : ILeaveBalanceService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public LeaveBalanceService(IUnitOfWork unitOfWork, TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<int> EnsureMonthlyAccrualAsync(int? hrUserId = null, int? employeeId = null, CancellationToken cancellationToken = default)
    {
        var now = TimeHelper.NowFrom(_timeProvider);
        int currentYear = now.Year;
        int currentMonth = now.Month;

        IReadOnlyList<Employee> employees;
        if (employeeId.HasValue)
        {
            var single = await _unitOfWork.Employees.GetByIdAsync(employeeId.Value, cancellationToken);
            employees = single != null && single.IsActive ? new[] { single } : Array.Empty<Employee>();
        }
        else
        {
            employees = await _unitOfWork.Employees.GetActiveEmployeesOrderedByNameAsync(hrUserId, cancellationToken);
        }

        if (employees.Count == 0)
        {
            return 0;
        }

        var allLeaveTypes = await _unitOfWork.LeaveTypes.GetAllOrderedByNameAsync(hrUserId, cancellationToken);
        var activeAccrualTypes = allLeaveTypes
            .Where(lt => lt.IsActive && lt.AutoAccrual && lt.MonthlyAccrualDays > 0)
            .ToList();

        if (activeAccrualTypes.Count == 0)
        {
            return 0;
        }

        var approvedRequests = await _unitOfWork.LeaveRequests.FindAsync(
            r => r.Status == DomainStatusNames.LeaveApproved && r.FromDate.Year == currentYear,
            cancellationToken);

        var approvedDaysByEmpAndType = approvedRequests
            .GroupBy(r => (r.EmployeeId, r.LeaveTypeId))
            .ToDictionary(g => g.Key, g => (decimal)g.Sum(r => r.TotalDays));

        int creditedCount = 0;

        foreach (var emp in employees)
        {
            if (emp.JoiningDate.Date > new DateTime(currentYear, currentMonth, DateTime.DaysInMonth(currentYear, currentMonth)))
            {
                continue;
            }

            var matchingPolicies = activeAccrualTypes
                .Where(lt => lt.HrUserId == emp.HrUserId
                    && string.Equals(lt.EmployeeCategory, emp.EmployeeCategory, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var lt in matchingPolicies)
            {
                var balance = await GetOrCreateBalanceInternalAsync(
                    emp.Id,
                    lt,
                    currentYear,
                    approvedDaysByEmpAndType.TryGetValue((emp.Id, lt.Id), out var used) ? used : 0m,
                    now,
                    cancellationToken);

                if (lt.CarryForward && emp.JoiningDate.Year < currentYear)
                {
                    var hasCf = await _unitOfWork.LeaveBalances.HasTransactionAsync(
                        emp.Id, lt.Id, currentYear, null, DomainStatusNames.LeaveTxCarryForward, cancellationToken);

                    if (!hasCf)
                    {
                        var prevYearBalance = await _unitOfWork.LeaveBalances.GetBalanceAsync(emp.Id, lt.Id, currentYear - 1, cancellationToken);
                        if (prevYearBalance != null && prevYearBalance.RemainingDays > 0m)
                        {
                            var cfDays = prevYearBalance.RemainingDays;
                            balance.CarriedForwardDays += cfDays;
                            balance.UpdatedAt = now;
                            _unitOfWork.LeaveBalances.UpdateBalance(balance);

                            await _unitOfWork.LeaveBalances.AddTransactionAsync(new LeaveBalanceTransaction
                            {
                                EmployeeId = emp.Id,
                                LeaveTypeId = lt.Id,
                                Year = currentYear,
                                Month = null,
                                TransactionType = DomainStatusNames.LeaveTxCarryForward,
                                DaysDelta = cfDays,
                                BalanceAfter = balance.RemainingDays,
                                Notes = $"Carried forward unused {lt.Name} from {currentYear - 1}",
                                CreatedBy = "System Auto-Accrual",
                                CreatedAt = now
                            }, cancellationToken);
                            creditedCount++;
                        }
                    }
                }

                if (string.Equals(lt.AccrualFrequency, DomainStatusNames.AccrualFrequencyAnnual, StringComparison.OrdinalIgnoreCase))
                {
                    var hasAnnual = await _unitOfWork.LeaveBalances.HasTransactionAsync(
                        emp.Id, lt.Id, currentYear, 1, DomainStatusNames.LeaveTxMonthlyAccrual, cancellationToken);

                    if (!hasAnnual && lt.TotalDays > 0)
                    {
                        var credit = Math.Max(0m, lt.TotalDays - balance.AccruedDays);
                        if (credit > 0m)
                        {
                            balance.AccruedDays += credit;
                            balance.LastAccruedYear = currentYear;
                            balance.LastAccruedMonth = 1;
                            balance.UpdatedAt = now;
                            _unitOfWork.LeaveBalances.UpdateBalance(balance);

                            await _unitOfWork.LeaveBalances.AddTransactionAsync(new LeaveBalanceTransaction
                            {
                                EmployeeId = emp.Id,
                                LeaveTypeId = lt.Id,
                                Year = currentYear,
                                Month = 1,
                                TransactionType = DomainStatusNames.LeaveTxMonthlyAccrual,
                                DaysDelta = credit,
                                BalanceAfter = balance.RemainingDays,
                                Notes = $"Annual entitlement credited for {currentYear} ({lt.Name})",
                                CreatedBy = "System Auto-Accrual",
                                CreatedAt = now
                            }, cancellationToken);
                            creditedCount++;
                        }
                    }
                    continue;
                }

                int startMonth = 1;
                if (string.Equals(lt.AccrualStart, DomainStatusNames.AccrualStartFromJoiningDate, StringComparison.OrdinalIgnoreCase)
                    && emp.JoiningDate.Year == currentYear)
                {
                    startMonth = emp.JoiningDate.Month;
                }

                for (int m = startMonth; m <= currentMonth; m++)
                {
                    var monthEnd = new DateTime(currentYear, m, DateTime.DaysInMonth(currentYear, m));
                    if (emp.JoiningDate.Date > monthEnd)
                    {
                        continue;
                    }

                    var alreadyAccrued = await _unitOfWork.LeaveBalances.HasTransactionAsync(
                        emp.Id, lt.Id, currentYear, m, DomainStatusNames.LeaveTxMonthlyAccrual, cancellationToken);

                    if (alreadyAccrued)
                    {
                        continue;
                    }

                    decimal credit = lt.MonthlyAccrualDays;
                    if (lt.TotalDays > 0)
                    {
                        var remainingCap = Math.Max(0m, lt.TotalDays - balance.AccruedDays);
                        credit = Math.Min(credit, remainingCap);
                    }

                    if (credit <= 0m)
                    {
                        continue;
                    }

                    balance.AccruedDays += credit;
                    balance.LastAccruedYear = currentYear;
                    balance.LastAccruedMonth = m;
                    balance.UpdatedAt = now;
                    _unitOfWork.LeaveBalances.UpdateBalance(balance);

                    await _unitOfWork.LeaveBalances.AddTransactionAsync(new LeaveBalanceTransaction
                    {
                        EmployeeId = emp.Id,
                        LeaveTypeId = lt.Id,
                        Year = currentYear,
                        Month = m,
                        TransactionType = DomainStatusNames.LeaveTxMonthlyAccrual,
                        DaysDelta = credit,
                        BalanceAfter = balance.RemainingDays,
                        Notes = $"Monthly accrual for {new DateTime(currentYear, m, 1):MMM yyyy} ({lt.Name})",
                        CreatedBy = "System Auto-Accrual",
                        CreatedAt = now
                    }, cancellationToken);

                    creditedCount++;
                }
            }
        }

        if (creditedCount > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return creditedCount;
    }

    public async Task<EmployeeLeaveSummaryDto?> GetEmployeeLeaveSummaryAsync(int employeeId, int? year = null, CancellationToken cancellationToken = default)
    {
        var employee = await _unitOfWork.Employees.GetByIdAsync(employeeId, cancellationToken);
        if (employee == null)
        {
            return null;
        }

        var targetYear = year ?? TimeHelper.NowFrom(_timeProvider).Year;
        if (targetYear == TimeHelper.NowFrom(_timeProvider).Year)
        {
            await EnsureMonthlyAccrualAsync(employee.HrUserId, employee.Id, cancellationToken);
        }

        var leaveTypes = (await _unitOfWork.LeaveTypes.GetAllOrderedByNameAsync(employee.HrUserId, cancellationToken))
            .Where(lt => lt.IsActive && string.Equals(lt.EmployeeCategory, employee.EmployeeCategory, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var balances = await _unitOfWork.LeaveBalances.GetBalancesByEmployeeAsync(employee.Id, targetYear, cancellationToken);
        var approvedRequests = await _unitOfWork.LeaveRequests.FindAsync(
            r => r.EmployeeId == employee.Id && r.Status == DomainStatusNames.LeaveApproved,
            cancellationToken);

        return BuildEmployeeSummaryDto(employee, leaveTypes, balances, approvedRequests, targetYear);
    }

    public async Task<IReadOnlyList<EmployeeLeaveSummaryDto>> GetOrganizationLeaveSummariesAsync(
        int? hrUserId = null,
        int? year = null,
        string? category = null,
        CancellationToken cancellationToken = default)
    {
        var nowYear = TimeHelper.NowFrom(_timeProvider).Year;
        var targetYear = year ?? nowYear;

        if (targetYear == nowYear)
        {
            await EnsureMonthlyAccrualAsync(hrUserId, null, cancellationToken);
        }

        var employees = await _unitOfWork.Employees.GetActiveEmployeesOrderedByNameAsync(hrUserId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(category) && DomainStatusNames.TryNormalizeEmployeeCategory(category, out var normCat))
        {
            employees = employees.Where(e => string.Equals(e.EmployeeCategory, normCat, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var leaveTypes = (await _unitOfWork.LeaveTypes.GetAllOrderedByNameAsync(hrUserId, cancellationToken))
            .Where(lt => lt.IsActive)
            .ToList();

        var allBalances = await _unitOfWork.LeaveBalances.GetBalancesByScopeAsync(hrUserId, targetYear, cancellationToken);
        var balancesByEmp = allBalances.GroupBy(b => b.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<EmployeeLeaveBalance>)g.ToList());

        var empIds = employees.Select(e => e.Id).ToHashSet();
        var allApproved = await _unitOfWork.LeaveRequests.FindAsync(
            r => empIds.Contains(r.EmployeeId) && r.Status == DomainStatusNames.LeaveApproved,
            cancellationToken);
        var approvedByEmp = allApproved.GroupBy(r => r.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<LeaveRequest>)g.ToList());

        var result = new List<EmployeeLeaveSummaryDto>(employees.Count);
        foreach (var emp in employees)
        {
            var empLeaveTypes = leaveTypes
                .Where(lt => lt.HrUserId == emp.HrUserId && string.Equals(lt.EmployeeCategory, emp.EmployeeCategory, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var empBalances = balancesByEmp.TryGetValue(emp.Id, out var bList) ? bList : Array.Empty<EmployeeLeaveBalance>();
            var empApproved = approvedByEmp.TryGetValue(emp.Id, out var rList) ? rList : Array.Empty<LeaveRequest>();

            result.Add(BuildEmployeeSummaryDto(emp, empLeaveTypes, empBalances, empApproved, targetYear));
        }

        return result;
    }

    public async Task<IReadOnlyList<LeaveBalanceTransaction>> GetTransactionsAsync(
        int? hrUserId = null,
        int? employeeId = null,
        int? year = null,
        int take = 100,
        CancellationToken cancellationToken = default)
    {
        if (employeeId.HasValue)
        {
            return await _unitOfWork.LeaveBalances.GetTransactionsByEmployeeAsync(employeeId.Value, year, take, cancellationToken);
        }

        return await _unitOfWork.LeaveBalances.GetTransactionsByScopeAsync(hrUserId, year, take, cancellationToken);
    }

    public async Task<ServiceResult<EmployeeLeaveBalance>> AdjustBalanceManuallyAsync(
        int employeeId,
        int leaveTypeId,
        decimal daysDelta,
        string? notes,
        string? actorName,
        int? year = null)
    {
        if (daysDelta == 0m)
        {
            return ServiceResult<EmployeeLeaveBalance>.Failed("Adjustment days must not be zero.");
        }

        var employee = await _unitOfWork.Employees.GetByIdAsync(employeeId);
        if (employee == null)
        {
            return ServiceResult<EmployeeLeaveBalance>.Failed("Employee not found.");
        }

        var leaveType = await _unitOfWork.LeaveTypes.GetByIdAsync(leaveTypeId);
        if (leaveType == null)
        {
            return ServiceResult<EmployeeLeaveBalance>.Failed("Leave policy not found.");
        }

        if (!string.Equals(employee.EmployeeCategory, leaveType.EmployeeCategory, StringComparison.OrdinalIgnoreCase))
        {
            return ServiceResult<EmployeeLeaveBalance>.Failed(
                $"Policy '{leaveType.Name}' belongs to {leaveType.EmployeeCategory}, but {employee.FullName} is in {employee.EmployeeCategory}.");
        }

        var now = TimeHelper.NowFrom(_timeProvider);
        int targetYear = year ?? now.Year;

        if (targetYear == now.Year)
        {
            await EnsureMonthlyAccrualAsync(employee.HrUserId, employee.Id);
        }

        var approvedRequests = await _unitOfWork.LeaveRequests.FindAsync(
            r => r.EmployeeId == employee.Id
                && r.LeaveTypeId == leaveType.Id
                && r.Status == DomainStatusNames.LeaveApproved
                && r.FromDate.Year == targetYear);

        var balance = await GetOrCreateBalanceInternalAsync(
            employee.Id,
            leaveType,
            targetYear,
            approvedRequests.Sum(r => r.TotalDays),
            now,
            CancellationToken.None);

        // For non-monthly policies with TotalDays > 0, ensure AccruedDays reflects annual entitlement when adjusting
        if ((!leaveType.AutoAccrual || leaveType.MonthlyAccrualDays <= 0m) && leaveType.TotalDays > 0 && balance.AccruedDays == 0m)
        {
            balance.AccruedDays = leaveType.TotalDays;
        }

        balance.ManualAdjustmentDays += daysDelta;
        balance.UpdatedAt = now;
        _unitOfWork.LeaveBalances.UpdateBalance(balance);

        var txType = daysDelta > 0m ? DomainStatusNames.LeaveTxManualIncrease : DomainStatusNames.LeaveTxManualDecrease;
        var cleanNotes = string.IsNullOrWhiteSpace(notes)
            ? (daysDelta > 0m ? $"Manual balance increase (+{daysDelta:0.##}d)" : $"Manual balance deduction ({daysDelta:0.##}d)")
            : notes.Trim();

        await _unitOfWork.LeaveBalances.AddTransactionAsync(new LeaveBalanceTransaction
        {
            EmployeeId = employee.Id,
            LeaveTypeId = leaveType.Id,
            Year = targetYear,
            Month = null,
            TransactionType = txType,
            DaysDelta = daysDelta,
            BalanceAfter = balance.RemainingDays,
            Notes = cleanNotes,
            CreatedBy = string.IsNullOrWhiteSpace(actorName) ? "HR/Admin" : actorName.Trim(),
            CreatedAt = now
        });

        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<EmployeeLeaveBalance>.Ok(
            balance,
            $"Leave balance {(daysDelta > 0m ? "increased" : "decreased")} by {Math.Abs(daysDelta):0.##} day(s). Updated remaining balance: {balance.RemainingDays:0.##} day(s).");
    }

    public async Task ApplyLeaveApprovalImpactAsync(LeaveRequest request, bool isApproved, string? actorName = null, string? customNote = null)
    {
        if (request.TotalDays <= 0)
        {
            return;
        }

        var leaveType = await _unitOfWork.LeaveTypes.GetByIdAsync(request.LeaveTypeId);
        if (leaveType == null || !leaveType.AdjustOnLeaveTaken)
        {
            return;
        }

        var now = TimeHelper.NowFrom(_timeProvider);
        int targetYear = request.FromDate.Year;

        if (targetYear == now.Year && leaveType.AutoAccrual && leaveType.MonthlyAccrualDays > 0m)
        {
            await EnsureMonthlyAccrualAsync(null, request.EmployeeId);
        }

        var balance = await _unitOfWork.LeaveBalances.GetBalanceAsync(request.EmployeeId, request.LeaveTypeId, targetYear);
        bool isNewBalance = balance == null;
        if (isNewBalance)
        {
            decimal initialAccrued = (!leaveType.AutoAccrual || leaveType.MonthlyAccrualDays <= 0m) ? leaveType.TotalDays : 0m;
            balance = new EmployeeLeaveBalance
            {
                EmployeeId = request.EmployeeId,
                LeaveTypeId = request.LeaveTypeId,
                Year = targetYear,
                AccruedDays = initialAccrued,
                UsedDays = 0m,
                UpdatedAt = now
            };
            await _unitOfWork.LeaveBalances.AddBalanceAsync(balance);
        }

        if (isApproved)
        {
            balance!.UsedDays += request.TotalDays;
            balance.UpdatedAt = now;
            if (!isNewBalance)
            {
                _unitOfWork.LeaveBalances.UpdateBalance(balance);
            }

            await _unitOfWork.LeaveBalances.AddTransactionAsync(new LeaveBalanceTransaction
            {
                EmployeeId = request.EmployeeId,
                LeaveTypeId = request.LeaveTypeId,
                Year = targetYear,
                Month = request.FromDate.Month,
                TransactionType = DomainStatusNames.LeaveTxLeaveApproved,
                DaysDelta = -request.TotalDays,
                BalanceAfter = balance.RemainingDays,
                LeaveRequestId = request.Id > 0 ? request.Id : null,
                Notes = customNote ?? $"Leave approved ({request.FromDate:dd MMM} - {request.ToDate:dd MMM yyyy})",
                CreatedBy = string.IsNullOrWhiteSpace(actorName) ? "HR/Admin" : actorName.Trim(),
                CreatedAt = now
            });
        }
        else
        {
            decimal restored = Math.Min(balance!.UsedDays, request.TotalDays);
            balance.UsedDays = Math.Max(0m, balance.UsedDays - request.TotalDays);
            balance.UpdatedAt = now;
            if (!isNewBalance)
            {
                _unitOfWork.LeaveBalances.UpdateBalance(balance);
            }

            if (restored > 0m)
            {
                await _unitOfWork.LeaveBalances.AddTransactionAsync(new LeaveBalanceTransaction
                {
                    EmployeeId = request.EmployeeId,
                    LeaveTypeId = request.LeaveTypeId,
                    Year = targetYear,
                    Month = request.FromDate.Month,
                    TransactionType = DomainStatusNames.LeaveTxLeaveReversed,
                    DaysDelta = restored,
                    BalanceAfter = balance.RemainingDays,
                    LeaveRequestId = request.Id > 0 ? request.Id : null,
                    Notes = customNote ?? $"Leave reversed/restored ({request.FromDate:dd MMM} - {request.ToDate:dd MMM yyyy})",
                    CreatedBy = string.IsNullOrWhiteSpace(actorName) ? "HR/Admin" : actorName.Trim(),
                    CreatedAt = now
                });
            }
        }
    }

    public async Task<decimal> GetAvailableBalanceAsync(int employeeId, LeaveType leaveType, int year, int? excludeRequestId = null)
    {
        var now = TimeHelper.NowFrom(_timeProvider);
        bool usesMonthlyAccrual = leaveType.AutoAccrual && leaveType.MonthlyAccrualDays > 0m;

        if (usesMonthlyAccrual && year == now.Year)
        {
            await EnsureMonthlyAccrualAsync(null, employeeId);
        }

        var balance = await _unitOfWork.LeaveBalances.GetBalanceAsync(employeeId, leaveType.Id, year);
        var approvedRequests = await _unitOfWork.LeaveRequests.FindAsync(x =>
            x.EmployeeId == employeeId
            && x.LeaveTypeId == leaveType.Id
            && x.Status == DomainStatusNames.LeaveApproved
            && (!excludeRequestId.HasValue || x.Id != excludeRequestId.Value));

        if (usesMonthlyAccrual)
        {
            decimal accrued = balance?.AccruedDays ?? 0m;
            decimal carried = balance?.CarriedForwardDays ?? 0m;
            decimal manual = balance?.ManualAdjustmentDays ?? 0m;
            decimal used = balance != null
                ? approvedRequests.Where(x => x.FromDate.Year == year).Sum(x => (decimal)x.TotalDays)
                : 0m;

            return Math.Max(0m, accrued + carried + manual - used);
        }

        if (leaveType.TotalDays <= 0)
        {
            return decimal.MaxValue;
        }

        decimal flatUsed = approvedRequests.Sum(x => (decimal)x.TotalDays);
        decimal manualAdj = balance?.ManualAdjustmentDays ?? 0m;
        decimal cfAdj = balance?.CarriedForwardDays ?? 0m;
        return Math.Max(0m, leaveType.TotalDays + cfAdj + manualAdj - flatUsed);
    }

    private async Task<EmployeeLeaveBalance> GetOrCreateBalanceInternalAsync(
        int employeeId,
        LeaveType leaveType,
        int year,
        decimal seedUsedDays,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var balance = await _unitOfWork.LeaveBalances.GetBalanceAsync(employeeId, leaveType.Id, year, cancellationToken);
        if (balance != null)
        {
            return balance;
        }

        balance = new EmployeeLeaveBalance
        {
            EmployeeId = employeeId,
            LeaveTypeId = leaveType.Id,
            Year = year,
            AccruedDays = 0m,
            CarriedForwardDays = 0m,
            ManualAdjustmentDays = 0m,
            UsedDays = leaveType.AdjustOnLeaveTaken ? seedUsedDays : 0m,
            UpdatedAt = now
        };
        await _unitOfWork.LeaveBalances.AddBalanceAsync(balance, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return balance;
    }

    private static EmployeeLeaveSummaryDto BuildEmployeeSummaryDto(
        Employee employee,
        IReadOnlyList<LeaveType> leaveTypes,
        IReadOnlyList<EmployeeLeaveBalance> balances,
        IReadOnlyList<LeaveRequest> approvedRequests,
        int targetYear)
    {
        var balanceMap = balances.ToDictionary(b => b.LeaveTypeId, b => b);
        var items = new List<LeaveBalanceItemDto>(leaveTypes.Count);

        foreach (var lt in leaveTypes)
        {
            balanceMap.TryGetValue(lt.Id, out var bal);
            bool usesMonthly = lt.AutoAccrual && lt.MonthlyAccrualDays > 0m;
            bool isUnlimited = !usesMonthly && lt.TotalDays <= 0;

            decimal usedFromRequests = usesMonthly
                ? approvedRequests.Where(r => r.LeaveTypeId == lt.Id && r.FromDate.Year == targetYear).Sum(r => (decimal)r.TotalDays)
                : approvedRequests.Where(r => r.LeaveTypeId == lt.Id).Sum(r => (decimal)r.TotalDays);

            decimal used = bal != null && bal.UsedDays > 0m ? bal.UsedDays : usedFromRequests;
            if (!lt.AdjustOnLeaveTaken)
            {
                used = 0m;
            }

            decimal accrued = usesMonthly ? (bal?.AccruedDays ?? 0m) : lt.TotalDays;
            decimal carried = bal?.CarriedForwardDays ?? 0m;
            decimal manual = bal?.ManualAdjustmentDays ?? 0m;
            decimal available = isUnlimited ? 0m : Math.Max(0m, accrued + carried + manual - used);

            items.Add(new LeaveBalanceItemDto
            {
                LeaveTypeId = lt.Id,
                LeaveTypeName = lt.Name,
                LeaveCode = lt.EffectiveCode,
                EmployeeCategory = lt.EmployeeCategory,
                Year = targetYear,
                AnnualEntitlementDays = lt.TotalDays,
                MonthlyAccrualRate = lt.MonthlyAccrualDays,
                AutoAccrual = lt.AutoAccrual,
                AdjustOnLeaveTaken = lt.AdjustOnLeaveTaken,
                CarryForward = lt.CarryForward,
                IsUnlimited = isUnlimited,
                AccruedDays = accrued,
                CarriedForwardDays = carried,
                ManualAdjustmentDays = manual,
                UsedDays = used,
                AvailableDays = available,
                LastAccruedMonth = bal?.LastAccruedMonth,
                LastAccruedYear = bal?.LastAccruedYear
            });
        }

        return new EmployeeLeaveSummaryDto
        {
            EmployeeId = employee.Id,
            EmployeeCode = employee.EmployeeCode,
            EmployeeName = employee.FullName,
            Department = employee.Department,
            Designation = employee.Designation,
            EmployeeCategory = employee.EmployeeCategory,
            JoiningDate = employee.JoiningDate,
            Balances = items
        };
    }
}
