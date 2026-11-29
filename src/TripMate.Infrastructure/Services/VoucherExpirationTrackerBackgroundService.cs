using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Coupons.Lifecycle;

namespace TripMate.Infrastructure.Services;

/// <summary>
/// UC-39 (BR-100): Runs daily at 00:00 Vietnam time (UTC+7) — plus an initial catch-up sweep
/// on startup — to mark expired vouchers and deactivate capacity-exhausted vouchers.
/// </summary>
internal sealed class VoucherExpirationTrackerBackgroundService(
    IServiceScopeFactory scopeFactory,
    IDateTimeProvider clock,
    ILogger<VoucherExpirationTrackerBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<VoucherExpirationTrackerProcessor>();
                var result = await processor.ProcessDueVouchersAsync(stoppingToken);
                if (result.ExpiredCount > 0 || result.ExhaustedCount > 0)
                {
                    logger.LogInformation(
                        "Voucher expiration tracker updated {ExpiredCount} expired and {ExhaustedCount} exhausted voucher(s).",
                        result.ExpiredCount,
                        result.ExhaustedCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Voucher expiration tracker sweep failed with {ExceptionType}.", exception.GetType().Name);
            }

            try
            {
                var delay = ComputeDelayUntilNextVietnamMidnight(clock.UtcNow);
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    internal static TimeSpan ComputeDelayUntilNextVietnamMidnight(DateTimeOffset utcNow)
    {
        var vnNow = utcNow.ToOffset(VietnamOffset);
        var nextMidnightVn = new DateTimeOffset(
            vnNow.Date.AddDays(1),
            VietnamOffset);
        var delay = nextMidnightVn - vnNow;
        return delay > TimeSpan.Zero ? delay : TimeSpan.FromMinutes(1);
    }
}