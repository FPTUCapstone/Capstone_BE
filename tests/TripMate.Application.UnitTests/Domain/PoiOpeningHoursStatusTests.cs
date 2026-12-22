using FluentAssertions;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Domain;

/// <summary>UC-51/52 batch C: whether the opening hours are published or a TripMate estimate.</summary>
public sealed class PoiOpeningHoursStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_WithoutAStatus_IsVerified() =>
        Poi().OpeningHoursStatus.Should().Be(OpeningHoursStatus.Verified);

    [Fact]
    public void Create_WithEstimated_StoresIt() =>
        Poi(OpeningHoursStatus.Estimated).OpeningHoursStatus.Should().Be(OpeningHoursStatus.Estimated);

    [Fact]
    public void Create_WithAnUnknownStatus_Throws()
    {
        var create = () => Poi((OpeningHoursStatus)99);

        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Normalize_WithoutAStatus_IsVerified() =>
        Data().OpeningHoursStatus.Should().Be(OpeningHoursStatus.Verified);

    [Fact]
    public void Normalize_WithAnUnknownStatus_Throws()
    {
        var normalize = () => Data((OpeningHoursStatus)99);

        normalize.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ChangedFields_ReportsTheStatus_ButItDoesNotAffectPlanning()
    {
        var stored = Data(OpeningHoursStatus.Verified);
        var requested = Data(OpeningHoursStatus.Estimated);

        stored.ChangedFields(requested).Should().Equal(PoiMasterDataFields.OpeningHoursStatus);
        stored.IsPlanningAffecting(requested).Should().BeFalse();
        PoiMasterDataFields.OpeningHoursStatus.Should().Be("openingHoursStatus");
    }

    [Fact]
    public void ToMasterDataAndApply_RoundTripTheStatus()
    {
        var category = PoiCategory.Create("Bridge", null);
        var poi = Poi(OpeningHoursStatus.Estimated, category);

        poi.ToMasterData().OpeningHoursStatus.Should().Be(OpeningHoursStatus.Estimated);

        poi.ApplyMasterData(
            poi.ToMasterData() with { OpeningHoursStatus = OpeningHoursStatus.Verified },
            category,
            [],
            Now);

        poi.OpeningHoursStatus.Should().Be(OpeningHoursStatus.Verified);
    }

    private static PointOfInterest Poi(
        OpeningHoursStatus openingHoursStatus = OpeningHoursStatus.Verified,
        PoiCategory? category = null)
    {
        var poi = PointOfInterest.Create(
            category ?? PoiCategory.Create("Bridge", null),
            "Cầu Rồng",
            16.061158m,
            108.230008m,
            42,
            Now,
            openingHoursStatus: openingHoursStatus);
        poi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(5, 0), new TimeOnly(23, 0), false));
        return poi;
    }

    private static PoiMasterData Data(OpeningHoursStatus openingHoursStatus = OpeningHoursStatus.Verified) =>
        PoiMasterData.Normalize(
            "Cầu Rồng",
            1,
            16.061158m,
            108.230008m,
            null,
            null,
            IndoorOutdoorType.Outdoor,
            30,
            false,
            [new PoiOpeningHourValue(1, new TimeOnly(5, 0), new TimeOnly(23, 0), false)],
            [],
            openingHoursStatus);
}
