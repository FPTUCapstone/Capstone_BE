using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Payments;

/// <summary>TM-231 plan C7: the lifecycle job ends an unpaid AwaitingPayment booking at its deadline (spec §4, C12).</summary>
public sealed class ServicePaymentExpiryTests
{
    private static readonly DateTimeOffset Submitted = DateTimeOffset.Parse("2026-12-09T01:00:00Z");
    private static readonly DateTimeOffset Accepted = Submitted.AddHours(1);
    private static readonly DateTimeOffset Deadline = Accepted.AddHours(24);

    [Fact]
    public async Task AtTheDeadline_TheBookingExpires_AndItsOpenLinkIsClosed()
    {
        await using var fixture = await Fixture.Create(attachLink: true);

        var processed = await fixture.RunAsync(Deadline);

        processed.Should().Be(1);
        var booking = await fixture.BookingAsync();
        booking.Status.Should().Be(ServiceBooking.PaymentExpired);
        (await fixture.AttemptAsync()).Status.Should().Be(ServicePaymentAttempt.Expired);
        var notice = (await fixture.Database.Notifications.AsNoTracking().ToListAsync()).Should().ContainSingle().Which;
        notice.UserId.Should().Be(10);
        notice.Body.Should().Contain("chưa được thanh toán trước hạn");
    }

    [Fact]
    public async Task ACreatingAttempt_IsCancelled_WhenTheBookingExpires()
    {
        await using var fixture = await Fixture.Create(attachLink: false);

        await fixture.RunAsync(Deadline.AddMinutes(1));

        (await fixture.AttemptAsync()).Status.Should().Be(ServicePaymentAttempt.Cancelled);
    }

    [Fact]
    public async Task BeforeTheDeadline_NothingChanges()
    {
        await using var fixture = await Fixture.Create(attachLink: true);

        (await fixture.RunAsync(Deadline.AddSeconds(-1))).Should().Be(0);

        (await fixture.BookingAsync()).Status.Should().Be(ServiceBooking.AwaitingPayment);
        (await fixture.AttemptAsync()).Status.Should().Be(ServicePaymentAttempt.Pending);
    }

    [Fact]
    public async Task ARerun_ExpiresOnce_WithOneNotice()
    {
        await using var fixture = await Fixture.Create(attachLink: true);

        await fixture.RunAsync(Deadline);
        (await fixture.RunAsync(Deadline.AddMinutes(5))).Should().Be(0);

        (await fixture.Database.Notifications.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task APaidBooking_IsNotTouched_AtTheDeadline()
    {
        await using var fixture = await Fixture.Create(attachLink: true, paid: true);

        (await fixture.RunAsync(Deadline)).Should().Be(0);

        (await fixture.BookingAsync()).Status.Should().Be(ServiceBooking.Confirmed);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public TestDbContext Database { get; } = TestDbContext.Create();
        private long _bookingId;
        private long _attemptId;

        public static async Task<Fixture> Create(bool attachLink, bool paid = false)
        {
            var fixture = new Fixture();
            var db = fixture.Database;
            var providerUser = new User { FullName = "Provider", Email = "p@example.test", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
            db.Users.AddRange(providerUser,
                new User { Id = 10, FullName = "Traveler", Email = "t@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active });
            await db.SaveChangesAsync();
            var provider = ServiceProvider.Create("Da Nang Ride", CommercialService.CategoryVehicle, ServiceProvider.StatusActive);
            provider.AssignAccount(providerUser);
            db.ServiceProviders.Add(provider);
            var vehicle = CommercialService.Create(provider, CommercialService.CategoryVehicle, "Honda Vision", 200_000m,
                CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Submitted);
            vehicle.SetPaymentPolicy(CommercialService.PaymentPolicyFull, null, Submitted);
            db.CommercialServices.Add(vehicle);
            await db.SaveChangesAsync();
            var booking = ServiceBooking.CreatePendingRequest(10, vehicle.Id, Submitted.AddDays(5), null, 1, 200_000m, Submitted,
                paymentPolicy: CommercialService.PaymentPolicyFull, depositPercent: null);
            booking.SetSubmission(Guid.NewGuid(), new string('a', 64), "Traveler", "0905123456", "t@example.test");
            booking.TryAccept(providerUser.Id, Accepted).Should().BeTrue();
            db.ServiceBookings.Add(booking);
            await db.SaveChangesAsync();
            var attempt = ServicePaymentAttempt.Create(booking.Id, PaymentGateway.PayOS, 200_000, 1, 1, "ref:checksum",
                Accepted, Accepted.AddMinutes(15));
            if (attachLink) attempt.AttachLink("link-1", "https://pay.example", Accepted);
            if (paid)
            {
                attempt.Complete("ref-1", Accepted.AddMinutes(5));
                booking.ApplyVerifiedPayment(200_000, Accepted.AddMinutes(5), false, Accepted.AddMinutes(5));
            }

            db.ServicePaymentAttempts.Add(attempt);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            fixture._bookingId = booking.Id;
            fixture._attemptId = attempt.Id;
            return fixture;
        }

        public Task<int> RunAsync(DateTimeOffset now)
        {
            Database.ChangeTracker.Clear();
            return new ServiceRequestLifecycleProcessor(Database, Mock.Of<IServiceProviderRequestLock>(),
                new FakeDateTimeProvider { UtcNow = now }).ProcessAsync(default);
        }

        public Task<ServiceBooking> BookingAsync() =>
            Database.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == _bookingId);

        public Task<ServicePaymentAttempt> AttemptAsync() =>
            Database.ServicePaymentAttempts.AsNoTracking().SingleAsync(item => item.Id == _attemptId);

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}