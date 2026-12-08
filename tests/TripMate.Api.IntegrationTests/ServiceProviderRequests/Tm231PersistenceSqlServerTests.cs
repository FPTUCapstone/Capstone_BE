using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.ServiceProviderRequests;

/// <summary>TM-231 plan B4: every TM-231 column is mapped by EF Core to the migrated SQL Server schema.</summary>
public sealed class Tm231PersistenceSqlServerTests
{
    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ServiceAndBookingPaymentSnapshot_RoundTripThroughEf()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false);
        var now = DateTimeOffset.Parse("2026-12-08T03:00:00Z");

        await using (var db = database.CreateDbContext())
        {
            var service = await db.CommercialServices.SingleAsync(item => item.Id == seed.ServiceId);
            service.SetPaymentPolicy(CommercialService.PaymentPolicyDeposit, 30, now);
            db.ServiceBookings.Add(ServiceBooking.CreatePendingRequest(seed.TravelerId, seed.ServiceId,
                now.AddDays(3), null, 1, 333333m, now, paymentPolicy: CommercialService.PaymentPolicyDeposit,
                depositPercent: 30));
            await db.SaveChangesAsync();
        }

        await using (var db = database.CreateDbContext())
        {
            var service = await db.CommercialServices.AsNoTracking().SingleAsync(item => item.Id == seed.ServiceId);
            service.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyDeposit);
            service.DepositPercent.Should().Be(30);

            var booking = await db.ServiceBookings.SingleAsync();
            booking.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyDeposit);
            booking.DepositPercent.Should().Be(30);
            booking.AmountDueOnline.Should().Be(99999m);
            booking.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusUnpaid);
            booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);

            booking.TryAccept(seed.ActorId, now).Should().BeTrue();
            await db.SaveChangesAsync();
        }

        await using (var db = database.CreateDbContext())
        {
            var booking = await db.ServiceBookings.AsNoTracking().SingleAsync();
            booking.Status.Should().Be(ServiceBooking.AwaitingPayment);
            booking.PaymentDeadlineUtc.Should().Be(now.AddHours(24));
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task OffersAndPaymentAttempts_AreReadThroughEfWithEveryColumnMapped()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await database.ExecuteNonQueryAsync($"""
            INSERT INTO commercial.StayInquiries
                (poi_id, traveler_id, arrival, departure, guests, contact_name, contact, submit_key, submit_hash, created_at, status)
            SELECT poi_id, {seed.TravelerId}, '2026-12-20', '2026-12-22', 2, N'Traveler', N'traveler@example.test',
                NEWID(), REPLICATE('a', 64), '2026-12-08T03:00:00', 'Sent'
            FROM commercial.Services WHERE service_id = {seed.ServiceId};
            INSERT INTO commercial.ServiceOffers
                (stay_inquiry_id, service_id, provider_user_id, start_datetime, end_datetime, quantity, total_price,
                 note, status, expires_at, service_booking_id, created_at)
            SELECT inquiry_id, {seed.ServiceId}, {seed.ActorId}, '2026-12-20T07:00:00', '2026-12-22T05:00:00', 2, 1800000,
                N'Two deluxe rooms', 'Open', '2026-12-09T03:00:00', {seed.BookingId}, '2026-12-08T03:00:00'
            FROM commercial.StayInquiries;
            INSERT INTO payment.OperatorPaymentChannels (tour_operator_user_id, status) VALUES ({seed.ActorId}, 'Ready');
            INSERT INTO commercial.ServicePaymentAttempts
                (service_booking_id, order_code, gateway, amount_vnd, status, payment_link_id, checkout_url,
                 gateway_reference, channel_id, channel_version, checksum_key_ref, created_at, updated_at, expires_at)
            SELECT {seed.BookingId}, 7000000000000042, 'PayOS', 99999, 'Pending', 'link-1', 'https://pay.example.test/1',
                NULL, channel_id, 3, N'secret-ref', '2026-12-08T03:00:00', '2026-12-08T03:01:00', '2026-12-08T03:15:00'
            FROM payment.OperatorPaymentChannels;
            """);

        await using var db = database.CreateDbContext();
        var offer = await db.ServiceOffers.AsNoTracking().SingleAsync();
        offer.ServiceId.Should().Be(seed.ServiceId);
        offer.ProviderUserId.Should().Be(seed.ActorId);
        offer.StartAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-20T07:00:00Z"));
        offer.EndAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-22T05:00:00Z"));
        offer.Quantity.Should().Be(2);
        offer.TotalPrice.Should().Be(1800000m);
        offer.Note.Should().Be("Two deluxe rooms");
        offer.Status.Should().Be(ServiceOffer.Open);
        offer.ExpiresAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-09T03:00:00Z"));
        offer.ServiceBookingId.Should().Be(seed.BookingId);
        offer.CreatedAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-08T03:00:00Z"));
        offer.StayInquiryId.Should().BePositive();
        offer.RowVersion.Should().NotBeEmpty();

        var attempt = await db.ServicePaymentAttempts.AsNoTracking().SingleAsync();
        attempt.ServiceBookingId.Should().Be(seed.BookingId);
        attempt.OrderCode.Should().Be(7000000000000042);
        attempt.Gateway.Should().Be(PaymentGateway.PayOS);
        attempt.AmountVnd.Should().Be(99999);
        attempt.Status.Should().Be(ServicePaymentAttempt.Pending);
        attempt.PaymentLinkId.Should().Be("link-1");
        attempt.CheckoutUrl.Should().Be("https://pay.example.test/1");
        attempt.GatewayReference.Should().BeNull();
        attempt.ChannelId.Should().BePositive();
        attempt.ChannelVersion.Should().Be(3);
        attempt.ChecksumKeyRef.Should().Be("secret-ref");
        attempt.ExpiresAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-08T03:15:00Z"));
        attempt.RowVersion.Should().NotBeEmpty();
        ServicePaymentAttempt.IsServiceOrderCode(attempt.OrderCode).Should().BeTrue();
    }
}