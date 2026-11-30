using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Operator.CommissionStatements;

namespace TripMate.Infrastructure.Services;

/// <summary>
/// Automates the Tour Operator Direct Commission statement lifecycle (OperatorDirect payment model).
/// Separate from <see cref="CommissionStatementLifecycleHostedService"/> (commercial Service Providers):
/// the two commission systems are intentionally independent. Unlike the Service Provider flow, this one
/// never locks an account or revokes sessions on overdue — it only marks Overdue and sends a reminder.
/// </summary>
public sealed class DirectCommissionStatementLifecycleHostedService(
    IServiceScopeFactory scopes,
    ILogger<DirectCommissionStatementLifecycleHostedService> logger) : BackgroundService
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
                using var scope = scopes.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<IDirectCommissionStatementAutomationService>();
                var clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();

                var nowUtc = clock.UtcNow;
                var nowVn = nowUtc.ToOffset(TimeSpan.FromHours(7));

                // On the 1st day of the month, auto-issue statements for every eligible TO for the previous month.
                var currentPeriod = $"{nowVn.Year:D4}-{nowVn.Month:D2}";
                if (nowVn.Day == 1 && _lastPeriodGenerated != currentPeriod)
                {
                    logger.LogInformation("Triggering monthly Direct Commission statement generation on 1st of month.");
                    var summary = await service.GenerateStatementsAsync(null, stoppingToken);
                    _lastPeriodGenerated = currentPeriod;
                    logger.LogInformation(
                        "Generated {Generated} Direct Commission statements for period {Period} ({Skipped} skipped, {Failed} failed).",
                        summary.GeneratedCount, summary.Period, summary.SkippedCount, summary.FailedCount);
                }

                // Daily overdue marking + reminder. No account lock for this flow (by design).
                var overdueSummary = await service.ProcessOverdueStatementsAsync(nowUtc, stoppingToken);
                if (overdueSummary.MarkedOverdueCount > 0)
                {
                    logger.LogInformation(
                        "Direct Commission overdue processing: {Overdue} statement(s) marked overdue.",
                        overdueSummary.MarkedOverdueCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Direct Commission statement lifecycle processing failed. Retrying on next interval.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
