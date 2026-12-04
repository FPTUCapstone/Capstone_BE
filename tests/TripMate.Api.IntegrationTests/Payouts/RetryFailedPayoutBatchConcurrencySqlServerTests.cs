using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Payouts.DailySettlement;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Payouts;

/// <summary>
/// QA-P0-TM82-TM106-TM110 (plan Task D3, TM-110 finding D-01): two concurrent
/// RetryFailedPayoutBatchCommand-equivalent calls on the same SettlementFailed batch must result
/// in exactly one real gateway send, not two. Before this fix, ManualRetryAsync read the batch,
/// checked its preconditions, and called the gateway's SendAsync before any SaveChangesAsync —
/// two concurrent callers could both pass every check and both send a real transfer. Verified
/// empirically this session: against the original code this test's gateway.SendCallCount was 2.
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class RetryFailedPayoutBatchConcurrencySqlServerTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 12, 4, 3, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TwoConcurrentManualRetries_OnTheSameBatch_SendExactlyOnce()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var (batchId, operatorUserId) = await SeedSettlementFailedBatchWithBankAccountAsync(database);
        var gateway = new CountingPayoutTransferGateway(PayoutTransferOutcome.Succeeded);

        await using var firstContext = database.CreateDbContext();
        await using var secondContext = database.CreateDbContext();
        var firstBatch = await firstContext.PayoutBatches.SingleAsync(b => b.Id == batchId);
        var secondBatch = await secondContext.PayoutBatches.SingleAsync(b => b.Id == batchId);

        var firstProcessor = new DailyPayoutRetrySweepProcessor(
            firstContext, gateway, new FixedClock(NowUtc), new DailyPayoutEligibilityReader(firstContext));
        var secondProcessor = new DailyPayoutRetrySweepProcessor(
            secondContext, gateway, new FixedClock(NowUtc.AddSeconds(1)), new DailyPayoutEligibilityReader(secondContext));

        // Both read the SettlementFailed batch and run every precondition/PD-7a-lookup check
        // before either claims it — exactly what two concurrent HTTP requests would do.
        var firstOutcome = await firstProcessor.ManualRetryAsync(firstBatch, NowUtc, CancellationToken.None);
        var secondOutcome = await secondProcessor.ManualRetryAsync(secondBatch, NowUtc.AddSeconds(1), CancellationToken.None);

        gateway.SendCallCount.Should().Be(1, "only the winner of the claim race may ever call the gateway");
        new[] { firstOutcome, secondOutcome }.Should().Contain(ManualRetryOutcome.Settled)
            .And.Contain(ManualRetryOutcome.RefusedConcurrentModification);
    }

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private sealed class CountingPayoutTransferGateway(PayoutTransferOutcome outcome) : IPayoutTransferGateway
    {
        private int _sendCallCount;

        public int SendCallCount => _sendCallCount;

        public Task<PayoutTransferResult> SendAsync(
            string gatewayReference, long tourOperatorUserId, decimal amount, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _sendCallCount);
            return Task.FromResult(new PayoutTransferResult(outcome, gatewayReference));
        }

        public Task<PayoutTransferResult> LookupAsync(string gatewayReference, CancellationToken cancellationToken) =>
            Task.FromResult(new PayoutTransferResult(PayoutTransferOutcome.Timeout, gatewayReference, "No prior send recorded."));
    }

    private static async Task<(long BatchId, long OperatorUserId)> SeedSettlementFailedBatchWithBankAccountAsync(
        SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var operatorUser = new User
        {
            Role = UserRole.TourOperator,
            Email = $"op-{suffix}@tripmate.test",
            FullName = "Operator",
            Status = AccountStatus.Active,
            CreatedAtUtc = NowUtc,
            UpdatedAtUtc = NowUtc,
        };
        context.Users.Add(operatorUser);
        await context.SaveChangesAsync();

        context.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = operatorUser.Id,
            User = operatorUser,
            CompanyName = "Payout Test Co",
            TaxCode = $"TAX-{suffix}",
            BusinessLicenseNo = $"LIC-{suffix}",
            ApprovalStatus = OperatorApprovalStatus.Approved,
            CommissionRate = 10m,
            BankName = "Test Bank",
            AccountHolderName = "Operator Holder",
            AccountNumberMasked = "****1234",
            AccountNumberProtected = "protected-test-value",
        });
        await context.SaveChangesAsync();

        var batch = PayoutBatch.Create(DateOnly.FromDateTime(NowUtc.Date), operatorUser.Id, NowUtc);
        context.PayoutBatches.Add(batch);
        batch.MarkProcessing(NowUtc);
        batch.MarkFailed(NowUtc);
        await context.SaveChangesAsync();

        return (batch.Id, operatorUser.Id);
    }
}