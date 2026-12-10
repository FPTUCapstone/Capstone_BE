using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using TripMate.Application.Features.Providers.CommissionStatements;

namespace TripMate.Infrastructure.Services;

public sealed class CommissionStatementLifecycleHostedService(
    IServiceScopeFactory scopes,
    ILogger<CommissionStatementLifecycleHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);
    private string? _lastPeriodGenerated;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await RunCycleAsync(DateTimeOffset.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Commission statement lifecycle processing failed. Retrying on next interval.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task RunCycleAsync(DateTimeOffset nowUtc, CancellationToken stoppingToken)
    {
        using var scope = scopes.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ICommissionStatementService>();

        var nowVn = nowUtc.ToOffset(TimeSpan.FromHours(7));

        // Ensure previous-month statements are generated (BR-199, §3.10.7), including catch-up after day-1 downtime.
        var previousMonth = nowVn.DateTime.AddMonths(-1);
        var targetPeriod = $"{previousMonth.Year:D4}-{previousMonth.Month:D2}";
        if (_lastPeriodGenerated != targetPeriod)
        {
            logger.LogInformation("Ensuring monthly commission statements are generated for period {Period}.", targetPeriod);
            var summary = await service.GenerateStatementsAsync(targetPeriod, stoppingToken);
            _lastPeriodGenerated = targetPeriod;
            logger.LogInformation(
                "Commission statement generation for period {Period}: {Count} generated, {Skipped} skipped.",
                summary.Period,
                summary.GeneratedCount,
                summary.SkippedCount);
        }

        // Daily overdue checks and 15-day account locks (BR-200, §3.10.7)
        var overdueSummary = await service.ProcessOverdueStatementsAsync(nowUtc, stoppingToken);
        if (overdueSummary.MarkedOverdueCount > 0 || overdueSummary.AccountsLockedCount > 0)
        {
            logger.LogInformation("Commission overdue processing: {Overdue} marked overdue, {Locked} accounts locked.",
                overdueSummary.MarkedOverdueCount, overdueSummary.AccountsLockedCount);
        }
    }
}