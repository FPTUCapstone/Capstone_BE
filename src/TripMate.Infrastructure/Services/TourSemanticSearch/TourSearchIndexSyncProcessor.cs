using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Tours.SemanticSearch;
using TripMate.Application.Features.Tours.Shared;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Infrastructure.Services.TourSemanticSearch;

public sealed record TourSearchReconciliationSummary(
    int PublicTourCount,
    int UpsertedCount,
    int DeletedCount);

public sealed class TourSearchIndexSyncProcessor(
    IApplicationDbContext dbContext,
    ITourSearchIndexOutboxStore outboxStore,
    ITourEmbeddingClient embeddingClient,
    ITourVectorStore vectorStore,
    IDateTimeProvider clock,
    ILogger<TourSearchIndexSyncProcessor> logger)
{
    private const int ReconciliationSqlPageSize = 256;

    /// <summary>
    /// Claims up to <paramref name="batchSize"/> due outbox items, deduplicates by tour id,
    /// embeds and upserts currently public tours, and deletes non-public/removed tours from Qdrant.
    /// </summary>
    public async Task<int> ProcessDueOutboxBatchAsync(
        TimeSpan leaseDuration,
        int batchSize,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow.ToUniversalTime();
        IReadOnlyList<TourSearchIndexClaim> claims = await outboxStore.ClaimDueAsync(
            now,
            leaseDuration,
            batchSize,
            cancellationToken);
        if (claims.Count == 0)
        {
            return 0;
        }

        long[] distinctTourIds = claims.Select(claim => claim.TourId).Distinct().ToArray();
        try
        {
            IReadOnlyList<TourSemanticDocument> publicDocs = await LoadPublicDocumentsByIdsAsync(
                distinctTourIds,
                now,
                cancellationToken);
            var publicIds = publicDocs.Select(doc => doc.TourId).ToHashSet();
            long[] nonPublicIds = distinctTourIds.Where(id => !publicIds.Contains(id)).ToArray();

            if (publicDocs.Count > 0)
            {
                await EmbedAndUpsertAsync(publicDocs, cancellationToken);
            }

            if (nonPublicIds.Length > 0)
            {
                await vectorStore.DeleteBatchAsync(nonPublicIds, cancellationToken);
            }

            await outboxStore.CompleteBatchAsync(claims, clock.UtcNow.ToUniversalTime(), cancellationToken);
            return claims.Count;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            string errorCode = ClassifyErrorCode(exception);
            logger.LogWarning(
                "Tour search index outbox batch failed with {ExceptionType} ({ErrorCode}) for {ClaimCount} items; scheduling retry.",
                exception.GetType().Name,
                errorCode,
                claims.Count);
            await outboxStore.FailBatchAsync(claims, errorCode, clock.UtcNow.ToUniversalTime(), cancellationToken);
            return claims.Count;
        }
    }

    /// <summary>
    /// Reconciles the entire public SQL tour catalog (with keyset pagination, no 256-tour cap)
    /// against the Qdrant point manifest: upserts any missing/stale/old-version tours and deletes
    /// any points whose tours are no longer public.
    /// </summary>
    public async Task<TourSearchReconciliationSummary> ReconcileFullCatalogAsync(
        int batchSize,
        CancellationToken cancellationToken)
    {
        int effectiveBatchSize = Math.Clamp(batchSize, 1, 64);
        DateTimeOffset now = clock.UtcNow.ToUniversalTime();

        await vectorStore.EnsureCollectionAsync(cancellationToken);
        IReadOnlyDictionary<long, IndexedTourPointState> manifest =
            await vectorStore.ScrollManifestAsync(cancellationToken);

        var seenPublicIds = new HashSet<long>();
        var pendingUpsert = new List<TourSemanticDocument>(effectiveBatchSize);
        int publicCount = 0;
        int upsertedCount = 0;
        long lastTourId = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            IReadOnlyList<TourSemanticDocument> page = await LoadPublicDocumentsPageAsync(
                lastTourId,
                ReconciliationSqlPageSize,
                now,
                cancellationToken);
            if (page.Count == 0)
            {
                break;
            }

            foreach (TourSemanticDocument doc in page)
            {
                lastTourId = doc.TourId;
                publicCount++;
                seenPublicIds.Add(doc.TourId);

                bool isFresh = manifest.TryGetValue(doc.TourId, out IndexedTourPointState? indexed)
                    && indexed.ModelVersion == TourSemanticModel.IndexContractVersion
                    && indexed.Fingerprint == doc.Fingerprint;
                if (!isFresh)
                {
                    pendingUpsert.Add(doc);
                    if (pendingUpsert.Count >= effectiveBatchSize)
                    {
                        await EmbedAndUpsertAsync(pendingUpsert, cancellationToken);
                        upsertedCount += pendingUpsert.Count;
                        pendingUpsert.Clear();
                    }
                }
            }

            if (page.Count < ReconciliationSqlPageSize)
            {
                break;
            }
        }

        if (pendingUpsert.Count > 0)
        {
            await EmbedAndUpsertAsync(pendingUpsert, cancellationToken);
            upsertedCount += pendingUpsert.Count;
        }

        long[] stalePointIds = manifest.Keys
            .Where(id => !seenPublicIds.Contains(id))
            .ToArray();
        if (stalePointIds.Length > 0)
        {
            await vectorStore.DeleteBatchAsync(stalePointIds, cancellationToken);
        }

        return new TourSearchReconciliationSummary(publicCount, upsertedCount, stalePointIds.Length);
    }

    private async Task EmbedAndUpsertAsync(
        IReadOnlyList<TourSemanticDocument> documents,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<float[]> vectors = await embeddingClient.EmbedPassagesAsync(
            documents.Select(doc => doc.EmbeddingText).ToArray(),
            cancellationToken);
        if (vectors.Count != documents.Count)
        {
            throw new InvalidDataException("Embedding batch count mismatch.");
        }

        var points = new TourVectorPoint[documents.Count];
        for (int index = 0; index < documents.Count; index++)
        {
            points[index] = new TourVectorPoint(
                documents[index].TourId,
                vectors[index],
                documents[index].Fingerprint,
                TourSemanticModel.IndexContractVersion);
        }

        await vectorStore.UpsertBatchAsync(points, cancellationToken);
    }

    private Task<IReadOnlyList<TourSemanticDocument>> LoadPublicDocumentsByIdsAsync(
        IReadOnlyCollection<long> tourIds,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        if (tourIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<TourSemanticDocument>>([]);
        }

        var query = dbContext.Tours
            .AsNoTracking()
            .Where(TourVisibility.PublicTour(nowUtc))
            .Where(tour => tourIds.Contains(tour.Id))
            .OrderBy(tour => tour.Id);
        return MaterializeDocumentsAsync(query, cancellationToken);
    }

    private Task<IReadOnlyList<TourSemanticDocument>> LoadPublicDocumentsPageAsync(
        long afterTourId,
        int take,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var query = dbContext.Tours
            .AsNoTracking()
            .Where(TourVisibility.PublicTour(nowUtc))
            .Where(tour => tour.Id > afterTourId)
            .OrderBy(tour => tour.Id)
            .Take(take);
        return MaterializeDocumentsAsync(query, cancellationToken);
    }

    private async Task<IReadOnlyList<TourSemanticDocument>> MaterializeDocumentsAsync(
        IQueryable<Domain.Entities.Tour> scopedTours,
        CancellationToken cancellationToken)
    {
        var rows = await scopedTours
            .Select(tour => new
            {
                tour.Id,
                tour.Title,
                CategoryName = tour.Category != null && tour.Category.IsActive ? tour.Category.Name : null,
                tour.DestinationSummary,
                tour.Highlights,
                tour.Description,
                OperatorName = tour.OperatorProfile.CompanyName,
            })
            .ToArrayAsync(cancellationToken);

        if (rows.Length == 0)
        {
            return [];
        }

        long[] ids = rows.Select(row => row.Id).ToArray();

        var destinations = await dbContext.TourDestinations
            .AsNoTracking()
            .Where(link => ids.Contains(link.TourId))
            .OrderBy(link => link.TourId)
            .ThenBy(link => link.SequenceNo)
            .Select(link => new { link.TourId, link.Destination.Name })
            .ToListAsync(cancellationToken);
        Dictionary<long, string[]> destinationsByTour = destinations
            .GroupBy(item => item.TourId)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Name).ToArray());

        var pois = await dbContext.TourItineraryItems
            .AsNoTracking()
            .Where(item => ids.Contains(item.TourId) && item.Poi.Status == PointOfInterestStatus.Active)
            .OrderBy(item => item.TourId)
            .ThenBy(item => item.DayNo)
            .ThenBy(item => item.SequenceNo)
            .Select(item => new { item.TourId, item.Poi.Name })
            .ToListAsync(cancellationToken);
        Dictionary<long, string[]> poisByTour = pois
            .GroupBy(item => item.TourId)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Name).ToArray());

        return rows.Select(row => TourSemanticDocument.Build(new TourSemanticDocumentInput(
            row.Id,
            row.Title,
            row.CategoryName,
            destinationsByTour.GetValueOrDefault(row.Id) ?? [],
            row.DestinationSummary,
            poisByTour.GetValueOrDefault(row.Id) ?? [],
            row.Highlights,
            row.Description,
            row.OperatorName))).ToArray();
    }

    private static string ClassifyErrorCode(Exception exception) => exception switch
    {
        TimeoutException or OperationCanceledException => "TOUR_SEARCH_SYNC_TIMEOUT",
        InvalidDataException or JsonException => "TOUR_SEARCH_SYNC_INVALID_CONTRACT",
        HttpRequestException => "TOUR_SEARCH_SYNC_DEPENDENCY_UNAVAILABLE",
        _ => "TOUR_SEARCH_SYNC_UNEXPECTED_ERROR",
    };
}