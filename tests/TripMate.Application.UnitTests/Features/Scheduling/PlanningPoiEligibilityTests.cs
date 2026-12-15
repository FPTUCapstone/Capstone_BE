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
}