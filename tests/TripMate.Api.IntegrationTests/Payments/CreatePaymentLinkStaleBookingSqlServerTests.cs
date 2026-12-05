using System.Data.Common;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.Features.Traveler.Payments.Create;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Payments;

/// <summary>
/// QA-P2-TM74-payment (spec §2, plan Task 2, TM-74 finding P1-TM74-3): creating/reusing a
/// payment link must never issue a fresh link for a booking that a concurrent webhook has
/// already confirmed to Paid. Before the fix, ClaimPaymentTransactionAsync trusted the in-memory
/// Booking that ResolveGatewayAsync read outside the transaction, never re-querying it inside —
/// a confirmation committed in the gap was invisible to the create-link path.
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class CreatePaymentLinkStaleBookingSqlServerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 3, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task CreateLink_RacingAWebhookConfirmation_NeverIssuesALinkForTheNowPaidBooking()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedPlatformCollectedBookingAsync(database);

        // Reproduces the actual gap the audit described: CreateOrReusePaymentLinkCommandHandler
        // reads the booking once in ResolveGatewayAsync (sees PendingPayment, outside any
        // transaction), and only afterwards opens its claim transaction. A webhook confirmation
        // that fully commits in exactly that window is invisible to a handler that never
        // re-reads. This interceptor pauses the create call right after that first read so the
        // confirmation can commit in the gap, then releases it to continue.
        var gate = new PauseAfterFirstReadGate();

        var createTask = Task.Run(async () =>
        {
            await using var createContext = database.CreateDbContext(gate);
            var handler = new CreateOrReusePaymentLinkCommandHandler(
                createContext, new FixedCurrentUser(seed.TravelerUserId), new FixedClock(Now),
                new RecordingPaymentGateway(), new FakePaymentCredentialProtector(),
                new ThrowingOperatorPaymentGatewayFactory(), new PaymentOptions(),
                NullLogger<CreateOrReusePaymentLinkCommandHandler>.Instance);
            return await handler.Handle(
                new CreateOrReusePaymentLinkCommand(seed.BookingId), CancellationToken.None);
        });

        await gate.FirstReadDone.WaitAsync(TimeSpan.FromSeconds(15));
        await using (var confirmContext = database.CreateDbContext())
        {
            var processor = new PaymentCompletionProcessor(confirmContext, new FixedClock(Now));
            var confirmResult = await processor.CompleteAsync(
                transactionId: seed.ExistingTransactionId, orderCode: null,
                outcome: PaymentTransactionStatus.Success, gatewayRef: "GW-REF",
                rawResponse: "{}", verifiedAmount: null, verifiedCurrency: null,
                cancellationToken: CancellationToken.None);
            confirmResult.IsSuccess.Should().BeTrue("the webhook confirmation itself must succeed");
        }
        gate.ReleaseCreate();

        var createResult = await createTask;

        // The booking is Confirmed/Paid (committed above, before the create-link call ever
        // started) — a create-link call must refuse once that is already true, not reuse or
        // mint a transaction for a booking that has already been settled.
        createResult.IsFailure.Should().BeTrue(
            $"a payment link must never be issued once the booking is already Confirmed/Paid " +
            $"(success={createResult.IsSuccess}, code={createResult.ErrorCode}, " +
            $"paymentId={(createResult.IsSuccess ? createResult.Value.PaymentId.ToString() : "n/a")})");
        createResult.ErrorCode.Should().Be(PaymentErrorCodes.PaymentBookingNotEligible);

        await using var verification = database.CreateDbContext();
        var transactions = await verification.PaymentTransactions
            .Where(t => t.BookingId == seed.BookingId).ToListAsync();
        transactions.Should().HaveCount(1, "no second payment transaction may be minted for an already-settled booking");
        transactions[0].Status.Should().Be(PaymentTransactionStatus.Success);
    }

    /// <summary>Pauses the very first SELECT the create-link call issues (ResolveGatewayAsync's
    /// booking read) and signals <see cref="FirstReadDone"/> once it has run — the caller then
    /// commits the confirming webhook in that window before calling <see cref="ReleaseCreate"/>.
    /// Only that first command is gated; everything after it proceeds normally.</summary>
    private sealed class PauseAfterFirstReadGate : DbCommandInterceptor
    {
        private readonly TaskCompletionSource<bool> _firstReadDone =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _gated;

        public Task FirstReadDone => _firstReadDone.Task;

        public void ReleaseCreate() => _release.TrySetResult(true);

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (!_gated)
            {
                _gated = true;
                _firstReadDone.TrySetResult(true);
                await _release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }

            return result;
        }
    }

    private sealed class FixedCurrentUser(long userId) : ICurrentUserService
    {
        public long? UserId { get; } = userId;
        public string? Role { get; } = nameof(UserRole.Traveler);
    }

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private sealed class FakePaymentCredentialProtector : IPaymentCredentialProtector
    {
        public string Protect(string raw) => $"ref:{raw}";
        public string Unprotect(string token) => token;
    }

    private sealed class ThrowingOperatorPaymentGatewayFactory : IOperatorPaymentGatewayFactory
    {
        public IPaymentGateway Create(OperatorChannelSnapshot snapshot) =>
            throw new InvalidOperationException("PlatformCollectedLegacy booking should not resolve an operator gateway.");
    }

    private sealed class RecordingPaymentGateway : IPaymentGateway
    {
        public PaymentGateway Gateway => PaymentGateway.PayOS;

        public Task<PaymentLinkResult> CreatePaymentLinkAsync(
            PaymentLinkRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new PaymentLinkResult(
                PaymentLinkId: $"LINK-{request.OrderCode}",
                CheckoutUrl: $"https://pay.payos.vn/web/{request.OrderCode}",
                ExpiresAtUtc: request.ExpiresAtUtc));
    }

    private sealed record SeedResult(long TravelerUserId, long BookingId, long ExistingTransactionId);

    private static async Task<SeedResult> SeedPlatformCollectedBookingAsync(SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var traveler = new User
        {
            Role = UserRole.Traveler,
            Email = $"traveler-{suffix}@tripmate.test",
            FullName = "Traveler",
            Status = AccountStatus.Active,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        };
        var operatorUser = new User
        {
            Role = UserRole.TourOperator,
            Email = $"op-{suffix}@tripmate.test",
            FullName = "Operator",
            Status = AccountStatus.Active,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        };
        context.Users.AddRange(traveler, operatorUser);
        await context.SaveChangesAsync();

        context.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = operatorUser.Id,
            CompanyName = "SQL Tours",
            TaxCode = $"TX-{suffix}",
            BusinessLicenseNo = $"BL-{suffix}",
            ApprovalStatus = OperatorApprovalStatus.Approved,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        });

        var category = PoiCategory.Create("Heritage Site", null);
        context.PoiCategories.Add(category);
        var poi = PointOfInterest.Create(category, "Ancient Town", 15.88m, 108.33m, operatorUser.Id, Now);
        context.PointsOfInterest.Add(poi);

        var destination = (Destination)Activator.CreateInstance(typeof(Destination), nonPublic: true)!;
        typeof(Destination).GetProperty(nameof(Destination.Name))!.SetValue(destination, "Hoi An");
        context.Destinations.Add(destination);

        var policy = CancellationPolicyTemplate.Create("Standard", null, Now,
            [CancellationPolicyTemplateRule.Create(30, 0), CancellationPolicyTemplateRule.Create(0, 100)]);
        context.CancellationPolicyTemplates.Add(policy);
        await context.SaveChangesAsync();

        var tour = Tour.CreateDraft(
            operatorUser.Id, categoryId: null, $"SQL Stale Booking Tour {suffix}",
            "Tour used to test create-link racing a confirmation.", 1_500_000m, durationDays: 1,
            destinationIds: [destination.Id], destinationSummary: "Hoi An", policy,
            [TourItineraryItem.Create(1, 1, poi.Id, new TimeOnly(8, 0), 120, null)],
            [TourSchedule.Create(Now.AddDays(10), Now.AddDays(10).AddHours(8), "Gate", 10, Now, adultPrice: 1_500_000m)],
            Now);
        context.Tours.Add(tour);
        tour.SubmitForReview(Now);
        tour.Approve(operatorUser.Id, Now);
        await context.SaveChangesAsync();

        var schedule = await context.TourSchedules.SingleAsync(s => s.TourId == tour.Id);

        var participant = BookingParticipant.Create("Traveler", ParticipantType.Adult, null, null, null, null, null);
        var booking = Booking.Create(
            bookingCode: $"BK-{Now:yyyyMMdd}-{suffix}",
            travelerUserId: traveler.Id, tourScheduleId: schedule.Id, voucherId: null,
            unitPrice: 1_500_000m, discountAmount: 0m, totalAmount: 1_500_000m,
            participants: [participant], bookedAtUtc: Now, paymentExpiresAtUtc: Now.AddMinutes(20));
        context.Bookings.Add(booking);
        await context.SaveChangesAsync();

        var transaction = PaymentTransaction.Create(
            booking.Id, PaymentGateway.PayOS, 1_500_000m, orderCode: 987654321L,
            createdAtUtc: Now, expiresAtUtc: Now.AddMinutes(20),
            checkoutUrl: "https://pay.payos.vn/web/existing", paymentLinkId: "existing-link");
        context.PaymentTransactions.Add(transaction);
        await context.SaveChangesAsync();

        return new SeedResult(traveler.Id, booking.Id, transaction.Id);
    }
}