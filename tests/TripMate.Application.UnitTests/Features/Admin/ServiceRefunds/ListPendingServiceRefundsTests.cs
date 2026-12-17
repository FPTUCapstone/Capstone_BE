using FluentAssertions;

using Moq;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Admin.ServiceRefunds;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Admin.ServiceRefunds;

/// <summary>TM-231 plan D4 (spec §12.4 D5): Staff see the service-booking refunds providers still owe.</summary>
public sealed class ListPendingServiceRefundsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-20T04:00:00Z");
    private static readonly DateTimeOffset Submitted = DateTimeOffset.Parse("2026-12-01T03:00:00Z");

    [Fact]
    public async Task Staff_see_pending_refunds_oldest_first_without_traveler_details()
    {
        var (context, handler) = await CreateAsync(UserRole.Staff);

        var result = await handler.Handle(new ListPendingServiceRefunds(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.TotalCount.Should().Be(3);
        result.Value.Items.Select(item => item.BookingId).Should().Equal(
            context.Old.Id, context.Duplicate.Id, context.Recent.Id);
        var oldest = result.Value.Items[0];
        oldest.ProviderName.Should().Be("Hoi An Stay");
        oldest.RefundAmount.Should().Be(1_000_000m);
        oldest.CancelledBy.Should().Be(ServiceBooking.CancelledByProvider);
        oldest.DaysPending.Should().Be(10);
        oldest.GetType().GetProperties().Select(property => property.Name)
            .Should().NotContain(name => name.Contains("Traveler") || name.Contains("Contact") || name.Contains("Email"));
    }

    [Fact]
    public async Task OlderThanDays_keeps_only_refunds_waiting_at_least_that_long()
    {
        var (context, handler) = await CreateAsync(UserRole.Staff);

        var result = await handler.Handle(new ListPendingServiceRefunds(OlderThanDays: 3), default);

        result.Value.Items.Select(item => item.BookingId).Should().Equal(context.Old.Id, context.Duplicate.Id);
    }

    [Fact]
    public async Task A_duplicate_payment_is_pending_since_that_payment_not_since_the_first_one()
    {
        var (context, handler) = await CreateAsync(UserRole.Staff);

        var result = await handler.Handle(new ListPendingServiceRefunds(), default);

        var duplicate = result.Value.Items.Single(item => item.BookingId == context.Duplicate.Id);
        duplicate.PendingSinceUtc.Should().Be(Now.AddDays(-5));
        duplicate.DaysPending.Should().Be(5);
        duplicate.Status.Should().Be(ServiceBooking.Confirmed);
    }

    [Fact]
    public async Task Completed_or_absent_refunds_are_not_listed()
    {
        var (context, handler) = await CreateAsync(UserRole.Staff);

        var result = await handler.Handle(new ListPendingServiceRefunds(), default);

        result.Value.Items.Select(item => item.BookingId).Should().NotContain(context.Settled.Id)
            .And.NotContain(context.NoRefund.Id);
    }

    [Theory]
    [InlineData(UserRole.Traveler)]
    [InlineData(UserRole.ServiceProvider)]
    [InlineData(UserRole.Administrator)]
    public async Task Only_staff_can_list(UserRole role)
    {
        var (_, handler) = await CreateAsync(role);

        var result = await handler.Handle(new ListPendingServiceRefunds(), default);

        result.ErrorCode.Should().Be(ProviderRequestErrors.Forbidden);
    }

    [Theory]
    [InlineData(-1, 1, 20)]
    [InlineData(366, 1, 20)]
    [InlineData(0, 0, 20)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 1, 101)]
    public async Task Filters_are_bounded(int olderThanDays, int page, int pageSize)
    {
        var (_, handler) = await CreateAsync(UserRole.Staff);

        var result = await handler.Handle(new ListPendingServiceRefunds(olderThanDays, page, pageSize), default);

        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidInput);
    }

    [Fact]
    public async Task Paging_returns_the_requested_slice_and_the_total()
    {
        var (context, handler) = await CreateAsync(UserRole.Staff);

        var result = await handler.Handle(new ListPendingServiceRefunds(null, 2, 2), default);

        result.Value.TotalCount.Should().Be(3);
        result.Value.Items.Select(item => item.BookingId).Should().Equal(context.Recent.Id);
    }

    private sealed record Seed(ServiceBooking Old, ServiceBooking Recent, ServiceBooking Duplicate,
        ServiceBooking Settled, ServiceBooking NoRefund);

    private static async Task<(Seed seed, ListPendingServiceRefundsHandler handler)> CreateAsync(UserRole actorRole)
    {
        var context = TestDbContext.Create();
        var staff = new User { Id = 1, FullName = "Actor", Email = "a@test.com", PasswordHash = "x", Role = actorRole, Status = AccountStatus.Active };
        var providerUser = new User { Id = 100, FullName = "Provider", Email = "p@test.com", PasswordHash = "x", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
        context.Users.AddRange(staff, providerUser);
        var provider = ServiceProvider.Create("Hoi An Stay", CommercialService.CategoryHotel, "Active", "p@test.com", "0900000001");
        provider.AssignAccount(providerUser);
        context.ServiceProviders.Add(provider);
        var service = CommercialService.Create(provider, CommercialService.CategoryHotel, "Deluxe", 1_000_000m,
            CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Submitted);
        context.CommercialServices.Add(service);
        await context.SaveChangesAsync();

        ServiceBooking Paid(long traveler)
        {
            var booking = ServiceBooking.CreatePendingRequest(traveler, service.Id, Submitted.AddDays(30), Submitted.AddDays(31), 1,
                1_000_000m, Submitted, paymentPolicy: CommercialService.PaymentPolicyFull);
            booking.TryAccept(100, Submitted.AddHours(1)).Should().BeTrue();
            booking.ApplyVerifiedPayment(1_000_000m, Submitted.AddHours(2), false, Submitted.AddHours(2));
            return booking;
        }

        ServicePaymentAttempt SuccessfulAttempt(ServiceBooking booking, DateTimeOffset paidAt)
        {
            var attempt = ServicePaymentAttempt.Create(booking.Id, PaymentGateway.PayOS, 1_000_000, 1, 1, "checksum-ref",
                paidAt.AddMinutes(-5), paidAt.AddMinutes(10));
            attempt.AttachLink($"link-{booking.Id}-{paidAt.Ticks}", null, paidAt.AddMinutes(-4));
            attempt.Complete($"ref-{booking.Id}-{paidAt.Ticks}", paidAt);
            return attempt;
        }

        var old = Paid(501);
        old.TryCancelByProvider("Hết phòng", Now.AddDays(-10)).Should().BeTrue();
        var recent = Paid(502);
        recent.TryCancelByProvider("Hết phòng", Now.AddDays(-1)).Should().BeTrue();
        var duplicate = Paid(503);
        duplicate.ApplyVerifiedPayment(1_000_000m, Now.AddDays(-5), false, Now.AddDays(-5));
        var settled = Paid(504);
        settled.TryCancelByProvider("Hết phòng", Now.AddDays(-20)).Should().BeTrue();
        settled.TryConfirmRefund("FT-1", Now.AddDays(-19)).Should().BeTrue();
        settled.ReviewRefund("received", Now).Should().BeTrue();
        var noRefund = Paid(505);
        context.ServiceBookings.AddRange(old, recent, duplicate, settled, noRefund);
        await context.SaveChangesAsync();
        context.ServicePaymentAttempts.AddRange(
            SuccessfulAttempt(old, Submitted.AddHours(2)),
            SuccessfulAttempt(duplicate, Submitted.AddHours(2)),
            SuccessfulAttempt(duplicate, Now.AddDays(-5)));
        await context.SaveChangesAsync();

        var current = new Mock<ICurrentUserService>();
        current.SetupGet(item => item.UserId).Returns(1);
        current.SetupGet(item => item.Role).Returns(actorRole.ToString());
        var clock = new Mock<IDateTimeProvider>();
        clock.SetupGet(item => item.UtcNow).Returns(Now);
        return (new Seed(old, recent, duplicate, settled, noRefund), new ListPendingServiceRefundsHandler(context, current.Object, clock.Object));
    }
}