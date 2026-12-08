using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

public sealed class CommercialServiceTests
{
    [Fact]
    public void Create_WithNegativePrice_Throws()
    {
        var provider = ServiceProvider.Create(
            "Da Nang Ride",
            CommercialService.CategoryVehicle,
            "Active");

        var create = () => CommercialService.Create(
            provider,
            CommercialService.CategoryVehicle,
            "Honda Wave 110cc",
            -1m,
            CommercialService.PriceUnitPerDay,
            "Available",
            "VND",
            true,
            null,
            null,
            null,
            DateTimeOffset.UtcNow);

        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Create_WithSupportedDisclosureData_PreservesPublicValues()
    {
        var provider = ServiceProvider.Create(
            "Da Nang Ride",
            CommercialService.CategoryVehicle,
            "Active");

        var service = CommercialService.Create(
            provider,
            CommercialService.CategoryVehicle,
            "Honda Wave 110cc",
            180000m,
            CommercialService.PriceUnitPerDay,
            "Available",
            "VND",
            true,
            500000m,
            "https://images.example.test/wave.jpg",
            """{"transmission":"Automatic","seats":2}""",
            DateTimeOffset.UtcNow);

        service.CurrencyCode.Should().Be("VND");
        service.PriceIncludesTax.Should().BeTrue();
        service.RefundableDepositAmount.Should().Be(500000m);
        service.Provider.Should().BeSameAs(provider);
    }

    [Fact]
    public void Create_WithNonHttpsCoverImage_Throws()
    {
        var provider = ServiceProvider.Create(
            "Da Nang Ride",
            CommercialService.CategoryVehicle,
            ServiceProvider.StatusActive);

        var create = () => CommercialService.Create(
            provider,
            CommercialService.CategoryVehicle,
            "Honda Wave 110cc",
            180000m,
            CommercialService.PriceUnitPerDay,
            CommercialService.AvailabilityAvailable,
            "VND",
            true,
            null,
            "http://untrusted.example/image.jpg",
            null,
            DateTimeOffset.UtcNow);

        create.Should().Throw<ArgumentException>();
    }

    // TM-231 spec P1-P3, §12.2 B2.
    [Fact]
    public void NewService_DefaultsToPayAtVenueWithoutDeposit()
    {
        var service = NewHotelService();

        service.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyPayAtVenue);
        service.DepositPercent.Should().BeNull();
        service.RequiresOnlinePayment.Should().BeFalse();
    }

    [Theory]
    [InlineData(CommercialService.PaymentPolicyDeposit, CommercialService.MinDepositPercent)]
    [InlineData(CommercialService.PaymentPolicyDeposit, CommercialService.MaxDepositPercent)]
    [InlineData(CommercialService.PaymentPolicyFull, null)]
    [InlineData(CommercialService.PaymentPolicyPayAtVenue, null)]
    public void SetPaymentPolicy_AcceptsValidCombinations(string policy, int? depositPercent)
    {
        var service = NewHotelService();
        var changedAt = DateTimeOffset.Parse("2026-12-08T10:00:00+07:00");

        service.SetPaymentPolicy(policy, depositPercent, changedAt);

        service.PaymentPolicy.Should().Be(policy);
        service.DepositPercent.Should().Be(depositPercent);
        service.RequiresOnlinePayment.Should().Be(policy != CommercialService.PaymentPolicyPayAtVenue);
        service.LastUpdatedAtUtc.Should().Be(changedAt.ToUniversalTime());
    }

    [Theory]
    [InlineData(CommercialService.PaymentPolicyDeposit, null)]
    [InlineData(CommercialService.PaymentPolicyDeposit, CommercialService.MinDepositPercent - 1)]
    [InlineData(CommercialService.PaymentPolicyDeposit, CommercialService.MaxDepositPercent + 1)]
    [InlineData(CommercialService.PaymentPolicyFull, 50)]
    [InlineData(CommercialService.PaymentPolicyPayAtVenue, 50)]
    [InlineData("Later", null)]
    [InlineData("deposit", 50)]
    public void SetPaymentPolicy_RejectsInvalidCombinations_AndKeepsTheCurrentPolicy(string policy, int? depositPercent)
    {
        var service = NewHotelService();
        service.SetPaymentPolicy(CommercialService.PaymentPolicyDeposit, 30, DateTimeOffset.UtcNow);

        var set = () => service.SetPaymentPolicy(policy, depositPercent, DateTimeOffset.UtcNow);

        set.Should().Throw<ArgumentOutOfRangeException>();
        service.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyDeposit);
        service.DepositPercent.Should().Be(30);
    }

    private static CommercialService NewHotelService()
    {
        var provider = ServiceProvider.Create("Da Nang Stay", CommercialService.CategoryHotel, "Active");
        return CommercialService.Create(
            provider,
            CommercialService.CategoryHotel,
            "Deluxe Room",
            900000m,
            CommercialService.PriceUnitPerNight,
            CommercialService.AvailabilityAvailable,
            "VND",
            true,
            null,
            null,
            null,
            DateTimeOffset.UtcNow);
    }
}