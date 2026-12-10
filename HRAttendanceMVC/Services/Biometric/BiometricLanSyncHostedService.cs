namespace HRAttendanceMVC.Services.Biometric;

/// <summary>
/// Periodically polls LAN biometric devices every 15 seconds (mirrors BiometricWeb/server.js pollLanMachines).
/// </summary>
public sealed class BiometricLanSyncHostedService : BackgroundService
{
    private readonly BiometricLiveService _biometricService;
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<BiometricLanSyncHostedService> _logger;

    public BiometricLanSyncHostedService(
        BiometricLiveService biometricService,
        IServiceProvider serviceProvider,
        ILogger<BiometricLanSyncHostedService> logger)
    {
        _biometricService = biometricService;
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Delay briefly so startup/migrations finish first
        await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _biometricService.PollAllLanMachinesAsync(_serviceProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Biometric LAN sync loop error");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
