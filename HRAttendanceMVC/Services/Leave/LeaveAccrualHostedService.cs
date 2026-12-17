using HRAttendanceMVC.Application.Interfaces;

namespace HRAttendanceMVC.Services.Leave;

/// <summary>
/// Periodically runs monthly leave accrual for active employees across all organizations
/// based on their EmployeeCategory and LeaveType policy rules.
/// </summary>
public sealed class LeaveAccrualHostedService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<LeaveAccrualHostedService> _logger;

    public LeaveAccrualHostedService(
        IServiceProvider serviceProvider,
        ILogger<LeaveAccrualHostedService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var balanceService = scope.ServiceProvider.GetService<ILeaveBalanceService>();
                if (balanceService != null)
                {
                    var credited = await balanceService.EnsureMonthlyAccrualAsync(null, null, stoppingToken);
                    if (credited > 0)
                    {
                        _logger.LogInformation("Automatically credited {Count} monthly leave accrual(s).", credited);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Monthly leave accrual background check encountered an error.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
