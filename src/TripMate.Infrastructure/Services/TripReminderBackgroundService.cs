using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using TripMate.Application.Features.Traveler.Bookings.Reminders;

namespace TripMate.Infrastructure.Services;

/// <summary>
/// TM-247: periodically sends the in-app departure and review reminders. Does nothing while
/// <see cref="TripReminderOptions.Enabled"/> is false.
/// </summary>
internal sealed class TripReminderBackgroundService(
    IServiceScopeFactory scopeFactory,
    TripReminderOptions options,
    ILogger<TripReminderBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("Trip reminders are disabled ({Section}:Enabled is false).", TripReminderOptions.SectionName);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                TripReminderProcessor processor = scope.ServiceProvider.GetRequiredService<TripReminderProcessor>();
                TripReminderSweepResult result = await processor.ProcessDueAsync(stoppingToken);
                if (result.DepartureRemindedCount > 0 || result.ReviewRemindedCount > 0)
                {
                    logger.LogInformation(
                        "Trip reminder sweep completed: {DepartureCount} departure and {ReviewCount} review reminder(s).",
                        result.DepartureRemindedCount,
                        result.ReviewRemindedCount);
                }

                foreach (TripReminderFailure failure in result.Failures)
                {
                    logger.LogError(
                        "Trip reminder sweep failed for booking {BookingId}; {ExceptionType} will be retried on the next sweep.",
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
                logger.LogError("Trip reminder sweep failed with {ExceptionType}.", exception.GetType().Name);
            }

            try
            {
                await Task.Delay(options.SweepInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}