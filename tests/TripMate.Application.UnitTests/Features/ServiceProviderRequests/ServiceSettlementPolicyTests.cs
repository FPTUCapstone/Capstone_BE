using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

public sealed class ServiceSettlementPolicyTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2027-02-15T14:00:00+07:00");
    private static readonly DateTimeOffset End = Start.AddHours(22);
    private const string Policy = """{"hotelSecurityEnabled":true,"lateFeePerHour":50000,"lateGraceMinutes":15,"lateFeeCap":120000}""";

    private static ServiceBooking Book(int units = 1, decimal deposit = 200000, string? attributes = Policy,
        string category = CommercialService.CategoryHotel)
    {
        var provider = ServiceProvider.Create("Test", category, ServiceProvider.StatusActive);
        var service = CommercialService.Create(provider, category, "Test", 400000,
            category == CommercialService.CategoryHotel ? CommercialService.PriceUnitPerNight : CommercialService.PriceUnitPerDay,
            CommercialService.AvailabilityAvailable, "VND", true, deposit, null, attributes, Start.AddDays(-10));
        var b = ServiceBooking.CreatePendingRequest(1, 2, Start, End, units, 400000 * units, Start.AddDays(-4));
        b.PlanUse(service);
        b.TryAccept(3, Start.AddDays(-4).AddHours(1)).Should().BeTrue();
        return b;
    }

    private static void Take(ServiceBooking b, decimal total)
    {
        b.ApplyUse("provider", 3, Start, "start", "Biên nhận 123", total).Should().BeTrue();
        b.ApplyUse("traveler", 1, Start, "receive", null, 0).Should().BeTrue();
    }

    [Fact]
    public void Excessive_automatic_fee_cannot_block_a_return()
    {
        var b = Book(attributes: """{"lateFeePerHour":999999999}""");
        Take(b, 400000);
        b.ApplyUse("provider", 3, End.AddHours(48), "finish", "Đã trả phòng", 0).Should().BeTrue();
        b.ReadUse()!.Bill.Should().Be(decimal.Floor(ServiceBooking.MaximumAmount - 400000));
    }

    [Fact]
    public void Newly_enabled_terms_require_a_matching_quote()
    {
        var terms = new ReturnTerms(150000, new LateFeePolicy(50000, 10, null));
        terms.Matches(null, true).Should().BeFalse();
        terms.Matches("150000-50000-15-0", true).Should().BeFalse();
        terms.Matches("150000-50000-10-0", true).Should().BeTrue();
        new ReturnTerms(150000, null).Matches(null, true).Should().BeFalse();
        new ReturnTerms(150000, null).Matches(null, false).Should().BeTrue();
    }

    [Fact]
    public void Hotel_security_is_per_room_not_per_night_and_legacy_values_do_not_enable_it()
    {
        Book(attributes: null).ReadUse()!.Security.Should().Be(0);
        var b = Book(2);
        b.ReadUse()!.Security.Should().Be(400000);
        b.ApplyUse("provider", 3, Start, "start", "thiếu tiền bảo đảm", 800000).Should().BeFalse();
        Take(b, 1200000);
        b.ApplyUse("provider", 3, End, "finish", "Không có phụ thu", 0).Should().BeTrue();
        b.ApplyUse("traveler", 1, End, "agree", null, 0).Should().BeTrue();
        b.ReadUse()!.Stage.Should().Be("Repay");
        b.ApplyUse("provider", 3, End, "repay", "SEC-01", 400000).Should().BeTrue();
        b.ApplyUse("traveler", 1, End, "received", null, 0).Should().BeTrue();
        b.ActualAmount.Should().Be(800000);
        b.CommissionAmount.Should().Be(80000);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(900, 0)]
    [InlineData(901, 100000)]
    [InlineData(4500, 100000)]
    [InlineData(4501, 200000)]
    [InlineData(90000, 240000)]
    public void Late_fee_rounds_after_grace_and_caps_per_unit(int seconds, int expected)
    {
        var b = Book(2);
        Take(b, 1200000);
        b.ApplyUse("provider", 3, End.AddSeconds(seconds), "finish", "Trả phòng", 0).Should().BeTrue();
        b.ReadUse()!.Bill.Should().Be(expected);
        b.ReadUse()!.LateFee.Should().Be(expected);
        b.ApplyUse("provider", 3, End.AddDays(2), "finish", "Trả phòng", 0).Should().BeFalse();
        b.ReadUse()!.Bill.Should().Be(expected);
    }

    [Fact]
    public void Stay_security_offsets_once_and_only_excess_requires_collection()
    {
        var b = Book(deposit: 50000);
        Take(b, 450000);
        var now = End.AddMinutes(85);
        foreach (var name in new[] { "Trả phòng muộn 3 giờ", "Phí trả trễ", "Late check-out" })
            b.ApplyUse("provider", 3, now, "finish", "Nhập lại phí trả muộn", 30000,
                [new BillLine(name, "surcharge", 1, 30000)]).Should().BeFalse();
        b.ApplyUse("provider", 3, now, "finish", "Bồi thường theo biên bản", 30000,
            [new BillLine("Mất khăn", "damage", 1, 30000)]).Should().BeTrue();
        b.ApplyUse("traveler", 1, now, "agree", null, 0).Should().BeTrue();
        b.ReadUse()!.Due.Should().Be(80000);
        b.ApplyUse("provider", 3, now, "collect", "", 130000).Should().BeFalse();
        b.ApplyUse("provider", 3, now, "collect", "", 80000).Should().BeTrue();
        b.Status.Should().Be(ServiceBooking.Completed);
        b.ActualAmount.Should().Be(530000);
        b.CommissionAmount.Should().Be(40000);
    }

    [Fact]
    public void A_vehicle_without_security_still_owes_a_late_fee_but_only_after_review()
    {
        var b = Book(deposit: 0, category: CommercialService.CategoryVehicle);
        Take(b, 400000);
        var now = End.AddHours(4);
        b.ApplyUse("provider", 3, now, "finish", "Đã trả xe", 0).Should().BeTrue();
        b.ApplyUse("traveler", 1, now, "dispute", "Đã trả sớm hơn", 0).Should().BeTrue();
        b.ApplyUse("admin", 5, now, "assess", "Đối chiếu nhật ký giao nhận", 130000).Should().BeFalse();
        b.ApplyUse("admin", 5, now, "assess", "Đối chiếu nhật ký giao nhận", 50000).Should().BeTrue();
        b.ReadUse()!.Due.Should().Be(50000);
        b.ApplyUse("provider", 3, now, "collect", "", 50000).Should().BeTrue();
        b.ActualAmount.Should().Be(450000);
        b.CommissionAmount.Should().Be(40000);
    }
}