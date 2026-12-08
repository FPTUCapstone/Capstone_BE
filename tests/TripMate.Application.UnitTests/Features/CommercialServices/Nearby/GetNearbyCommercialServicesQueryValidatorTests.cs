using FluentAssertions;

using TripMate.Application.Features.CommercialServices.Nearby;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Nearby;

/// <summary>TM-231 spec §12.1 N1/N2.</summary>
public sealed class GetNearbyCommercialServicesQueryValidatorTests
{
    private static readonly GetNearbyCommercialServicesQueryValidator Validator = new();

    private static GetNearbyCommercialServicesQuery Query(
        decimal? latitude = 16.054407m,
        decimal? longitude = 108.202167m,
        decimal? radiusKm = null,
        string? category = null,
        int page = GetNearbyCommercialServicesQuery.DefaultPage,
        int pageSize = GetNearbyCommercialServicesQuery.DefaultPageSize) =>
        new(latitude, longitude, radiusKm, category, page, pageSize);

    [Fact]
    public void Validate_WithCoordinatesOnly_IsValid() =>
        Validator.Validate(Query()).IsValid.Should().BeTrue();

    [Theory]
    [InlineData(-90, -180)]
    [InlineData(90, 180)]
    [InlineData(0, 0)]
    public void Validate_WithBoundaryCoordinates_IsValid(int latitude, int longitude) =>
        Validator.Validate(Query(latitude, longitude)).IsValid.Should().BeTrue();

    [Theory]
    [InlineData("-90.000001", "0")]
    [InlineData("90.000001", "0")]
    [InlineData("0", "-180.000001")]
    [InlineData("0", "180.000001")]
    public void Validate_WithCoordinatesOutsideRange_ReturnsInvalidCoordinates(string latitude, string longitude)
    {
        var result = Validator.Validate(Query(decimal.Parse(latitude, System.Globalization.CultureInfo.InvariantCulture),
            decimal.Parse(longitude, System.Globalization.CultureInfo.InvariantCulture)));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().OnlyContain(error =>
            error.ErrorCode == GetNearbyCommercialServicesQuery.InvalidCoordinatesCode);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Validate_WithMissingCoordinate_ReturnsInvalidCoordinates(bool hasLatitude, bool hasLongitude)
    {
        var result = Validator.Validate(Query(hasLatitude ? 16m : null, hasLongitude ? 108m : null));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error =>
            error.ErrorCode == GetNearbyCommercialServicesQuery.InvalidCoordinatesCode);
    }

    [Theory]
    [InlineData("0.001")]
    [InlineData("5")]
    [InlineData("20")]
    public void Validate_WithRadiusInRange_IsValid(string radius) =>
        Validator.Validate(Query(radiusKm: decimal.Parse(radius, System.Globalization.CultureInfo.InvariantCulture)))
            .IsValid.Should().BeTrue();

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("20.0001")]
    public void Validate_WithRadiusOutOfRange_ReturnsRadiusError(string radius)
    {
        var result = Validator.Validate(Query(radiusKm: decimal.Parse(radius, System.Globalization.CultureInfo.InvariantCulture)));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.PropertyName == nameof(GetNearbyCommercialServicesQuery.RadiusKm));
    }

    [Fact]
    public void EffectiveRadius_WhenMissing_IsDefault() =>
        Query(radiusKm: null).EffectiveRadiusKm.Should().Be(GetNearbyCommercialServicesQuery.DefaultRadiusKm);

    [Theory]
    [InlineData("Vehicle")]
    [InlineData("Hotel")]
    [InlineData("Restaurant")]
    public void Validate_WithSupportedCategory_IsValid(string category) =>
        Validator.Validate(Query(category: category)).IsValid.Should().BeTrue();

    [Theory]
    [InlineData("Flight")]
    [InlineData("hotel")]
    [InlineData("")]
    public void Validate_WithUnsupportedCategory_ReturnsCategoryError(string category)
    {
        var result = Validator.Validate(Query(category: category));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.PropertyName == nameof(GetNearbyCommercialServicesQuery.Category));
    }

    [Theory]
    [InlineData(0, 20, nameof(GetNearbyCommercialServicesQuery.Page))]
    [InlineData(1, 0, nameof(GetNearbyCommercialServicesQuery.PageSize))]
    [InlineData(1, 101, nameof(GetNearbyCommercialServicesQuery.PageSize))]
    public void Validate_WithPagingOutsideContract_ReturnsPagingError(int page, int pageSize, string property)
    {
        var result = Validator.Validate(Query(page: page, pageSize: pageSize));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.PropertyName == property);
    }
}