using FluentAssertions;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

public class PlanningPoiEligibilityTests
{
    [Theory]
    [InlineData("Ẩm thực", false, CostKind.AverageSpend)]
    [InlineData("Bãi biển", true, CostKind.AdmissionTicket)]
    public void PublishingGuide_DoesNotChangePlanningMetadataOrManualChoice(string name, bool automatic, CostKind kind)
    {
        var now = DateTimeOffset.UtcNow;
        var poi = PointOfInterest.Create(PoiCategory.Create(name, null), "Coast", 16, 108, 1, now);
        var none = new HashSet<long>();
        var hotels = new HashSet<long> { poi.Id };
        poi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(8, 0), new TimeOnly(16, 0), false));
        PlanningPoiEligibility.IsPlanningReady(poi).Should().BeFalse();
        poi.ConfigurePlanningMetadata(50000, "https://example.org/venue", now);
        var revision = PoiGuideRevision.CreateDraft(345, 1, 1, "{}", 1, now);
        revision.Publish(2, now.AddMinutes(1));
        poi.EstimatedVisitCost.Should().Be(50000);
        poi.VerifiedAtUtc.Should().Be(now);
        CostKindPolicy.FromCategory(poi.Category.Name).Should().Be(kind);
        PlanningPoiEligibility.IsAutoSchedulable(poi, none).Should().Be(automatic);
        PlanningPoiEligibility.ChosenPlaceBlockReason(poi, none, poi.Id).Should().BeNull();
        PlanningPoiEligibility.IsAutoSchedulable(poi, hotels).Should().BeFalse();
        PlanningPoiEligibility.ChosenPlaceBlockReason(poi, hotels, poi.Id).Should().Be(StopInfeasibilityReasons.Accommodation);
        poi.TryDeactivate(now.AddMinutes(2));
        PlanningPoiEligibility.ChosenPlaceBlockReason(poi, none, poi.Id).Should().Be(StopInfeasibilityReasons.Inactive);
    }
    /// <summary>
    /// Non-sightseeing places (universities, stations, rentals, sports grounds, hospitals, public offices) are never
    /// put in a plan by the system, in either language, whatever the case or accents.
    /// </summary>
    [Theory]
    [InlineData("Giáo dục")]
    [InlineData("giao duc")]
    [InlineData("Education")]
    [InlineData("Giao thông")]
    [InlineData("Transport")]
    [InlineData("Transportation")]
    [InlineData("Thuê xe")]
    [InlineData("Vehicle")]
    [InlineData("Vehicle Rental")]
    [InlineData("VehicleRental")]
    [InlineData("Thể thao")]
    [InlineData("Sports")]
    [InlineData("Y tế")]
    [InlineData("Healthcare")]
    [InlineData("Medical")]
    [InlineData("Dịch vụ công cộng")]
    [InlineData("Public Service")]
    [InlineData("PUBLIC SERVICES")]
    public void IsAutoSchedulable_IsFalseForNonSightseeingCategories(string category)
    {
        var poi = ReadyPoi(category);

        PlanningPoiEligibility.IsAutoSchedulable(poi, new HashSet<long>()).Should().BeFalse();
    }

    [Theory]
    [InlineData("Thư giãn")]
    [InlineData("Kiến trúc")]
    [InlineData("Museum")]
    public void IsAutoSchedulable_StaysTrueForSightseeingCategories(string category)
    {
        PlanningPoiEligibility.IsAutoSchedulable(ReadyPoi(category), new HashSet<long>()).Should().BeTrue();
    }

    /// <summary>A verified university is still a place the traveler may choose or add by hand (UC-10, UC-13).</summary>
    [Fact]
    public void ChosenPlaceBlockReason_AllowsAVerifiedUniversity()
    {
        var poi = ReadyPoi("Giáo dục");

        PlanningPoiEligibility.IsPlanningReady(poi).Should().BeTrue();
        PlanningPoiEligibility.ChosenPlaceBlockReason(poi, new HashSet<long>(), poi.Id).Should().BeNull();
    }

    private static PointOfInterest ReadyPoi(string category)
    {
        var now = DateTimeOffset.UtcNow;
        var poi = PointOfInterest.Create(PoiCategory.Create(category, null), "Place", 16, 108, 1, now);
        poi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(8, 0), new TimeOnly(16, 0), false));
        poi.ConfigurePlanningMetadata(50000, "https://example.org/place", now);
        return poi;
    }
}