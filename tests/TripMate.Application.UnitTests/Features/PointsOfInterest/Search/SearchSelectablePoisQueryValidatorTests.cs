using FluentAssertions;

using TripMate.Application.Features.PointsOfInterest.Search;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Search;

public class SearchSelectablePoisQueryValidatorTests
{
    private readonly SearchSelectablePoisQueryValidator _validator = new();

    [Fact]
    public void Validate_WithoutLocation_AllowsNameSearch()
    {
        var result = _validator.Validate(new SearchSelectablePoisQuery(
            "Cham",
            null,
            null,
            null,
            1,
            20));

        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(0, false)]
    [InlineData(101, false)]
    public void Validate_RadiusMatchesPlannerBounds(int radiusKm, bool expectedValid)
    {
        var result = _validator.Validate(new SearchSelectablePoisQuery(
            null,
            16.043m,
            108.206m,
            radiusKm,
            1,
            20));

        result.IsValid.Should().Be(expectedValid);
    }

    [Fact]
    public void Validate_WithIncompleteLocation_ReturnsValidationFailure()
    {
        var result = _validator.Validate(new SearchSelectablePoisQuery(
            "Cham",
            16.043m,
            null,
            null,
            1,
            20));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error =>
            error.ErrorMessage == "Latitude and longitude must be supplied together, and radiusKm needs both.");
    }

    // UC-10 draft overflow (5.7): the mandatory-places search ranks the nearest first without a radius.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Validate_LocationWithoutRadius_IsAllowed(bool favoritesOnly, bool expectedValid)
    {
        var result = _validator.Validate(new SearchSelectablePoisQuery(
            null,
            16.043m,
            108.206m,
            null,
            1,
            20,
            FavoritesOnly: favoritesOnly));

        result.IsValid.Should().Be(expectedValid);
    }

    [Fact]
    public void Validate_RadiusWithoutLocation_ReturnsValidationFailure()
    {
        var result = _validator.Validate(new SearchSelectablePoisQuery(
            "Cham",
            null,
            null,
            10,
            1,
            20));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_FavoritesOnly_StillRejectsOutOfRangeCoordinates()
    {
        var result = _validator.Validate(new SearchSelectablePoisQuery(
            null,
            91m,
            108.206m,
            null,
            1,
            20,
            FavoritesOnly: true));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_FavoritesOnly_StillRequiresLatitudeAndLongitudeTogether()
    {
        var result = _validator.Validate(new SearchSelectablePoisQuery(
            null,
            16.043m,
            null,
            null,
            1,
            20,
            FavoritesOnly: true));

        result.IsValid.Should().BeFalse();
    }
}