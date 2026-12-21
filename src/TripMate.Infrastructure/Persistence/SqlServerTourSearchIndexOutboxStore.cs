using System.Data;

using Microsoft.EntityFrameworkCore;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Services.TourSemanticSearch;

namespace TripMate.Infrastructure.Persistence;

public sealed record TourSearchIndexClaim(
    long Id,
    long TourId,
    Guid LeaseToken,
    int AttemptCount,
    int MaxAttempts);

public interface ITourSearchIndexOutboxStore
{
    Task<IReadOnlyList<TourSearchIndexClaim>> ClaimDueAsync(
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        int batchSize,
        CancellationToken cancellationToken);

    Task CompleteBatchAsync(
        IReadOnlyList<TourSearchIndexClaim> claims,
        DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken);

    Task FailBatchAsync(
        IReadOnlyList<TourSearchIndexClaim> claims,
        string safeErrorCode,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken);
}

internal sealed class SqlServerTourSearchIndexOutboxStore(ApplicationDbContext dbContext)
    : ITourSearchIndexOutboxStore
{
    public async Task<IReadOnlyList<TourSearchIndexClaim>> ClaimDueAsync(
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        int batchSize,
        CancellationToken cancellationToken)
    {
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        }

        if (batchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize));
        }

        var now = nowUtc.ToUniversalTime();
        if (!dbContext.Database.IsRelational())
        {
            return await ClaimInMemoryAsync(now, leaseDuration, batchSize, cancellationToken);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken);

        List<TourSearchIndexOutboxItem> dueItems = await dbContext.TourSearchIndexOutbox
            .FromSqlInterpolated($"""
                SELECT TOP ({batchSize}) *
                FROM commerce.TourSearchIndexOutbox WITH (UPDLOCK, READPAST, ROWLOCK)
                WHERE (sync_status = 'Pending'
                       AND not_before_at <= {now}
                       AND attempt_count < max_attempts)
                   OR (sync_status = 'InProgress'
                       AND lease_expires_at <= {now})
                ORDER BY not_before_at, index_outbox_id
                """)
            .ToListAsync(cancellationToken);

        List<TourSearchIndexClaim> claims = LeaseItems(dueItems, now, leaseDuration);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claims;
    }

    public Task CompleteBatchAsync(
        IReadOnlyList<TourSearchIndexClaim> claims,
        DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken) =>
        TransitionBatchAsync(
            claims,
            (item, _) => item.Complete(completedAtUtc),
            cancellationToken);

    public Task FailBatchAsync(
        IReadOnlyList<TourSearchIndexClaim> claims,
        string safeErrorCode,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken) =>
        TransitionBatchAsync(
            claims,
            (item, claim) =>
            {
                if (claim.AttemptCount >= claim.MaxAttempts)
                {
                    item.Exhaust(safeErrorCode, nowUtc);
                }
                else
                {
                    DateTimeOffset retryAt = nowUtc + TourSearchIndexRetryPolicy.GetDelayForAttempt(claim.AttemptCount);
                    item.ScheduleRetry(safeErrorCode, retryAt, nowUtc);
                }
            },
            cancellationToken);

    private async Task<IReadOnlyList<TourSearchIndexClaim>> ClaimInMemoryAsync(
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int batchSize,
        CancellationToken cancellationToken)
    {
        List<TourSearchIndexOutboxItem> dueItems = await dbContext.TourSearchIndexOutbox
            .Where(item =>
                (item.Status == TourSearchIndexSyncStatus.Pending
                 && item.NotBeforeAtUtc <= now
                 && item.AttemptCount < item.MaxAttempts)
                || (item.Status == TourSearchIndexSyncStatus.InProgress
                    && item.LeaseExpiresAtUtc != null
                    && item.LeaseExpiresAtUtc <= now))
            .OrderBy(item => item.NotBeforeAtUtc)
            .ThenBy(item => item.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        List<TourSearchIndexClaim> claims = LeaseItems(dueItems, now, leaseDuration);
        await dbContext.SaveChangesAsync(cancellationToken);
        return claims;
    }

    private static List<TourSearchIndexClaim> LeaseItems(
        List<TourSearchIndexOutboxItem> dueItems,
        DateTimeOffset now,
        TimeSpan leaseDuration)
    {
        var claims = new List<TourSearchIndexClaim>(dueItems.Count);
        foreach (TourSearchIndexOutboxItem item in dueItems)
        {
            if (item.Status == TourSearchIndexSyncStatus.InProgress
                && !item.RecoverExpiredLease(now))
            {
                continue;
            }

            Guid token = Guid.NewGuid();
            item.BeginAttempt(token, now + leaseDuration, now);
            claims.Add(new TourSearchIndexClaim(
                item.Id,
                item.TourId,
                token,
                item.AttemptCount,
                item.MaxAttempts));
        }

        return claims;
    }

    private async Task TransitionBatchAsync(
        IReadOnlyList<TourSearchIndexClaim> claims,
        Action<TourSearchIndexOutboxItem, TourSearchIndexClaim> transition,
        CancellationToken cancellationToken)
    {
        if (claims.Count == 0)
        {
            return;
        }

        if (!dbContext.Database.IsRelational())
        {
            long[] ids = claims.Select(c => c.Id).ToArray();
            Dictionary<long, TourSearchIndexOutboxItem> items = await dbContext.TourSearchIndexOutbox
                .Where(item => ids.Contains(item.Id) && item.Status == TourSearchIndexSyncStatus.InProgress)
                .ToDictionaryAsync(item => item.Id, cancellationToken);
            foreach (TourSearchIndexClaim claim in claims)
            {
                if (items.TryGetValue(claim.Id, out var item) && item.LeaseToken == claim.LeaseToken)
                {
                    transition(item, claim);
                }
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken);

        foreach (TourSearchIndexClaim claim in claims)
        {
            TourSearchIndexOutboxItem? item = await dbContext.TourSearchIndexOutbox
                .FromSqlInterpolated($"""
                    SELECT *
                    FROM commerce.TourSearchIndexOutbox WITH (UPDLOCK, ROWLOCK)
                    WHERE index_outbox_id = {claim.Id}
                      AND sync_status = 'InProgress'
                      AND lease_token = {claim.LeaseToken}
                    """)
                .SingleOrDefaultAsync(cancellationToken);

            if (item is not null)
            {
                transition(item, claim);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}