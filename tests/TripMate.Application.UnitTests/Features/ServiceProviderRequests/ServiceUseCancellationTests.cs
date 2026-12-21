using FluentAssertions;

using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

public class ServiceUseCancellationTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 25, 7, 0, 0, TimeSpan.Zero);

    private static ServiceBooking Confirmed(string category)
    {
        var hotel = category == CommercialService.CategoryHotel;
        var provider = ServiceProvider.Create("Owner", category, ServiceProvider.StatusActive);
        var service = CommercialService.Create(provider, category, "Service", 200_000,
            hotel ? CommercialService.PriceUnitPerNight : CommercialService.PriceUnitPerPerson,
            CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Start.AddDays(-5));
        var booking = ServiceBooking.CreatePendingRequest(1, 2, Start, hotel ? Start.AddDays(1) : Start.AddHours(2),
            1, 200_000, Start.AddDays(-2));
        booking.PlanUse(service);
        typeof(ServiceBooking).GetProperty(nameof(ServiceBooking.Service))!.SetValue(booking, service);
        booking.TryAccept(3, Start.AddDays(-2).AddHours(1)).Should().BeTrue();
        return booking;
    }

    [Theory]
    [InlineData("Hotel", "start", false)]
    [InlineData("Hotel", "start", true)]
    [InlineData("Restaurant", "seat", false)]
    public void Early_service_cannot_be_cancelled_by_either_party(string category, string action, bool received)
    {
        var booking = Confirmed(category);
        var now = Start.AddMinutes(-30);
        booking.CanCancelByTraveler(now).Should().BeTrue();
        booking.CanCancelByProvider().Should().BeTrue();
        var use = booking.ReadUse()!;
        booking.ApplyUse("provider", 3, now, action, "Đã phục vụ", received || action == "start" ? use.Security + use.Balance : 0)
            .Should().BeTrue();
        if (received) booking.ApplyUse("traveler", 1, now, "receive", null, 0).Should().BeTrue();
        var original = booking.FulfilmentJson;
        booking.CanCancelByTraveler(now).Should().BeFalse();
        booking.TryCancelByTraveler(now).Should().BeFalse();
        booking.TryCancelByProvider("Hủy dịch vụ", now).Should().BeFalse();
        booking.CanCancelByProvider().Should().BeFalse();
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.FulfilmentJson.Should().Be(original);
    }

    [Fact]
    public void Provider_cannot_cancel_around_an_open_unserved_report()
    {
        var booking = Confirmed(CommercialService.CategoryHotel);
        booking.ApplyUse("traveler", 1, Start, "unserved", "Không có phòng", 0).Should().BeTrue();
        booking.TryCancelByProvider("Hủy dịch vụ", Start.AddMinutes(1)).Should().BeFalse();
        booking.CanCancelByProvider().Should().BeFalse();
        ProviderRequestDetail.From(booking, new User { Id = 1, FullName = "Khách" }).CanCancel.Should().BeFalse();
        booking.Actions("admin", Start.AddMinutes(1)).Should().Contain("verify");
        booking.NeedsReview.Should().BeTrue();
    }

    [Fact]
    public void The_provider_detail_offers_cancellation_while_the_booking_is_untouched()
    {
        var booking = Confirmed(CommercialService.CategoryHotel);
        ProviderRequestDetail.From(booking, new User { Id = 1, FullName = "Khách" }).CanCancel.Should().BeTrue();
        booking.TryCancelByProvider("Hết phòng", Start.AddDays(-1)).Should().BeTrue();
        ProviderRequestDetail.From(booking, new User { Id = 1, FullName = "Khách" }).CanCancel.Should().BeFalse();
    }
}