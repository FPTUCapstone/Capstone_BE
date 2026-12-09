using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using TripMate.Application.Features.Itineraries.PreTripCheck;

namespace TripMate.Infrastructure.TripAlerts;

/// <summary>
/// TM-234: runs <see cref="PreTripCheckScanner"/> every <see cref="PreTripCheckOptions.ScanInterval"/>. The scanner
/// itself does nothing while the flag is off or outside the evening window, so one failed scan is just retried.
/// </summary>
internal sealed class PreTripCheckBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<PreTripCheckOptions> options,
    ILogger<PreTripCheckBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("Pre-trip check job is disabled (PreTripCheck:Enabled=false).");
            return;
        }

        using var timer = new PeriodicTimer(options.Value.ScanInterval);
        do
        {
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PreTripCheckScanner>().ScanAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Pre-trip check scan failed with {ExceptionType}.", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}