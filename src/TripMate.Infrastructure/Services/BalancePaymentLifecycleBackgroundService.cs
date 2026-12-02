using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using TripMate.Application.Features.Traveler.Bookings.Balance;
using TripMate.Application.Features.Traveler.Bookings.Common;

namespace TripMate.Infrastructure.Services;

/// <summary>
/// Periodically processes DepositPaid bookings for balance reminders and overdue deposit forfeiture.
/// </summary>
internal sealed class BalancePaymentLifecycleBackgroundService(
    IServiceScopeFactory scopeFactory,
    TourBookingOptions options,
    ILogger<BalancePaymentLifecycleBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                BalancePaymentLifecycleProcessor processor = scope.ServiceProvider
                    .GetRequiredService<BalancePaymentLifecycleProcessor>();
                BalanceLifecycleSweepResult result = await processor.ProcessDueAsync(stoppingToken);
                if (result.ForfeitedCount > 0 || result.RemindedCount > 0)
                {
                    logger.LogInformation(
                        "Balance payment sweep completed: forfeited {ForfeitedCount}, reminded {RemindedCount} booking(s).",
                        result.ForfeitedCount,
                        result.RemindedCount);
                }

                foreach (BalanceLifecycleFailure failure in result.Failures)
                {
                    logger.LogError(
                        "Balance payment sweep failed for booking {BookingId}; {ExceptionType} will be retried on the next sweep.",
                        failure.BookingId,
                        failure.ExceptionType);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(
                    "Balance payment lifecycle sweep failed with {ExceptionType}.",
                    exception.GetType().Name);
            }

            try
            {
                await Task.Delay(options.BalanceLifecycleSweepInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
