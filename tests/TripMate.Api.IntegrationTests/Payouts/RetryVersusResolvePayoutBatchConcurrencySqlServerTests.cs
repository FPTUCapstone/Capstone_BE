using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Payouts.DailySettlement;
using TripMate.Application.Features.Payouts.DailySettlement.Admin;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Payouts;

/// <summary>
/// QA-P0-TM82-TM106-TM110 (plan Task D4, spec §3 acceptance criterion 5, TM-110 finding D-01): a
/// RetryFailedPayoutBatchCommand racing a MarkPayoutBatchResolvedCommand on the same batch must
/// produce one winner and one clean failure — never a silent overwrite of the other's outcome.
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class RetryVersusResolvePayoutBatchConcurrencySqlServerTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 12, 4, 4, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ResolveWinsClaimFirst_ConcurrentRetryIsRefused_AndNeverCallsTheGateway()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var (batchId, adminUserId) = await SeedSettlementFailedBatchWithBankAccountAsync(database);
        var gateway = new CountingPayoutTransferGateway(PayoutTransferOutcome.Succeeded);

        await using var retryContext = database.CreateDbContext();
        await using var resolveContext = database.CreateDbContext();
        var batchForRetry = await retryContext.PayoutBatches.Include(b => b.Settlements)
            .SingleAsync(b => b.Id == batchId);
        var batchForResolve = await resolveContext.PayoutBatches
            .SingleAsync(b => b.Id == batchId);

        // Resolve claims and commits first (no gateway involved — MarkResolved only flips Status).
        var resolveHandler = new MarkPayoutBatchResolvedCommandHandler(
            resolveContext, new FixedCurrentUser(adminUserId), new FixedClock(NowUtc));
        var resolveResult = await resolveHandler.Handle(
            new MarkPayoutBatchResolvedCommand(batchId, "Resolved before the race's Retry request landed."),
            CancellationToken.None);
        resolveResult.IsSuccess.Should().BeTrue();

        // Retry read the batch before Resolve committed — its own claim-save must now lose.
        var retryProcessor = new DailyPayoutRetrySweepProcessor(
            retryContext, gateway, new FixedClock(NowUtc.AddSeconds(1)), new DailyPayoutEligibilityReader(retryContext));
        var retryHandler = new RetryFailedPayoutBatchCommandHandler(
            retryContext, new FixedCurrentUser(adminUserId), new FixedClock(NowUtc.AddSeconds(1)), retryProcessor);
        var retryResult = await retryHandler.Handle(new RetryFailedPayoutBatchCommand(batchId), CancellationToken.None);

        retryResult.IsFailure.Should().BeTrue("the batch was already claimed by the concurrent Resolve");
        retryResult.ErrorCode.Should().Be(DailyPayoutErrorCodes.NotFailed);
        gateway.SendCallCount.Should().Be(0, "a refused Retry must never reach the gateway");

        await using var verification = database.CreateDbContext();
        (await verification.PayoutBatches.AsNoTracking().SingleAsync(b => b.Id == batchId)).Status
            .Should().Be(PayoutSettlementStatus.Resolved, "the winning Resolve's outcome must survive untouched");
    }

    private sealed class FixedCurrentUser(long userId) : ICurrentUserService
    {
        public long? UserId { get; } = userId;
        public string? Role { get; } = nameof(UserRole.Administrator);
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

    private static async Task<(long BatchId, long AdminUserId)> SeedSettlementFailedBatchWithBankAccountAsync(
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
        var adminUser = new User
        {
            Role = UserRole.Administrator,
            Email = $"admin-{suffix}@tripmate.test",
            FullName = "Administrator",
            Status = AccountStatus.Active,
            CreatedAtUtc = NowUtc,
            UpdatedAtUtc = NowUtc,
        };
        context.Users.AddRange(operatorUser, adminUser);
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

        return (batch.Id, adminUser.Id);
    }
}