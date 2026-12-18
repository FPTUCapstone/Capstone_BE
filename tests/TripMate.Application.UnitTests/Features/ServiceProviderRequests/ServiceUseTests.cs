using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

public class ServiceUseTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-25T03:00:00Z");

    private static ServiceBooking Rental()
    {
        var provider = ServiceProvider.Create("Bike", "Vehicle", ServiceProvider.StatusActive, "bike@uat.test", "0905999999");
        var service = CommercialService.Create(provider, "Vehicle", "Vision", 150000, CommercialService.PriceUnitPerDay,
            CommercialService.AvailabilityAvailable, "VND", true, 500000, null, null, Start.AddDays(-1));
        var b = ServiceBooking.CreatePendingRequest(1, 2, Start, Start.AddDays(5), 2, 1500000, Start.AddHours(-10));
        b.PlanUse(service);
        b.TryAccept(3, Start.AddHours(-8)).Should().BeTrue();
        return b;
    }

    [Fact]
    public void ActiveRentalCannotBeCancelledOrAutoCompleted()
    {
        var b = Rental();
        b.ReadUse()!.Security.Should().Be(1000000);
        b.ApplyUse("provider", 3, Start, "start", "Biên bản 01", 2500000).Should().BeTrue();
        b.TryCancelByProvider("Hủy", Start).Should().BeFalse();
        b.TryRecordOutcome(ServiceBooking.NoShow, 0, 3, Start.AddDays(2)).Should().BeFalse();
        b.TryRecordOutcome(ServiceBooking.Completed, 1500000, 3, Start.AddDays(2)).Should().BeFalse();
        b.TryDefaultComplete(Start.AddDays(10)).Should().BeFalse();
        b.Actions("provider", Start.AddHours(23)).Should().BeEmpty();
        b.ApplyUse("provider", 3, Start.AddDays(1), "escalate", "Chờ khách xác nhận", 0).Should().BeTrue();
        b.NeedsReview.Should().BeTrue();
        b.ApplyUse("admin", 4, Start.AddDays(1), "retry", "Cần sửa lại", 0).Should().BeTrue();
        b.TryCancelByProvider("Hủy", Start.AddDays(1)).Should().BeFalse();
        b.ApplyUse("provider", 3, Start.AddDays(1), "start", "Biên bản sửa", 2500000).Should().BeTrue();
    }

    [Fact]
    public void FullDamageClaimNeedsEvidenceAndCannotIncreaseOnReview()
    {
        var b = Rental();
        b.ApplyUse("provider", 3, Start, "start", "Biên bản 01", 2500000).Should().BeTrue();
        b.ApplyUse("traveler", 1, Start, "receive", null, 0).Should().BeTrue();
        b.ApplyUse("provider", 3, Start, "finish", "Hư xe", 1000000).Should().BeFalse();
        b.ApplyUse("provider", 3, Start, "finish", "Hóa đơn thay gương 01", 1000000).Should().BeTrue();
        b.ApplyUse("traveler", 1, Start, "dispute", "Yêu cầu xác minh", 0).Should().BeTrue();
        b.ApplyUse("admin", 4, Start, "assess", "Kiểm tra chứng từ 01", 1000001).Should().BeFalse();
        b.ApplyUse("admin", 4, Start, "assess", "Kiểm tra chứng từ 01", 1000000).Should().BeTrue();
        b.Status.Should().Be(ServiceBooking.Completed);
        b.CommissionAmount.Should().Be(150000);
        b.Actions("traveler", Start.AddDays(7)).Should().Contain("complain");
        b.Actions("traveler", Start.AddDays(7).AddSeconds(1)).Should().BeEmpty();
    }
}