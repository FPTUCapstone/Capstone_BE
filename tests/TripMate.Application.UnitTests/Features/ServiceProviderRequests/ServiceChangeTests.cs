using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

public class ServiceChangeTests
{
    // Check-in 14:00 25/12, check-out 12:00 27/12 (Vietnam), 2 rooms × 2 nights × 800.000.
    private static readonly DateTimeOffset CheckIn = DateTimeOffset.Parse("2026-12-25T07:00:00Z");
    private static readonly DateTimeOffset CheckOut = DateTimeOffset.Parse("2026-12-27T05:00:00Z");
    private static readonly DateTimeOffset Now = CheckIn.AddDays(-5);
    private const long Traveler = 1, Provider = 3, Staff = 4;

    private static ServiceBooking Stay(string policy = CommercialService.PaymentPolicyPayAtVenue, int rooms = 2, int? guests = null)
    {
        var provider = ServiceProvider.Create("KS", CommercialService.CategoryHotel, ServiceProvider.StatusActive, "ks@uat.test", "0905000111");
        var service = CommercialService.Create(provider, CommercialService.CategoryHotel, "Phòng đôi", 800_000,
            CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Now.AddDays(-1));
        var total = 800_000m * rooms * 2;
        var booking = ServiceBooking.CreatePendingRequest(Traveler, 2, CheckIn, CheckOut, rooms, total, Now, paymentPolicy: policy);
        booking.PlanUse(service, guests);
        booking.TryAccept(Provider, Now.AddMinutes(5)).Should().BeTrue();
        if (policy == CommercialService.PaymentPolicyFull)
            booking.ApplyVerifiedPayment(total, Now.AddMinutes(10), true, Now.AddMinutes(10)).Should().Be(ServicePaymentOutcome.Confirmed);
        return booking;
    }

    [Fact]
    public void Guest_only_change_is_independent_of_rooms_and_does_not_reopen_an_earlier_partial_refund()
    {
        var booking = Stay(CommercialService.PaymentPolicyFull, guests: 2);
        var now = CheckIn.AddHours(-31);
        booking.ProposeChange("traveler", now, CheckIn, CheckOut, 1, 2, "Phòng đôi", 1_600_000, "Bớt phòng").Should().BeNull();
        booking.DecideChange(1, "provider", "accept", null, now, true).Should().Be(ServiceChangeResult.Applied);
        booking.RefundAmount.Should().Be(800_000);
        booking.ProposeChange("traveler", now, CheckIn, CheckOut, 1, 2, "Phòng đôi", 1_600_000, null, guests: 3)
            .Should().BeNull();
        var change = booking.ChangesAt(now).Last();
        change.OldGuests.Should().Be(2);
        change.Guests.Should().Be(3);
        booking.ReadUse()!.Guests.Should().Be(2);
        booking.DecideChange(2, "provider", "accept", null, now, true).Should().Be(ServiceChangeResult.Applied);
        booking.ReadUse()!.Guests.Should().Be(3);
        booking.Quantity.Should().Be(1);
        booking.TotalPrice.Should().Be(1_600_000);
        booking.RefundAmount.Should().Be(800_000);
        booking.ChangesAt(now).Last().Refund.Should().Be(0);
        booking.ChangesAt(now).Last().Due.Should().Be(0);
    }

    [Fact]
    public void Guest_headcount_is_validated_and_not_changed_by_rejection_timeout_or_early_handover()
    {
        var booking = Stay(guests: 3);
        string? Propose(int guests) =>
            booking.ProposeChange("provider", Now, CheckIn, CheckOut, 2, 2, "Phòng đôi", booking.TotalPrice, null, guests);
        Propose(0).Should().NotBeNull();
        Propose(51).Should().NotBeNull();
        Propose(3).Should().NotBeNull();
        Propose(50).Should().BeNull();
        booking.DecideChange(1, "traveler", "reject", null, Now, true).Should().Be(ServiceChangeResult.Rejected);
        Propose(4).Should().BeNull();
        booking.DecideChange(2, "traveler", "accept", null, Now.AddDays(1), true).Should().Be(ServiceChangeResult.Invalid);
        booking.ReadUse()!.Guests.Should().Be(3);

        var early = CheckIn.AddHours(-3);
        booking.ProposeChange("traveler", early, CheckIn, CheckOut, 2, 2, "Phòng đôi", booking.TotalPrice, null, 4)
            .Should().BeNull();
        booking.ApplyUse("provider", Provider, early, "start", "Phòng 101 và 102", booking.TotalPrice).Should().BeTrue();
        booking.DecideChange(3, "provider", "accept", null, early, true).Should().Be(ServiceChangeResult.Stale);
        booking.ApplyUse("traveler", Traveler, early, "receive", null, 0).Should().BeTrue();
        booking.ReadUse()!.Guests.Should().Be(3);
    }

    [Fact]
    public void Guest_proposal_can_set_a_missing_count_but_cannot_be_smuggled_into_an_extension()
    {
        var booking = Stay();
        booking.ProposeChange("provider", Now, CheckIn, CheckOut, 2, 2, "Phòng đôi", booking.TotalPrice, null, 4)
            .Should().BeNull();
        booking.DecideChange(1, "traveler", "accept", null, Now, true).Should().Be(ServiceChangeResult.Applied);
        booking.ReadUse()!.Guests.Should().Be(4);
        booking.ApplyUse("provider", Provider, CheckIn, "start", "Phòng 101 và 102", booking.TotalPrice).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, CheckIn, "receive", null, 0).Should().BeTrue();
        booking.ProposeChange("traveler", CheckIn, CheckIn, CheckOut.AddDays(1), 2, 2, "Phòng đôi", 4_800_000, null, 5)
            .Should().NotBeNull();
    }

    [Fact]
    public void Proposal_keeps_the_original_booking_until_the_other_party_accepts()
    {
        var booking = Stay();
        booking.ChangeMode(Now).Should().Be("any");
        booking.ProposeChange("traveler", Now, CheckIn.AddDays(1), CheckOut.AddDays(1), 2, 2, "Phòng đôi", 3_200_000, "Đổi ngày")
            .Should().BeNull();
        booking.StartAtUtc.Should().Be(CheckIn, "nothing changes before acceptance");
        booking.ChangeMode(Now).Should().BeNull("one open proposal at a time");
        booking.DecideChange(1, "traveler", "accept", null, Now, true).Should().Be(ServiceChangeResult.Invalid, "the proposer cannot accept");
        booking.DecideChange(1, "provider", "accept", null, Now.AddHours(1), true).Should().Be(ServiceChangeResult.Applied);
        booking.StartAtUtc.Should().Be(CheckIn.AddDays(1));
        booking.EndAtUtc.Should().Be(CheckOut.AddDays(1));
        booking.ChangesAt(Now.AddHours(1))[0].Status.Should().Be(ServiceBooking.ChangeAccepted);
    }

    [Fact]
    public void Rejected_or_expired_proposal_leaves_the_booking_untouched()
    {
        var booking = Stay();
        booking.ProposeChange("traveler", Now, CheckIn, CheckOut.AddDays(1), 2, 2, "Phòng đôi", 4_800_000, "Gia hạn").Should().BeNull();
        booking.DecideChange(1, "provider", "reject", "Hết phòng đêm 27", Now.AddHours(1), false).Should().Be(ServiceChangeResult.Rejected);
        booking.EndAtUtc.Should().Be(CheckOut);
        booking.TotalPrice.Should().Be(3_200_000);

        booking.ProposeChange("traveler", Now.AddHours(2), CheckIn, CheckOut.AddDays(1), 2, 2, "Phòng đôi", 4_800_000, "Gia hạn lần 2")
            .Should().BeNull();
        booking.ChangesAt(Now.AddHours(27))[1].Status.Should().Be(ServiceBooking.ChangeExpired);
        booking.DecideChange(2, "provider", "accept", null, Now.AddHours(27), true).Should().Be(ServiceChangeResult.Invalid);
        booking.EndAtUtc.Should().Be(CheckOut);
    }

    [Fact]
    public void Acceptance_without_capacity_keeps_the_proposal_open_and_the_booking_unchanged()
    {
        var booking = Stay();
        booking.ProposeChange("traveler", Now, CheckIn, CheckOut.AddDays(1), 2, 2, "Phòng đôi", 4_800_000, "Gia hạn").Should().BeNull();
        booking.DecideChange(1, "provider", "accept", null, Now, false).Should().Be(ServiceChangeResult.Invalid);
        booking.EndAtUtc.Should().Be(CheckOut);
        booking.ChangesAt(Now)[0].Status.Should().Be(ServiceBooking.ChangePending);
    }

    [Fact]
    public void Traveler_cancelling_one_of_two_prepaid_rooms_is_refunded_by_notice_tier()
    {
        var booking = Stay(CommercialService.PaymentPolicyFull);
        booking.ProposeChange("traveler", CheckIn.AddHours(-31), CheckIn, CheckOut, 1, 2, "Phòng đôi", 1_600_000, "Hủy bớt 1 phòng")
            .Should().BeNull();
        booking.DecideChange(1, "provider", "accept", null, CheckIn.AddHours(-30), true).Should().Be(ServiceChangeResult.Applied);
        booking.Quantity.Should().Be(1);
        booking.TotalPrice.Should().Be(1_600_000);
        booking.RefundAmount.Should().Be(800_000, "30 hours before arrival is the 50 % tier on the 1.600.000 removed");
        booking.ChangesAt(CheckIn.AddHours(-30))[0].Refund.Should().Be(800_000);
    }

    [Fact]
    public void Provider_downgrade_refunds_the_whole_difference_and_upgrade_adds_to_the_venue_balance()
    {
        var down = Stay(CommercialService.PaymentPolicyFull);
        down.ProposeChange("provider", Now, CheckIn, CheckOut, 2, 7, "Phòng tiêu chuẩn", 2_400_000, "Phòng đôi bị hỏng điều hòa")
            .Should().BeNull();
        down.DecideChange(1, "traveler", "accept", null, Now.AddHours(1), true).Should().Be(ServiceChangeResult.Applied);
        down.ServiceId.Should().Be(7);
        down.RefundAmount.Should().Be(800_000);

        var up = Stay();
        up.ProposeChange("traveler", Now, CheckIn, CheckOut, 2, 9, "Phòng hướng biển", 4_000_000, "Nâng cấp").Should().BeNull();
        up.DecideChange(1, "provider", "accept", null, Now.AddHours(1), true).Should().Be(ServiceChangeResult.Applied);
        up.ReadUse()!.Balance.Should().Be(4_000_000);
        up.RefundAmount.Should().Be(0);
    }

    [Fact]
    public void Extension_during_the_stay_is_collected_at_check_out()
    {
        var booking = Stay();
        booking.ApplyUse("provider", Provider, CheckIn, "start", "Phòng 101, 102", 3_200_000).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, CheckIn, "receive", null, 0).Should().BeTrue();
        booking.ChangeMode(CheckIn.AddHours(2)).Should().Be("extend");
        booking.ProposeChange("traveler", CheckIn.AddHours(2), CheckIn.AddDays(1), CheckOut.AddDays(1), 2, 2, "Phòng đôi", 4_800_000, "Đổi")
            .Should().NotBeNull("only the end can change once the stay started");
        booking.ProposeChange("traveler", CheckIn.AddHours(2), CheckIn, CheckOut.AddDays(1), 2, 2, "Phòng đôi", 4_800_000, "Ở thêm 1 đêm")
            .Should().BeNull();
        booking.DecideChange(1, "provider", "accept", null, CheckIn.AddHours(3), true).Should().Be(ServiceChangeResult.Applied);
        booking.ReadUse()!.Added.Should().Be(1_600_000);

        var out1 = CheckOut.AddDays(1);
        booking.ApplyUse("provider", Provider, out1, "finish", "Đủ vật dụng", 0).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, out1, "agree", null, 0).Should().BeTrue();
        booking.ReadUse()!.Due.Should().Be(1_600_000);
        booking.ApplyUse("provider", Provider, out1, "collect", null, 1_600_000).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.ActualAmount.Should().Be(4_800_000);
        booking.CommissionAmount.Should().Be(480_000);
    }

    [Fact]
    public void A_proposal_made_against_an_older_version_cannot_be_applied()
    {
        var booking = Stay();
        booking.ProposeChange("traveler", Now, CheckIn.AddDays(1), CheckOut.AddDays(1), 2, 2, "Phòng đôi", 3_200_000, "Đổi ngày").Should().BeNull();
        booking.DecideChange(1, "traveler", "withdraw", null, Now, true).Should().Be(ServiceChangeResult.Withdrawn);
        booking.ProposeChange("provider", Now, CheckIn, CheckOut, 2, 2, "Phòng đôi", 3_000_000, "Giảm giá").Should().BeNull();
        booking.DecideChange(2, "traveler", "accept", null, Now, true).Should().Be(ServiceChangeResult.Applied);
        booking.DecideChange(1, "provider", "accept", null, Now, true).Should().Be(ServiceChangeResult.Invalid);
    }

    [Fact]
    public void Invalid_proposals_are_refused()
    {
        var booking = Stay();
        booking.ProposeChange("staff", Now, CheckIn, CheckOut, 1, 2, "x", 1, null).Should().NotBeNull();
        booking.ProposeChange("traveler", Now, CheckIn, CheckOut, 2, 2, "Phòng đôi", 3_200_000, null).Should().NotBeNull("nothing changes");
        booking.ProposeChange("traveler", Now, CheckIn, CheckIn, 2, 2, "Phòng đôi", 1, null).Should().NotBeNull("end before start");
        booking.ProposeChange("traveler", Now, Now.AddHours(-1), CheckOut, 2, 2, "Phòng đôi", 1, null).Should().NotBeNull("past start");
        booking.ProposeChange("traveler", Now, CheckIn, CheckOut, 0, 2, "Phòng đôi", 1, null).Should().NotBeNull();
    }

    [Fact]
    public void Hotel_and_vehicle_no_show_can_be_contested_and_overturned()
    {
        var booking = Stay(CommercialService.PaymentPolicyFull);
        booking.Actions("provider", CheckIn.AddHours(10)).Should().NotContain("noshow", "the guest may arrive after midnight");
        booking.Actions("provider", CheckIn.AddHours(22)).Should().Contain("noshow");
        booking.ApplyUse("provider", Provider, CheckIn.AddHours(22), "noshow", "Khách không đến nhận phòng", 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.NoShow);
        booking.ApplyUse("traveler", Traveler, CheckIn.AddDays(1), "contest", "Tôi đến 23:00, lễ tân báo hết phòng", 0).Should().BeTrue();
        booking.ApplyUse("admin", Staff, CheckIn.AddDays(2), "overturn", "Khách sạn xác nhận overbooking đêm 25", 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.RefundAmount.Should().Be(3_200_000);
    }

    [Fact]
    public void Legacy_outcome_no_show_also_marks_the_record_so_it_can_be_contested()
    {
        var booking = Stay();
        booking.TryRecordOutcome(ServiceBooking.NoShow, null, Provider, CheckIn.AddDays(1)).Should().BeTrue();
        booking.ReadUse()!.Stage.Should().Be("NoShow");
        booking.Actions("traveler", CheckIn.AddDays(2)).Should().Contain("contest");
    }

    private static ServiceTerms Terms(long? serviceId, string name, string unit = CommercialService.PriceUnitPerNight) =>
        new(Now.AddDays(-1), name, 800_000m, unit, true, "Tòa A", "Chỉ dẫn " + name, null, null, null, null, null,
            ServiceTerms.RuleFreeBeforeStart, serviceId);

    private static ServiceBooking StayWithTerms(ServiceTerms terms)
    {
        var provider = ServiceProvider.Create("KS", CommercialService.CategoryHotel, ServiceProvider.StatusActive, "ks@uat.test", "0905000111");
        var service = CommercialService.Create(provider, CommercialService.CategoryHotel, "Phòng đôi", 800_000,
            CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Now.AddDays(-1));
        var booking = ServiceBooking.CreatePendingRequest(Traveler, 2, CheckIn, CheckOut, 1, 1_600_000m, Now);
        booking.PlanUse(service, terms: terms);
        booking.TryAccept(Provider, Now.AddMinutes(5)).Should().BeTrue();
        return booking;
    }

    [Fact]
    public void Accepting_a_switch_freezes_the_captured_target_terms_and_later_same_service_changes_keep_them()
    {
        var booking = StayWithTerms(Terms(2, "Phòng đôi"));
        var target = Terms(9, "Phòng gia đình") with { SavedAt = Now };
        booking.ProposeChange("traveler", Now, CheckIn, CheckOut, 1, 9, "Phòng gia đình", 2_000_000m, null, targetTerms: target)
            .Should().BeNull();
        booking.ReadUse()!.Terms!.ServiceName.Should().Be("Phòng đôi", "nothing is frozen while the proposal is pending");
        booking.ChangesAt(Now).Single().TargetTerms.Should().Be(target);

        booking.DecideChange(1, "provider", "accept", null, Now.AddMinutes(1), true).Should().Be(ServiceChangeResult.Applied);
        booking.ReadUse()!.Terms.Should().Be(target);
        booking.AgreedTerms().Should().Be(target);

        booking.ProposeChange("provider", Now.AddMinutes(2), CheckIn, CheckOut, 1, 9, "Phòng gia đình", 2_000_000m, null, guests: 3)
            .Should().BeNull();
        booking.ChangesAt(Now).Last().TargetTerms.Should().BeNull("the service stays");
        booking.DecideChange(2, "traveler", "accept", null, Now.AddMinutes(3), true).Should().Be(ServiceChangeResult.Applied);
        booking.AgreedTerms().Should().Be(target);
    }

    [Fact]
    public void A_pending_switch_without_target_terms_is_stale_on_a_booking_with_frozen_terms()
    {
        var booking = StayWithTerms(Terms(2, "Phòng đôi"));
        booking.ProposeChange("provider", Now, CheckIn, CheckOut, 1, 9, "Phòng gia đình", 2_000_000m, null).Should().BeNull();

        booking.DecideChange(1, "traveler", "accept", null, Now.AddMinutes(1), true).Should().Be(ServiceChangeResult.Stale);

        booking.ServiceId.Should().Be(2);
        booking.TotalPrice.Should().Be(1_600_000m);
        booking.ReadUse()!.Terms!.ServiceName.Should().Be("Phòng đôi");
        booking.ChangesAt(Now).Single().Status.Should().Be(ServiceBooking.ChangePending);
    }

    [Fact]
    public void Agreed_terms_are_only_those_of_the_current_service()
    {
        StayWithTerms(Terms(2, "Phòng đôi")).AgreedTerms()!.ServiceName.Should().Be("Phòng đôi");
        StayWithTerms(Terms(7, "Phòng khác")).AgreedTerms().Should().BeNull();
        StayWithTerms(Terms(null, "Phòng đôi")).AgreedTerms()!.ServiceName.Should().Be("Phòng đôi", "written before the id was recorded");
        Stay().AgreedTerms().Should().BeNull("a booking made before terms were frozen");
    }
}