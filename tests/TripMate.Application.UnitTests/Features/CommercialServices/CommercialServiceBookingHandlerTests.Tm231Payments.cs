using FluentAssertions;

using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

/// <summary>TM-231 plan C6: the traveler sees the payment state of a service booking (spec §7, C15).</summary>
public sealed partial class CommercialServiceBookingHandlerTests
{
    private static readonly DateTimeOffset CheckIn = DateTimeOffset.Parse("2026-12-10T08:00:00+07:00");
    private static readonly DateTimeOffset CheckOut = DateTimeOffset.Parse("2026-12-12T08:00:00+07:00");

    [Fact]
    public async Task Traveler_detail_shows_the_payment_snapshot_of_a_prepaid_request()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyDeposit, percent: 30, channelReady: true);
        var submitted = await Submit(fixture, hotel.Id, CheckIn, CheckOut);
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);

        var detail = await fixture.BookingHandler().Handle(new GetTravelerServiceBooking(submitted.Value.Id), default);

        detail.IsSuccess.Should().BeTrue(detail.ErrorMessage);
        detail.Value.Id.Should().Be(submitted.Value.Id);
        detail.Value.ServiceCategory.Should().Be(CommercialService.CategoryHotel);
        detail.Value.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyDeposit);
        detail.Value.DepositPercent.Should().Be(30);
        detail.Value.AmountDueOnline.Should().Be(720_000m);
        detail.Value.AmountPaid.Should().Be(0);
        detail.Value.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusUnpaid);
        detail.Value.PaymentDeadline.Should().BeNull();
        detail.Value.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
        detail.Value.RefundAmount.Should().Be(0);
    }

    [Fact]
    public async Task Traveler_detail_of_someone_elses_booking_is_not_found()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture);
        var submitted = await Submit(fixture, hotel.Id, CheckIn, CheckOut);
        fixture.AddUser(TravelerId + 1, UserRole.Traveler, AccountStatus.Active);
        await fixture.Database.SaveChangesAsync();
        fixture.SetActor(TravelerId + 1, nameof(UserRole.Traveler));

        var detail = await fixture.BookingHandler().Handle(new GetTravelerServiceBooking(submitted.Value.Id), default);

        detail.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
    }

    [Fact]
    public async Task Traveler_list_can_filter_hotels_and_carries_the_payment_fields()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, channelReady: true);
        var submitted = await Submit(fixture, hotel.Id, CheckIn, CheckOut);

        var list = await fixture.BookingHandler().Handle(
            new ListTravelerServiceBookings(null, CommercialService.CategoryHotel), default);

        list.IsSuccess.Should().BeTrue(list.ErrorMessage);
        var item = list.Value.Should().ContainSingle().Which;
        item.Id.Should().Be(submitted.Value.Id);
        item.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyFull);
        item.AmountDueOnline.Should().Be(2_400_000m);
    }
}