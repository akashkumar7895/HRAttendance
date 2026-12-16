using HRAttendanceMVC.Application.Interfaces;

namespace HRAttendanceMVC.Services.Appraisal;

/// <summary>
/// Periodically scans active employees' JoiningDate and automatically creates 365-day Appraisal Notifications
/// for both Employees and HR without manual reminders.
/// </summary>
public sealed class AppraisalNotificationHostedService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<AppraisalNotificationHostedService> _logger;

    public AppraisalNotificationHostedService(
        IServiceProvider serviceProvider,
        ILogger<AppraisalNotificationHostedService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var appraisalService = scope.ServiceProvider.GetService<IAppraisalNotificationService>();
                if (appraisalService != null)
                {
                    var created = await appraisalService.EnsureDueAppraisalNotificationsAsync(null, stoppingToken);
                    if (created > 0)
                    {
                        _logger.LogInformation("Automatically triggered {Count} 365-day appraisal notification(s).", created);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Appraisal notification background check encountered an error.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
