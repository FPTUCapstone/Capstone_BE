using FluentAssertions;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Payments;

/// <summary>TM-231 plan C1: the domain of one payOS link paying a service booking (spec §12.3 C2–C4, C7, C9–C11).</summary>
public sealed class ServicePaymentAttemptTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 3, 0, 0, TimeSpan.Zero);
    private const long JavascriptMaxSafeInteger = 9_007_199_254_740_991;

    [Fact]
    public void Create_UsesTheServiceNamespace_BelowTheJavascriptSafeLimit_AndApartFromOtherCodes()
    {
        var attempts = Enumerable.Range(0, 200).Select(_ => NewAttempt()).ToArray();

        attempts.Should().OnlyContain(attempt => ServicePaymentAttempt.IsServiceOrderCode(attempt.OrderCode));
        attempts.Should().OnlyContain(attempt => attempt.OrderCode > 0 && attempt.OrderCode <= JavascriptMaxSafeInteger);
        attempts.Should().OnlyContain(attempt => !CommissionPaymentAttempt.IsCommissionOrderCode(attempt.OrderCode));
        attempts.Select(attempt => attempt.OrderCode).Distinct().Should().HaveCount(200);
        // Tour links use Unix milliseconds as order code.
        ServicePaymentAttempt.IsServiceOrderCode(Now.ToUnixTimeMilliseconds()).Should().BeFalse();
        ServicePaymentAttempt.IsServiceOrderCode(CommissionPaymentAttempt.OrderNamespace).Should().BeFalse();
    }

    [Fact]
    public void Namespace_Bounds_AreHalfOpen()
    {
        ServicePaymentAttempt.IsServiceOrderCode(ServicePaymentAttempt.OrderNamespace).Should().BeTrue();
        ServicePaymentAttempt.IsServiceOrderCode(ServicePaymentAttempt.OrderNamespace - 1).Should().BeFalse();
        ServicePaymentAttempt.IsServiceOrderCode(ServicePaymentAttempt.OrderNamespace + ServicePaymentAttempt.NamespaceSize - 1)
            .Should().BeTrue();
        ServicePaymentAttempt.IsServiceOrderCode(ServicePaymentAttempt.OrderNamespace + ServicePaymentAttempt.NamespaceSize)
            .Should().BeFalse();
    }

    [Fact]
    public void Create_SnapshotsTheChannel_AndStartsCreating()
    {
        var attempt = ServicePaymentAttempt.Create(42, PaymentGateway.PayOS, 99_999, channelId: 7, channelVersion: 3,
            checksumKeyRef: "enc:checksum", Now, Now.AddMinutes(15));

        attempt.ServiceBookingId.Should().Be(42);
        attempt.Gateway.Should().Be(PaymentGateway.PayOS);
        attempt.AmountVnd.Should().Be(99_999);
        attempt.ChannelId.Should().Be(7);
        attempt.ChannelVersion.Should().Be(3);
        attempt.ChecksumKeyRef.Should().Be("enc:checksum");
        attempt.Status.Should().Be(ServicePaymentAttempt.Creating);
        attempt.CreatedAtUtc.Should().Be(Now);
        attempt.UpdatedAtUtc.Should().Be(Now);
        attempt.ExpiresAtUtc.Should().Be(Now.AddMinutes(15));
    }

    [Fact]
    public void Create_MockGateway_NeedsNoChecksumSnapshot()
    {
        var attempt = ServicePaymentAttempt.Create(42, PaymentGateway.Mock, 50_000, 7, 1, null, Now, Now.AddMinutes(15));

        attempt.ChecksumKeyRef.Should().BeNull();
    }

    public static TheoryData<long, PaymentGateway, long, long, int, string?, int> InvalidCreations => new()
    {
        { 0, PaymentGateway.PayOS, 1000, 7, 1, "enc", 15 },                    // no booking
        { 1, PaymentGateway.PayOS, 0, 7, 1, "enc", 15 },                       // nothing to pay
        { 1, PaymentGateway.PayOS, 1000, 0, 1, "enc", 15 },                    // no channel
        { 1, PaymentGateway.PayOS, 1000, 7, 0, "enc", 15 },                    // no channel version
        { 1, PaymentGateway.PayOS, 1000, 7, 1, null, 15 },                     // PayOS needs the checksum snapshot (C4)
        { 1, PaymentGateway.PayOS, 1000, 7, 1, " ", 15 },
        { 1, PaymentGateway.PayOS, 1000, 7, 1, new string('k', 501), 15 },
        { 1, PaymentGateway.PayOS, 1000, 7, 1, "enc", 0 },                     // already expired
        { 1, PaymentGateway.VNPAY, 1000, 7, 1, "enc", 15 },                    // unsupported gateway
    };

    [Theory]
    [MemberData(nameof(InvalidCreations))]
    public void Create_RejectsInvalidInput(long bookingId, PaymentGateway gateway, long amount, long channelId,
        int channelVersion, string? checksumKeyRef, int lifetimeMinutes)
    {
        var create = () => ServicePaymentAttempt.Create(bookingId, gateway, amount, channelId, channelVersion,
            checksumKeyRef, Now, Now.AddMinutes(lifetimeMinutes));

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AttachLink_MovesCreatingToPending_Once()
    {
        var attempt = NewAttempt();

        attempt.AttachLink("link-1", "https://pay.example/1", Now.AddSeconds(5));

        attempt.Status.Should().Be(ServicePaymentAttempt.Pending);
        attempt.PaymentLinkId.Should().Be("link-1");
        attempt.CheckoutUrl.Should().Be("https://pay.example/1");
        attempt.UpdatedAtUtc.Should().Be(Now.AddSeconds(5));
        attempt.Invoking(a => a.AttachLink("link-2", null, Now)).Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void AttachLink_RejectsAnEmptyLinkId(string linkId) =>
        NewAttempt().Invoking(a => a.AttachLink(linkId, null, Now)).Should().Throw<ArgumentException>();

    [Fact]
    public void AttachLink_RejectsOversizedValues()
    {
        NewAttempt().Invoking(a => a.AttachLink(new string('l', 101), null, Now)).Should().Throw<ArgumentException>();
        NewAttempt().Invoking(a => a.AttachLink("link", new string('u', 2001), Now)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void IsReusable_OnlyForAPendingLinkBeforeItExpires()
    {
        var attempt = NewAttempt();
        attempt.IsReusable(Now).Should().BeFalse();                       // Creating has no link yet

        attempt.AttachLink("link", "https://pay.example", Now);

        attempt.IsReusable(Now.AddMinutes(14)).Should().BeTrue();
        attempt.IsReusable(Now.AddMinutes(15)).Should().BeFalse();        // expiry is exclusive
    }

    [Fact]
    public void Expire_MovesPendingToExpired_AndIsIdempotent()
    {
        var attempt = Pending();

        attempt.Expire(Now.AddMinutes(15));
        attempt.Expire(Now.AddMinutes(16));

        attempt.Status.Should().Be(ServicePaymentAttempt.Expired);
        attempt.UpdatedAtUtc.Should().Be(Now.AddMinutes(15));
    }

    [Fact]
    public void Expire_RejectsACreatingAttempt_WhichMustBeReconciledInstead() =>
        NewAttempt().Invoking(a => a.Expire(Now)).Should().Throw<InvalidOperationException>();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancel_FromCreatingOrPending_IsCancelled_AndIdempotent(bool withLink)
    {
        var attempt = withLink ? Pending() : NewAttempt();

        attempt.Cancel(Now.AddMinutes(1));
        attempt.Cancel(Now.AddMinutes(2));

        attempt.Status.Should().Be(ServicePaymentAttempt.Cancelled);
        attempt.UpdatedAtUtc.Should().Be(Now.AddMinutes(1));
    }

    [Fact]
    public void Cancel_LeavesAnExpiredAttemptExpired()
    {
        var attempt = Pending();
        attempt.Expire(Now.AddMinutes(15));

        attempt.Cancel(Now.AddMinutes(20));

        attempt.Status.Should().Be(ServicePaymentAttempt.Expired);
    }

    [Fact]
    public void Cancel_RejectsASuccessfulPayment()
    {
        var attempt = Pending();
        attempt.Complete("ref-1", Now.AddMinutes(1));

        attempt.Invoking(a => a.Cancel(Now.AddMinutes(2))).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Complete_FromPending_IsSuccess()
    {
        var attempt = Pending();

        var transitioned = attempt.Complete("ref-1", Now.AddMinutes(3));

        transitioned.Should().BeTrue();
        attempt.Status.Should().Be(ServicePaymentAttempt.Success);
        attempt.GatewayReference.Should().Be("ref-1");
        attempt.UpdatedAtUtc.Should().Be(Now.AddMinutes(3));
    }

    [Theory]
    [InlineData(ServicePaymentAttempt.Expired)]
    [InlineData(ServicePaymentAttempt.Cancelled)]
    public void Complete_AfterTheLinkWasClosedLocally_StillRecordsTheMoney(string closedAs)
    {
        // C9–C11: the remote order may be paid after we expired or cancelled it locally; the money is real.
        var attempt = Pending();
        if (closedAs == ServicePaymentAttempt.Expired) attempt.Expire(Now.AddMinutes(15));
        else attempt.Cancel(Now.AddMinutes(1));

        attempt.Complete("ref-late", Now.AddMinutes(30)).Should().BeTrue();

        attempt.Status.Should().Be(ServicePaymentAttempt.Success);
        attempt.GatewayReference.Should().Be("ref-late");
    }

    [Fact]
    public void Complete_ReplayWithTheSameReference_IsANoOp()
    {
        var attempt = Pending();
        attempt.Complete("ref-1", Now.AddMinutes(3));

        attempt.Complete("ref-1", Now.AddMinutes(9)).Should().BeFalse();

        attempt.UpdatedAtUtc.Should().Be(Now.AddMinutes(3));
    }

    [Fact]
    public void Complete_WithADifferentReferenceAfterSuccess_IsRejected()
    {
        var attempt = Pending();
        attempt.Complete("ref-1", Now.AddMinutes(3));

        attempt.Invoking(a => a.Complete("ref-2", Now.AddMinutes(4))).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Complete_OnACreatingAttempt_IsRejected() =>
        NewAttempt().Invoking(a => a.Complete("ref", Now)).Should().Throw<InvalidOperationException>();

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Complete_RejectsAnEmptyReference(string reference) =>
        Pending().Invoking(a => a.Complete(reference, Now)).Should().Throw<ArgumentException>();

    [Fact]
    public void Complete_RejectsAnOversizedReference() =>
        Pending().Invoking(a => a.Complete(new string('r', 151), Now)).Should().Throw<ArgumentException>();

    private static ServicePaymentAttempt NewAttempt() =>
        ServicePaymentAttempt.Create(42, PaymentGateway.PayOS, 99_999, 7, 3, "enc:checksum", Now, Now.AddMinutes(15));

    private static ServicePaymentAttempt Pending()
    {
        var attempt = NewAttempt();
        attempt.AttachLink("link-1", "https://pay.example/1", Now);
        return attempt;
    }
}