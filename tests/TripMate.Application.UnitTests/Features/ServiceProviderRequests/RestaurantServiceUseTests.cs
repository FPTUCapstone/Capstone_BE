using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

public class RestaurantServiceUseTests
{
    // 19:00 Vietnam time on 25/12/2026.
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-25T12:00:00Z");
    private const long Traveler = 1, Provider = 3, Staff = 4;

    internal static ServiceBooking Reservation(string policy = CommercialService.PaymentPolicyPayAtVenue,
        decimal estimate = 1_500_000)
    {
        var provider = ServiceProvider.Create("Quán", CommercialService.CategoryRestaurant, ServiceProvider.StatusActive,
            "quan@uat.test", "0905111222");
        var service = CommercialService.Create(provider, CommercialService.CategoryRestaurant, "Bàn 6 người", 250_000,
            CommercialService.PriceUnitPerPerson, CommercialService.AvailabilityAvailable, "VND", true, null, null, null,
            Start.AddDays(-3));
        var booking = ServiceBooking.CreatePendingRequest(Traveler, 2, Start, Start.AddHours(2), 6, estimate,
            Start.AddHours(-30), paymentPolicy: policy);
        booking.PlanUse(service);
        booking.TryAccept(Provider, Start.AddHours(-29)).Should().BeTrue();
        if (policy == CommercialService.PaymentPolicyFull)
            booking.ApplyVerifiedPayment(estimate, Start.AddHours(-28), true, Start.AddHours(-28))
                .Should().Be(ServicePaymentOutcome.Confirmed);
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        return booking;
    }

    private static ServiceBooking Billed(decimal bill, string basis, string policy = CommercialService.PaymentPolicyPayAtVenue,
        IReadOnlyList<BillLine>? lines = null)
    {
        var booking = Reservation(policy);
        booking.ApplyUse("provider", Provider, Start, "seat", "6 khách, bàn 12", 0).Should().BeTrue();
        booking.ApplyUse("provider", Provider, Start.AddHours(1), "bill", basis, bill, lines).Should().BeTrue();
        return booking;
    }

    [Fact]
    public void Restaurant_gets_a_service_record_with_its_hold_terms_and_no_security_deposit()
    {
        var use = Reservation().ReadUse()!;
        use.Restaurant.Should().BeTrue();
        use.Security.Should().Be(0);
        use.Balance.Should().Be(1_500_000);
        use.Stage.Should().Be("Ready");
        use.HoldMinutes.Should().Be(15);
        use.EarlyMinutes.Should().Be(60);
    }

    [Fact]
    public void Party_can_be_seated_from_one_hour_early_until_the_table_is_released()
    {
        var booking = Reservation();
        booking.Actions("provider", Start.AddHours(-1).AddSeconds(-1)).Should().NotContain("seat");
        booking.Actions("provider", Start.AddHours(-1)).Should().Contain("seat");
        booking.Actions("provider", Start.AddHours(2)).Should().NotContain("seat");
        booking.ApplyUse("provider", Provider, Start.AddMinutes(5), "seat", "6 khách, bàn 12", 0).Should().BeTrue();
        booking.ReadUse()!.Stage.Should().Be("Seated");
        booking.ApplyUse("provider", Provider, Start.AddMinutes(6), "seat", "Lặp lại", 0).Should().BeFalse();
    }

    [Fact]
    public void Agreeing_to_the_bill_is_not_proof_of_payment_the_provider_confirms_what_it_collected()
    {
        var booking = Billed(1_850_000, "Gọi thêm 2 lẩu hải sản");
        booking.ApplyUse("traveler", Traveler, Start.AddHours(1), "agree", null, 0).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Confirmed, "nothing was collected yet");
        var use = booking.ReadUse()!;
        use.Stage.Should().Be("Payment");
        use.Due.Should().Be(1_850_000);
        booking.Actions("traveler", Start.AddHours(1)).Should().BeEquivalentTo("paid", "dispute");
        booking.Actions("provider", Start.AddHours(1)).Should().BeEquivalentTo("collect", "unpaid");

        booking.ApplyUse("traveler", Traveler, Start.AddHours(1), "paid", "Đã trả tiền mặt tại quầy", 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Confirmed, "the traveler's report alone records nothing");
        booking.ReadUse()!.Reported.Should().BeTrue();
        booking.ApplyUse("provider", Provider, Start.AddHours(1), "collect", null, 1_800_000).Should().BeFalse("only the amount due");
        booking.ApplyUse("provider", Provider, Start.AddHours(1), "collect", null, 1_850_000).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.ActualAmount.Should().Be(1_850_000);
        booking.CommissionAmount.Should().Be(185_000);
        booking.ReadUse()!.Collected.Should().Be(1_850_000);
        booking.ApplyUse("provider", Provider, Start.AddHours(1), "collect", null, 0).Should().BeFalse("no double collection");
    }

    [Fact]
    public void Prepaid_with_a_higher_bill_leaves_only_the_difference_for_all_three_roles()
    {
        var booking = Billed(1_700_000, "Combo + 2 chai rượu vang", CommercialService.PaymentPolicyFull);
        booking.ApplyUse("traveler", Traveler, Start.AddHours(1), "agree", null, 0).Should().BeTrue();
        booking.ReadUse()!.Due.Should().Be(200_000);
        booking.RefundAmount.Should().Be(0);
        booking.ApplyUse("provider", Provider, Start.AddHours(1), "collect", null, 200_000).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.ActualAmount.Should().Be(1_700_000);
    }

    [Fact]
    public void Prepaid_set_menu_billed_lower_creates_exactly_one_refund_and_closes_without_collection()
    {
        var booking = Billed(1_000_000, "Giảm 2 suất do khách vắng", CommercialService.PaymentPolicyFull);
        booking.ApplyUse("traveler", Traveler, Start.AddHours(1), "agree", null, 0).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        booking.RefundAmount.Should().Be(500_000);
        booking.RestaurantBalanceDue(1_000_000).Should().Be(0);
        booking.CommissionAmount.Should().Be(100_000);
        booking.ReadUse()!.Stage.Should().Be("Closed");
    }

    [Fact]
    public void Itemised_bill_is_totalled_on_the_server_and_commission_excludes_surcharges()
    {
        BillLine[] lines =
        [
            new("Lẩu hải sản", BillLine.Item, 2, 500_000),
            new("Nước ngọt", BillLine.Item, 6, 25_000),
            new("Phụ thu phòng riêng", BillLine.Surcharge, 1, 300_000),
            new("Khuyến mãi sinh nhật", BillLine.Discount, 1, 100_000),
        ];
        var booking = Reservation();
        booking.ApplyUse("provider", Provider, Start, "seat", "6 khách, bàn 12", 0).Should().BeTrue();
        booking.ApplyUse("provider", Provider, Start, "bill", "Hóa đơn chi tiết theo bàn 12", 1_400_000, lines)
            .Should().BeFalse("the lines total 1.350.000");
        booking.ApplyUse("provider", Provider, Start, "bill", "Hóa đơn chi tiết theo bàn 12", 1_350_000, lines).Should().BeTrue();
        booking.ReadUse()!.Lines.Should().HaveCount(4);
        booking.ApplyUse("traveler", Traveler, Start, "agree", null, 0).Should().BeTrue();
        booking.ApplyUse("provider", Provider, Start, "collect", null, 1_350_000).Should().BeTrue();
        booking.ActualAmount.Should().Be(1_350_000);
        booking.CommissionAmount.Should().Be(105_000, "items 1.150.000 less discount 100.000, surcharge excluded");
    }

    [Fact]
    public void Invalid_bill_lines_are_refused()
    {
        var booking = Reservation();
        booking.ApplyUse("provider", Provider, Start, "seat", "6 khách, bàn 12", 0).Should().BeTrue();
        booking.ApplyUse("provider", Provider, Start, "bill", "Hóa đơn chi tiết", 0, [new(" ", BillLine.Item, 1, 0)]).Should().BeFalse();
        booking.ApplyUse("provider", Provider, Start, "bill", "Hóa đơn chi tiết", -100, [new("Món", BillLine.Item, 1, -100)]).Should().BeFalse();
        booking.ApplyUse("provider", Provider, Start, "bill", "Hóa đơn chi tiết", 100, [new("Món", "tip", 1, 100)]).Should().BeFalse();
    }

    [Fact]
    public void Traveler_reporting_payment_that_the_provider_denies_goes_to_staff_who_need_evidence()
    {
        var booking = Billed(1_500_000, "Hóa đơn như dự kiến");
        booking.ApplyUse("traveler", Traveler, Start.AddHours(1), "agree", null, 0).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, Start.AddHours(1), "paid", "Chuyển khoản lúc 20:30", 0).Should().BeTrue();
        booking.ApplyUse("provider", Provider, Start.AddHours(2), "unpaid", "Chưa thấy tiền về", 0).Should().BeTrue();
        booking.NeedsReview.Should().BeTrue();
        booking.Actions("admin", Start.AddHours(3)).Should().BeEquivalentTo("collected", "unpaid", "retry");
        booking.ApplyUse("admin", Staff, Start.AddHours(3), "collected", "Có", 1_500_000).Should().BeFalse("needs its basis");
        booking.ApplyUse("admin", Staff, Start.AddHours(3), "collected", "Sao kê ngân hàng có giao dịch 20:30", 1_500_000)
            .Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.NeedsReview.Should().BeFalse();
    }

    [Fact]
    public void Staff_concluding_the_bill_unpaid_records_the_outstanding_amount_and_no_commission_on_it()
    {
        var booking = Billed(1_500_000, "Hóa đơn như dự kiến");
        booking.ApplyUse("traveler", Traveler, Start.AddHours(1), "agree", null, 0).Should().BeTrue();
        booking.Actions("provider", Start.AddHours(25)).Should().Contain("escalate");
        booking.ApplyUse("provider", Provider, Start.AddHours(25), "escalate", "Khách chưa thanh toán", 0).Should().BeTrue();
        booking.ApplyUse("admin", Staff, Start.AddHours(30), "unpaid", "Khách không cung cấp chứng từ", 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.ReadUse()!.Outstanding.Should().Be(1_500_000);
        booking.CommissionAmount.Should().Be(0);
    }

    [Fact]
    public void No_show_needs_the_hold_time_and_is_contested_once_then_decided_by_staff()
    {
        var booking = Reservation();
        booking.NoShowAvailableAtUtc.Should().Be(Start.AddMinutes(15));
        booking.Actions("provider", Start.AddMinutes(14)).Should().NotContain("noshow");
        booking.TryRecordOutcome(ServiceBooking.NoShow, null, Provider, Start.AddDays(2))
            .Should().BeFalse("a restaurant record closes through its own steps");
        booking.ApplyUse("provider", Provider, Start.AddMinutes(15), "noshow", "Đã gọi 2 lần không nghe", 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.NoShow);
        booking.CommissionAmount.Should().Be(0);
        booking.Actions("traveler", Start.AddDays(8)).Should().BeEmpty();

        booking.ApplyUse("traveler", Traveler, Start.AddDays(1), "contest", "Tôi đã đến lúc 19:05", 0).Should().BeTrue();
        booking.ReadUse()!.Issue.Should().Be("NoShow");
        booking.Actions("admin", Start.AddDays(1)).Should().BeEquivalentTo("uphold", "overturn");
        booking.ApplyUse("admin", Staff, Start.AddDays(2), "uphold", "Camera không ghi nhận khách đến", 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.NoShow);
        booking.Actions("traveler", Start.AddDays(2)).Should().BeEmpty("contested once");
    }

    [Fact]
    public void Wrong_no_show_overturned_by_staff_cancels_on_the_provider_side_with_a_full_refund()
    {
        var booking = Reservation(CommercialService.PaymentPolicyFull);
        booking.ApplyUse("provider", Provider, Start.AddMinutes(20), "noshow", "Không thấy khách", 0).Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, Start.AddHours(1), "contest", "Nhà hàng đã giao bàn cho khách khác", 0).Should().BeTrue();
        booking.ApplyUse("admin", Staff, Start.AddHours(5), "overturn", "Nhà hàng thừa nhận ghi nhầm vắng mặt", 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.CancelledBy.Should().Be(ServiceBooking.CancelledByProvider);
        booking.RefundAmount.Should().Be(1_500_000);
    }

    [Fact]
    public void Traveler_reporting_no_table_and_staff_confirming_cancels_with_a_full_refund()
    {
        var booking = Reservation(CommercialService.PaymentPolicyFull);
        booking.ApplyUse("traveler", Traveler, Start.AddMinutes(10), "unserved", "Nhà hàng báo hết bàn", 0).Should().BeTrue();
        booking.Actions("provider", Start.AddMinutes(30)).Should().BeEmpty("the case is with Staff");
        booking.ApplyUse("admin", Staff, Start.AddHours(1), "verify", "Nhà hàng xác nhận đã giao bàn", 0).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.RefundAmount.Should().Be(1_500_000);
        booking.NeedsReview.Should().BeFalse();
    }

    [Fact]
    public void Staff_can_lower_but_not_raise_a_disputed_bill_and_the_adjustment_is_itemised()
    {
        var booking = Billed(1_800_000, "Phụ thu phòng riêng 300k");
        booking.ApplyUse("traveler", Traveler, Start.AddHours(1), "dispute", "Không được báo phụ thu", 0).Should().BeTrue();
        booking.ApplyUse("admin", Staff, Start.AddHours(2), "assess", "Phụ thu không được công bố", 1_800_001).Should().BeFalse();
        booking.ApplyUse("admin", Staff, Start.AddHours(2), "assess", "Phụ thu không được công bố", 1_500_000).Should().BeTrue();
        var use = booking.ReadUse()!;
        use.Stage.Should().Be("Payment", "Staff settled the amount, not the collection");
        use.Due.Should().Be(1_500_000);
        use.Lines!.Sum(line => line.Total).Should().Be(1_500_000);
        use.Lines!.Should().Contain(line => line.Kind == BillLine.Discount && line.UnitPrice == 300_000);
        booking.ApplyUse("provider", Provider, Start.AddHours(3), "collect", null, 1_500_000).Should().BeTrue();
        booking.CommissionAmount.Should().Be(150_000, "the removed surcharge is not charged against the food");
    }

    [Fact]
    public void Staff_removing_a_surcharge_keeps_commission_on_the_food_only()
    {
        var booking = Reservation();
        booking.ApplyUse("provider", Provider, Start, "seat", "4 khách, phòng riêng", 0).Should().BeTrue();
        booking.ApplyUse("provider", Provider, Start, "bill", "Thực đơn và phụ thu phòng riêng", 1_100_000,
            [new BillLine("Thực đơn", BillLine.Item, 4, 200_000), new BillLine("Phụ thu phòng riêng", BillLine.Surcharge, 1, 300_000)])
            .Should().BeTrue();
        booking.ApplyUse("traveler", Traveler, Start, "dispute", "Không được báo phụ thu", 0).Should().BeTrue();
        booking.ApplyUse("admin", Staff, Start.AddHours(1), "assess", "Phụ thu không được công bố trước", 800_000).Should().BeTrue();
        booking.ApplyUse("provider", Provider, Start.AddHours(1), "collect", null, 800_000).Should().BeTrue();
        booking.CommissionAmount.Should().Be(80_000);
        booking.ActualAmount.Should().Be(800_000);
    }

    [Fact]
    public void Open_ended_restaurant_reservation_holds_the_table_for_the_default_duration()
    {
        ServiceBooking.OccupiedUntil(Start, null, CommercialService.CategoryRestaurant).Should().Be(Start.AddHours(2));
        ServiceBooking.OccupiedUntil(Start, null, CommercialService.CategoryVehicle).Should().Be(Start.AddTicks(1));
    }

    [Fact]
    public void Silent_record_is_reminded_once_then_escalated_and_never_closed_as_paid()
    {
        var booking = Billed(1_500_000, "Hóa đơn như dự kiến");
        booking.ApplyUse("traveler", Traveler, Start.AddHours(1), "agree", null, 0).Should().BeTrue();
        booking.TryFlagOverdue(Start.AddHours(25)).Should().BeNull("a day after the table was released");
        booking.TryFlagOverdue(Start.AddHours(26)).Should().Be("remind");
        booking.TryFlagOverdue(Start.AddHours(27)).Should().BeNull("no repeated reminder");
        booking.TryFlagOverdue(Start.AddHours(74)).Should().Be("escalate");
        booking.ReadUse()!.Issue.Should().Be("Overdue");
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.Actions("admin", Start.AddHours(74)).Should().BeEquivalentTo("collected", "unpaid", "retry");
        booking.TryFlagOverdue(Start.AddHours(200)).Should().BeNull("already with Staff");
    }

    [Fact]
    public void Legacy_multi_day_rental_outcome_and_auto_completion_follow_the_return_date()
    {
        var pickUp = DateTimeOffset.Parse("2026-12-10T01:00:00Z");
        var booking = ServiceBooking.CreatePendingRequest(Traveler, 2, pickUp, pickUp.AddDays(7), 1, 700_000,
            pickUp.AddHours(-20));
        booking.TryDecide(ServiceBooking.Confirmed, null, Provider, pickUp.AddHours(-19)).Should().BeTrue();
        booking.OutcomeAvailableAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-17T17:00:00Z"));
        booking.AutoCompleteAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-20T17:00:00Z"));
        booking.TryDefaultComplete(pickUp.AddDays(4)).Should().BeFalse("the vehicle is still out");
        booking.TryRecordOutcome(ServiceBooking.NoShow, null, Provider, DateTimeOffset.Parse("2026-12-10T17:00:00Z"))
            .Should().BeTrue();
    }
}
