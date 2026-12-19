using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

public class StayServiceUseTests
{
    // Check-in 14:00 on 25/12, check-out 12:00 on 27/12 (Vietnam).
    private static readonly DateTimeOffset CheckIn = DateTimeOffset.Parse("2026-12-25T07:00:00Z");
    private static readonly DateTimeOffset CheckOut = DateTimeOffset.Parse("2026-12-27T05:00:00Z");
    private const long Traveler = 1, Provider = 3, Staff = 4;

    private static ServiceBooking Stay()
    {
        var provider = ServiceProvider.Create("Khách sạn", CommercialService.CategoryHotel, ServiceProvider.StatusActive,
            "ks@uat.test", "0905000111");
        var service = CommercialService.Create(provider, CommercialService.CategoryHotel, "Phòng đôi", 800_000,
            CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null,
            CheckIn.AddDays(-5));
        var booking = ServiceBooking.CreatePendingRequest(Traveler, 2, CheckIn, CheckOut, 1, 1_600_000, CheckIn.AddDays(-2));
        booking.PlanUse(service);
        booking.TryAccept(Provider, CheckIn.AddDays(-2).AddHours(1)).Should().BeTrue();
        return booking;
    }

    [Fact]
    public void Legacy_no_show_cannot_override_an_open_report_of_a_missing_room()
    {
        var booking = Stay();
        booking.ApplyUse("traveler", Traveler, CheckIn.AddHours(1), "unserved", "Lễ tân báo hết phòng", 0)
            .Should().BeTrue();
        booking.TryRecordOutcome(ServiceBooking.NoShow, null, Provider, booking.NoShowAvailableAtUtc).Should().BeFalse();
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.NeedsReview.Should().BeTrue();
    }

    [Fact]
    public void Room_can_be_handed_over_early_on_the_arrival_date_only()
    {
        var booking = Stay();
        var arrivalMidnight = DateTimeOffset.Parse("2026-12-24T17:00:00Z");
        booking.Actions("provider", arrivalMidnight.AddTicks(-1)).Should().NotContain("start");
        booking.Actions("provider", arrivalMidnight.AddHours(9)).Should().Contain("start", "09:00 early check-in");
    }

    [Fact]
    public void Guest_arriving_after_midnight_is_not_a_no_show_before_the_first_check_out_time()
    {
        var booking = Stay();
        booking.NoShowAvailableAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-26T05:00:00Z"));
        booking.TryRecordOutcome(ServiceBooking.NoShow, null, Provider, DateTimeOffset.Parse("2026-12-25T18:00:00Z"))
            .Should().BeFalse("01:00 on 26/12 the guest may still arrive");
        booking.TryRecordOutcome(ServiceBooking.NoShow, null, Provider, DateTimeOffset.Parse("2026-12-26T05:00:00Z"))
            .Should().BeTrue();
    }

    [Fact]
    public void Late_check_out_charge_needs_a_basis_and_is_added_once_agreed()
    {
        var booking = Stay();
        booking.ApplyUse("provider", Provider, CheckIn, "start", "Phòng 101, đủ tiện nghi", 1_600_000).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, CheckIn, "receive", null, 0).Should().BeTrue();
        booking.ApplyUse("provider", Provider, CheckOut.AddHours(3), "finish", "Trả muộn", 200_000).Should().BeFalse();
        booking.ApplyUse("provider", Provider, CheckOut.AddHours(3), "finish", "Trả phòng 15:00, phụ thu 3 giờ", 200_000)
            .Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, CheckOut.AddHours(3), "agree", null, 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Confirmed, "the late check-out fee is agreed, not yet collected");
        booking.ReadUse()!.Due.Should().Be(200_000);
        booking.ApplyUse("provider", Provider, CheckOut.AddHours(3), "collect", null, 200_000).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.ActualAmount.Should().Be(1_800_000);
        booking.CommissionAmount.Should().Be(160_000, "commission on the room price only, not on the surcharge");
        booking.ReadUse()!.Bill.Should().Be(200_000);
        booking.ReadUse()!.Deduction.Should().Be(0);
    }

    [Fact]
    public void Disputed_extra_charges_can_only_be_lowered_by_staff()
    {
        var booking = Stay();
        booking.ApplyUse("provider", Provider, CheckIn, "start", "Phòng 101, đủ tiện nghi", 1_600_000).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, CheckIn, "receive", null, 0).Should().BeTrue();
        booking.ApplyUse("provider", Provider, CheckOut, "finish", "Vỡ ly minibar, hóa đơn 77", 300_000,
            [new BillLine("Ly thủy tinh minibar", BillLine.Damage, 1, 300_000)]).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, CheckOut, "dispute", "Ly đã vỡ từ trước", 0).Should().BeTrue();
        booking.ApplyUse("admin", Staff, CheckOut.AddHours(2), "assess", "Không có biên bản nhận phòng", 300_001)
            .Should().BeFalse();
        booking.ApplyUse("admin", Staff, CheckOut.AddHours(2), "assess", "Không có biên bản nhận phòng", 0)
            .Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.ActualAmount.Should().Be(1_600_000);
    }

    [Fact]
    public void Stay_without_extras_completes_on_the_room_price()
    {
        var booking = Stay();
        booking.ApplyUse("provider", Provider, CheckIn, "start", "Phòng 101, đủ tiện nghi", 1_600_000).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, CheckIn, "receive", null, 0).Should().BeTrue();
        booking.ApplyUse("provider", Provider, CheckOut, "finish", "Đủ vật dụng", 0).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, CheckOut, "agree", null, 0).Should().BeTrue();
        booking.ActualAmount.Should().Be(1_600_000);
    }

    [Fact]
    public void Guest_without_a_room_reports_it_and_staff_confirmed_fault_cancels_with_full_refund()
    {
        var booking = Stay();
        booking.Actions("traveler", CheckIn.AddTicks(-1)).Should().NotContain("unserved");
        booking.ApplyUse("traveler", Traveler, CheckIn.AddHours(1), "unserved", "Lễ tân báo hết phòng", 0).Should().BeTrue();
        booking.NeedsReview.Should().BeTrue();
        booking.Actions("provider", CheckIn.AddHours(2)).Should().BeEmpty("the case is with Staff");
        booking.Actions("admin", CheckIn.AddHours(2)).Should().BeEquivalentTo("verify", "retry");
        booking.ApplyUse("admin", Staff, CheckIn.AddHours(3), "verify", "Khách sạn xác nhận overbooking", 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.CancelledBy.Should().Be(ServiceBooking.CancelledByProvider);
        booking.NeedsReview.Should().BeFalse();
    }

    [Fact]
    public void Unfounded_not_served_report_lets_the_stay_go_ahead()
    {
        var booking = Stay();
        booking.ApplyUse("traveler", Traveler, CheckIn.AddHours(1), "unserved", "Chưa thấy phòng", 0).Should().BeTrue();
        booking.ApplyUse("admin", Staff, CheckIn.AddHours(2), "retry", "Phòng đã sẵn sàng lúc 15:00", 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.Actions("provider", CheckIn.AddHours(2)).Should().Contain("start");
    }

    [Fact]
    public void Early_check_out_completes_on_the_booked_price()
    {
        // PO to confirm: unused nights are not refunded automatically (no policy for it yet).
        var booking = Stay();
        booking.ApplyUse("provider", Provider, CheckIn, "start", "Phòng 101, đủ tiện nghi", 1_600_000).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, CheckIn, "receive", null, 0).Should().BeTrue();
        booking.ApplyUse("provider", Provider, CheckIn.AddHours(20), "finish", "Khách trả phòng sớm 1 đêm", 0).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, CheckIn.AddHours(20), "agree", null, 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.ActualAmount.Should().Be(1_600_000);
    }
}