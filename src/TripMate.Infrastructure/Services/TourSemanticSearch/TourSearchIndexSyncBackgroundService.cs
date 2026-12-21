using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Tours.SemanticSearch;

namespace TripMate.Infrastructure.Services.TourSemanticSearch;

internal sealed class TourSearchIndexSyncBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<TourSemanticSearchOptions> options,
    IDateTimeProvider clock,
    ILogger<TourSearchIndexSyncBackgroundService> logger) : BackgroundService
{
    private const int MaxBatchesPerTick = 8;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TourSemanticSearchOptions settings = options.Value;
        if (!settings.Enabled || !settings.SyncWorkerEnabled)
        {
            logger.LogInformation("Tour semantic search sync worker is disabled by configuration.");
            return;
        }

        logger.LogInformation(
            "Tour semantic search sync worker started. Collection: {Collection}; PollInterval: {PollInterval}; ReconciliationInterval: {ReconciliationInterval}.",
            settings.CollectionName,
            settings.PollInterval,
            settings.ReconciliationInterval);

        DateTimeOffset? lastReconciledAtUtc = null;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<TourSearchIndexSyncProcessor>();

                DateTimeOffset now = clock.UtcNow.ToUniversalTime();
                if (lastReconciledAtUtc is null || now - lastReconciledAtUtc.Value >= settings.ReconciliationInterval)
                {
                    TourSearchReconciliationSummary summary = await processor.ReconcileFullCatalogAsync(
                        settings.BatchSize,
                        stoppingToken);
                    lastReconciledAtUtc = clock.UtcNow.ToUniversalTime();
                    if (summary.UpsertedCount > 0 || summary.DeletedCount > 0)
                    {
                        logger.LogInformation(
                            "Tour search reconciliation synced {PublicCount} public tours ({UpsertedCount} upserted, {DeletedCount} deleted).",
                            summary.PublicTourCount,
                            summary.UpsertedCount,
                            summary.DeletedCount);
                    }
                }

                for (int batch = 0; batch < MaxBatchesPerTick && !stoppingToken.IsCancellationRequested; batch++)
                {
                    int processed = await processor.ProcessDueOutboxBatchAsync(
                        settings.LeaseDuration,
                        settings.BatchSize,
                        stoppingToken);
                    if (processed < settings.BatchSize)
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    "Tour semantic search sync tick failed with {ExceptionType}; will retry on next poll.",
                    exception.GetType().Name);
            }

            try
            {
                await Task.Delay(settings.PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        logger.LogInformation("Tour semantic search sync worker stopped.");
    }
}