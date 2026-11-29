using System.Text.Json;

using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

public sealed class CommercialServiceBookingRulesTests
{
    [Fact]
    public void SubmitBody_WithoutEndTime_PreservesTheLegacyIdempotencyPayload()
    {
        var startsAt = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
        var body = new SubmitServiceBookingBody(12, startsAt, 2, "Traveler", "0905123456", null, ItineraryId: 34);
        var legacyPayload = new
        {
            body.ServiceId,
            body.StartsAt,
            body.Quantity,
            body.ContactName,
            body.ContactPhone,
            body.ContactEmail,
            body.SpecialRequest,
            body.ItineraryId
        };

        Assert.Equal(JsonSerializer.Serialize(legacyPayload), JsonSerializer.Serialize(body));
        Assert.NotEqual(JsonSerializer.Serialize(body), JsonSerializer.Serialize(body with { EndsAt = startsAt.AddHours(2) }));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(14, 1)]
    [InlineData(24, 1)]
    [InlineData(25, 2)]
    [InlineData(48, 2)]
    [InlineData(49, 3)]
    public void CalculateBillingUnits_PerDayVehicle_RoundsUpToWholeDays(int durationHours, int expectedDays)
    {
        var provider = ServiceProvider.Create("Da Nang Moto", CommercialService.CategoryVehicle, ServiceProvider.StatusActive, "moto@example.com", "0905123456");
        var service = CommercialService.Create(
            provider,
            CommercialService.CategoryVehicle,
            "Honda Vision 110cc",
            150_000m,
            CommercialService.PriceUnitPerDay,
            CommercialService.AvailabilityAvailable,
            "VND",
            priceIncludesTax: true,
            refundableDepositAmount: 500_000m,
            coverImageUrl: null,
            attributesJson: null,
            lastUpdatedAtUtc: DateTimeOffset.UtcNow);

        var start = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(durationHours);

        var units = CommercialServiceBookingHandler.CalculateBillingUnits(service, start, end);

        Assert.Equal(expectedDays, units);
    }

    [Fact]
    public void CalculateBillingUnits_RestaurantPerPerson_AlwaysReturnsOneUnit()
    {
        var provider = ServiceProvider.Create("Bien Dong Seafood", CommercialService.CategoryRestaurant, ServiceProvider.StatusActive, "food@example.com", "0905123456");
        var service = CommercialService.Create(
            provider,
            CommercialService.CategoryRestaurant,
            "Seafront Table",
            250_000m,
            CommercialService.PriceUnitPerPerson,
            CommercialService.AvailabilityAvailable,
            "VND",
            priceIncludesTax: true,
            refundableDepositAmount: null,
            coverImageUrl: null,
            attributesJson: null,
            lastUpdatedAtUtc: DateTimeOffset.UtcNow);

        var start = new DateTimeOffset(2026, 12, 5, 5, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(2);

        var units = CommercialServiceBookingHandler.CalculateBillingUnits(service, start, end);

        Assert.Equal(1, units);
    }

    [Theory]
    [InlineData("0905123456", true)]
    [InlineData("+84 905-123-456", true)]
    [InlineData("(0236) 3888 999", true)]
    [InlineData("abc", false)]
    [InlineData("12345", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidPhone_ValidatesExpectedPhoneFormats(string? phone, bool expected)
    {
        Assert.Equal(expected, CommercialServiceBookingHandler.IsValidPhone(phone));
    }
}
