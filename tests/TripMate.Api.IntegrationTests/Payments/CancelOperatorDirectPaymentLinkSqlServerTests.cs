using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Payments.Cancel;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Payments;

/// <summary>
/// QA-P2-TM74-payment (spec §1, plan Task 1, TM-74 finding P1-TM74-2): cancelling an
/// OperatorDirect booking's payment link must actually cancel the real PayOS link hosted on the
/// Tour Operator's own account — before the fix, the handler skipped the gateway call entirely
/// for OperatorDirect, based on a stale comment claiming it was impossible, even though
/// OperatorDirectPayOsGateway.CancelPaymentLinkAsync is fully implemented.
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class CancelOperatorDirectPaymentLinkSqlServerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 3, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Cancel_OnOperatorDirectBooking_CallsTheOperatorsOwnGateway()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedOperatorDirectBookingAsync(database);

        var recordingGateway = new RecordingPaymentGateway();
        var gatewayFactory = new RecordingOperatorPaymentGatewayFactory(recordingGateway);
        var clock = new FixedClock(Now);

        await using var context = database.CreateDbContext();
        var completionProcessor = new TripMate.Application.Features.Traveler.Payments.Common
            .PaymentCompletionProcessor(context, clock);
        var handler = new CancelPaymentLinkCommandHandler(
            context, new TestCurrentUserService(seed.TravelerUserId),
            completionProcessor, new RecordingPaymentGateway(),
            gatewayFactory, new FakePaymentCredentialProtector(),
            new PaymentOptions(), NullLogger<CancelPaymentLinkCommandHandler>.Instance);

        var result = await handler.Handle(
            new CancelPaymentLinkCommand(seed.BookingId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        gatewayFactory.CreatedSnapshot.Should().NotBeNull(
            "the operator's own channel must be resolved for an OperatorDirect booking");
        recordingGateway.CancelCallCount.Should().Be(1,
            "the real OperatorDirect PayOS link must actually be cancelled, not skipped");
    }

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => now;
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Cancel_OnOperatorDirectBooking_WhenGatewayFails_FailsClosedAndLeavesTransactionPending()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedOperatorDirectBookingAsync(database);

        var throwingGateway = new ThrowingPaymentGateway();
        var gatewayFactory = new RecordingOperatorPaymentGatewayFactory(throwingGateway);

        await using var context = database.CreateDbContext();
        var handler = new CancelPaymentLinkCommandHandler(
            context, new TestCurrentUserService(seed.TravelerUserId),
            new RecordingCompletionProcessor(), new RecordingPaymentGateway(),
            gatewayFactory, new FakePaymentCredentialProtector(),
            new PaymentOptions(), NullLogger<CancelPaymentLinkCommandHandler>.Instance);

        var result = await handler.Handle(
            new CancelPaymentLinkCommand(seed.BookingId), CancellationToken.None);

        result.IsFailure.Should().BeTrue("a broken operator gateway must fail closed, not silently cancel locally");
        result.ErrorCode.Should().Be(PaymentErrorCodes.PaymentGatewayUnavailable);

        await using var verification = database.CreateDbContext();
        var transaction = await verification.PaymentTransactions.AsNoTracking()
            .SingleAsync(t => t.BookingId == seed.BookingId);
        transaction.Status.Should().Be(PaymentTransactionStatus.Pending,
            "the local transaction must stay Pending when the gateway cancel fails");
    }

    private sealed class TestCurrentUserService(long userId) : ICurrentUserService
    {
        public long? UserId => userId;
        public string? Role => nameof(UserRole.Traveler);
    }

    private sealed class FakePaymentCredentialProtector : IPaymentCredentialProtector
    {
        public string Protect(string raw) => $"ref:{raw}";
        public string Unprotect(string token) =>
            token.StartsWith("ref:", StringComparison.Ordinal)
                ? token["ref:".Length..]
                : throw new FormatException("Not protected.");
    }

    private sealed class RecordingPaymentGateway : IPaymentGateway
    {
        public int CancelCallCount { get; private set; }

        public PaymentGateway Gateway => PaymentGateway.PayOS;

        public Task<PaymentLinkResult> CreatePaymentLinkAsync(
            PaymentLinkRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Not expected in this test.");

        public Task CancelPaymentLinkAsync(
            PaymentLinkCancellationRequest request, CancellationToken cancellationToken)
        {
            CancelCallCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingPaymentGateway : IPaymentGateway
    {
        public PaymentGateway Gateway => PaymentGateway.PayOS;

        public Task<PaymentLinkResult> CreatePaymentLinkAsync(
            PaymentLinkRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Not expected in this test.");

        public Task CancelPaymentLinkAsync(
            PaymentLinkCancellationRequest request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Simulated PayOS outage.");
    }

    private sealed class RecordingOperatorPaymentGatewayFactory(IPaymentGateway gatewayToReturn)
        : IOperatorPaymentGatewayFactory
    {
        public OperatorChannelSnapshot? CreatedSnapshot { get; private set; }

        public IPaymentGateway Create(OperatorChannelSnapshot snapshot)
        {
            CreatedSnapshot = snapshot;
            return gatewayToReturn;
        }
    }

    private sealed class RecordingCompletionProcessor : IPaymentCompletionProcessor
    {
        public Task<Result<PaymentCompletionResult>> CompleteAsync(
            long? transactionId, long? orderCode, PaymentTransactionStatus outcome,
            string? gatewayRef, string? rawResponse, decimal? verifiedAmount,
            string? verifiedCurrency, CancellationToken cancellationToken,
            DateTimeOffset? verifiedPaidAtUtc = null) =>
            throw new InvalidOperationException(
                "Not expected to run when the gateway-cancel step fails closed first.");
    }

    private sealed record SeedResult(long TravelerUserId, long BookingId);

    private static async Task<SeedResult> SeedOperatorDirectBookingAsync(SqlServerTestDatabase database)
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

        var channel = OperatorPaymentChannel.Create(operatorUser.Id, Now);
        channel.SetCredentialRefs(
            "ref:client-id", "ref:api-key", "ref:checksum-key",
            "0123456789", "Operator Holder", "VCB", Now);
        channel.MarkReady("0123456789", "Operator Holder", "VCB", "https://example.test/webhook", Now);
        context.OperatorPaymentChannels.Add(channel);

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
            operatorUser.Id, categoryId: null, $"SQL OperatorDirect Tour {suffix}",
            "Tour used to test OperatorDirect cancel.", 1_500_000m, durationDays: 1,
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
            participants: [participant], bookedAtUtc: Now, paymentExpiresAtUtc: Now.AddMinutes(15));
        booking.StampPaymentFlow(PaymentFlow.OperatorDirect);
        context.Bookings.Add(booking);
        await context.SaveChangesAsync();

        var transaction = PaymentTransaction.Create(
            booking.Id, PaymentGateway.PayOS, 1_500_000m, orderCode: 123456789L,
            createdAtUtc: Now, expiresAtUtc: Now.AddMinutes(15),
            checkoutUrl: "https://pay.payos.vn/web/mock", paymentLinkId: "operator-direct-link-1");
        context.PaymentTransactions.Add(transaction);
        await context.SaveChangesAsync();

        return new SeedResult(traveler.Id, booking.Id);
    }
}