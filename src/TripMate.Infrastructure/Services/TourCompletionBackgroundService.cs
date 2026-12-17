using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using TripMate.Application.Features.Traveler.Bookings.Completion;

namespace TripMate.Infrastructure.Services;

/// <summary>
/// Tour Completion Service: periodically closes ended departures and their Confirmed bookings. Does nothing while
/// <see cref="TourCompletionOptions.Enabled"/> is false.
/// </summary>
internal sealed class TourCompletionBackgroundService(
    IServiceScopeFactory scopeFactory,
    TourCompletionOptions options,
    ILogger<TourCompletionBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("Tour completion is disabled ({Section}:Enabled is false).", TourCompletionOptions.SectionName);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                TourCompletionProcessor processor = scope.ServiceProvider.GetRequiredService<TourCompletionProcessor>();
                TourCompletionSweepResult result = await processor.ProcessDueAsync(stoppingToken);
                if (result.SchedulesCompleted > 0 || result.BookingsCompleted > 0)
                {
                    logger.LogInformation(
                        "Tour completion sweep completed: {ScheduleCount} departure(s) and {BookingCount} booking(s) completed.",
                        result.SchedulesCompleted,
                        result.BookingsCompleted);
                }

                foreach (TourCompletionFailure failure in result.Failures)
                {
                    logger.LogError(
                        "Tour completion failed for departure {ScheduleId}; {ExceptionType} will be retried on the next sweep.",
                        failure.ScheduleId,
                        failure.ExceptionType);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Tour completion sweep failed with {ExceptionType}.", exception.GetType().Name);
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