using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

/// <summary>TM-231 plan B8 (spec SB-14): Vietnamese in-app text and audit data for the new statuses, without PII.</summary>
public sealed class ProviderRequestEventsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-03T04:00:00Z");
    private const string ContactName = "Nguyễn Văn An";
    private const string ContactPhone = "0905123456";
    private const string ContactEmail = "an@example.test";

    [Fact]
    public async Task Awaiting_payment_tells_the_traveler_how_much_to_pay_and_by_when_in_Vietnam_time()
    {
        await using var db = NewDatabase();
        var booking = Accepted(CommercialService.PaymentPolicyDeposit, 30, 333_333m);

        ProviderRequestEvents.Record(db, booking, 30, ServiceBooking.PendingConfirmation, Now);
        await db.SaveChangesAsync();

        var notification = await db.Notifications.SingleAsync();
        notification.Title.Should().Be("Yêu cầu đã được chấp nhận - chờ thanh toán · SR-77");
        // Deadline = accept + 24h = 11:00 on 04/12/2026 in Vietnam.
        notification.Body.Should().Be(
            "Đối tác đã chấp nhận yêu cầu. Vui lòng đặt cọc 99.999 VND trước 11:00 04/12/2026 (giờ Việt Nam).");
        AssertNoPii(notification.Body!);
    }

    [Fact]
    public async Task Full_prepayment_asks_for_the_whole_amount()
    {
        await using var db = NewDatabase();
        var booking = Accepted(CommercialService.PaymentPolicyFull, null, 1_250_000m);

        ProviderRequestEvents.Record(db, booking, 30, ServiceBooking.PendingConfirmation, Now);
        await db.SaveChangesAsync();

        (await db.Notifications.SingleAsync()).Body.Should().Be(
            "Đối tác đã chấp nhận yêu cầu. Vui lòng thanh toán 1.250.000 VND trước 11:00 04/12/2026 (giờ Việt Nam).");
    }

    [Fact]
    public async Task Payment_expired_explains_that_the_request_lapsed()
    {
        await using var db = NewDatabase();
        var booking = Accepted(CommercialService.PaymentPolicyFull, null, 500_000m);
        booking.TryExpirePayment(Now.AddHours(24)).Should().BeTrue();

        ProviderRequestEvents.Record(db, booking, null, ServiceBooking.AwaitingPayment, Now.AddHours(24));
        await db.SaveChangesAsync();

        var notification = await db.Notifications.SingleAsync();
        notification.Title.Should().Be("Yêu cầu đã hết hạn thanh toán · SR-77");
        notification.Body.Should().Be(
            "Yêu cầu đặt dịch vụ của bạn đã hết hạn vì chưa được thanh toán trước hạn. Bạn có thể gửi yêu cầu mới.");
        AssertNoPii(notification.Body!);
    }

    [Fact]
    public async Task Audit_records_the_payment_snapshot_without_contact_details()
    {
        await using var db = NewDatabase();
        var booking = Accepted(CommercialService.PaymentPolicyDeposit, 30, 333_333m);

        ProviderRequestEvents.Record(db, booking, 30, ServiceBooking.PendingConfirmation, Now);
        await db.SaveChangesAsync();

        var audit = await db.AuditLogs.SingleAsync();
        audit.AfterData.Should().Contain("\"Status\":\"AwaitingPayment\"")
            .And.Contain("\"PaymentPolicy\":\"Deposit\"")
            .And.Contain("\"AmountDueOnline\":99999")
            .And.Contain("\"PaymentDeadlineUtc\":\"2026-12-04T04:00:00+00:00\"");
        AssertNoPii(audit.AfterData!);
    }

    [Fact]
    // Every booking notice names its code in the title, so a traveler with several bookings knows which one changed (UAT R27).
    public async Task Completed_keeps_its_text_and_an_unknown_status_never_claims_completion()
    {
        await using var db = NewDatabase();
        var booking = Accepted(CommercialService.PaymentPolicyPayAtVenue, null, 500_000m);
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.TryDefaultComplete(booking.AutoCompleteAtUtc).Should().BeTrue();
        ProviderRequestEvents.Record(db, booking, null, ServiceBooking.Confirmed, booking.AutoCompleteAtUtc);
        typeof(ServiceBooking).GetProperty(nameof(ServiceBooking.Status))!.SetValue(booking, "Pending");
        ProviderRequestEvents.Record(db, booking, null, ServiceBooking.Confirmed, booking.AutoCompleteAtUtc);
        await db.SaveChangesAsync();

        var bodies = await db.Notifications.OrderBy(item => item.Id).Select(item => item.Body).ToListAsync();
        bodies[0].Should().Be("Dịch vụ bạn đặt được ghi nhận là đã hoàn thành.");
        bodies[1].Should().Be("Yêu cầu đặt dịch vụ của bạn đã được cập nhật.");
    }

    [Fact]
    public async Task A_full_length_rejection_reason_is_kept_and_the_code_is_in_the_title()
    {
        await using var db = NewDatabase();
        var booking = ServiceBooking.CreatePendingRequest(10, 20, Now.AddDays(5), null, 1, 100_000m, Now);
        booking.Id = 77;
        booking.TryDecide(ServiceBooking.Rejected, new string('R', ServiceBooking.RejectionReasonMaxLength), 30, Now).Should().BeTrue();

        ProviderRequestEvents.Record(db, booking, 30, ServiceBooking.PendingConfirmation, Now);
        await db.SaveChangesAsync();

        var notification = await db.Notifications.SingleAsync();
        notification.Body.Should().Be(new string('R', ServiceBooking.RejectionReasonMaxLength), "the reason is never cut");
        notification.Title.Should().Be("Yêu cầu đặt dịch vụ bị từ chối · SR-77");
    }

    private static ServiceBooking Accepted(string policy, int? percent, decimal total)
    {
        var booking = ServiceBooking.CreatePendingRequest(10, 20, Now.AddDays(5), null, 1, total, Now,
            paymentPolicy: policy, depositPercent: percent);
        booking.Id = 77;
        booking.SetSubmission(Guid.NewGuid(), new string('a', 64), ContactName, ContactPhone, ContactEmail);
        booking.TryAccept(30, Now).Should().BeTrue();
        return booking;
    }

    private static void AssertNoPii(string text) =>
        text.Should().NotContain(ContactName).And.NotContain(ContactPhone).And.NotContain(ContactEmail);

    private static ApplicationDbContext NewDatabase() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}