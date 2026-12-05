using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Payouts;

/// <summary>
/// QA-P0-TM82-TM106-TM110 (plan Task D2): PayoutBatch.RowVersion (mapped via .IsRowVersion() in
/// PayoutBatchConfiguration) must make a second concurrent write to the same batch fail with
/// DbUpdateConcurrencyException instead of silently overwriting the first. This is the precondition
/// for TM-110's Retry-vs-Resolve race (finding D-01) to ever be caught — before this column
/// existed, MarkPayoutBatchResolvedCommandHandler's existing DbUpdateConcurrencyException catch
/// was unreachable.
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class PayoutBatchConcurrencySqlServerTests
{
    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TwoConcurrentSaves_OnTheSameBatch_SecondOneFailsWithConcurrencyException()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var batchId = await SeedSettlementFailedBatchAsync(database);

        await using var firstContext = database.CreateDbContext();
        await using var secondContext = database.CreateDbContext();
        var firstLoaded = await firstContext.PayoutBatches.SingleAsync(b => b.Id == batchId);
        var secondLoaded = await secondContext.PayoutBatches.SingleAsync(b => b.Id == batchId);

        firstLoaded.MarkResolved("First administrator's resolution.", DateTimeOffset.UtcNow);
        secondLoaded.MarkResolved("Second administrator's resolution.", DateTimeOffset.UtcNow.AddSeconds(1));

        await firstContext.SaveChangesAsync();
        var secondSave = async () => await secondContext.SaveChangesAsync();

        await secondSave.Should().ThrowAsync<DbUpdateConcurrencyException>(
            "the row_version token must detect the lost update instead of silently overwriting the first resolution");
    }

    private static async Task<long> SeedSettlementFailedBatchAsync(SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var now = DateTimeOffset.UtcNow;

        var operatorUser = new User
        {
            Role = UserRole.TourOperator,
            Email = $"op-{suffix}@tripmate.test",
            FullName = "Operator",
            Status = AccountStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        context.Users.Add(operatorUser);
        await context.SaveChangesAsync();

        var batch = PayoutBatch.Create(DateOnly.FromDateTime(now.Date), operatorUser.Id, now);
        context.PayoutBatches.Add(batch);
        batch.MarkFailedWithoutAttempt(now);
        await context.SaveChangesAsync();

        return batch.Id;
    }
}