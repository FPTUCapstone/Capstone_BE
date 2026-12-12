using FluentAssertions;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.GetDetail;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

/// <summary>
/// Web and Mobile show a stop's reason as-is when it has no explanation, which is the case after an edit, so the two
/// English visit codes of the solver must not reach them. Rows saved before this are translated when they are read.
/// </summary>
public sealed class VisitStopReasonsTests
{
    private static readonly DateTimeOffset Arrival = new(2026, 12, 13, 1, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Mandatory location", "Điểm bạn đã chọn")]
    [InlineData("Suggested nearby location", "Vừa thời gian chuyến đi")]
    public void SavedVisit_WithASolverCode_CarriesTheVietnameseReason(string solverCode, string shown)
    {
        var visit = new GeneratedItineraryItem(
            SequenceNo: 1,
            PointOfInterestId: 7,
            PointOfInterestName: "Museum",
            Kind: ItineraryItemKind.Visit,
            PlannedArrivalUtc: Arrival,
            PlannedDepartureUtc: Arrival.AddMinutes(60),
            TravelDurationToNextMinutes: null,
            EstimatedCost: null,
            IsMandatory: false,
            RecommendationReason: solverCode);

        GeneratedItineraryItemMapper.ToEntity(visit, isMandatory: false).RecommendationReason.Should().Be(shown);
    }

    [Theory]
    [InlineData("Mandatory location", "Điểm bạn đã chọn")]
    [InlineData("Suggested nearby location", "Vừa thời gian chuyến đi")]
    public void Detail_OfAVisitSavedWithASolverCode_ShowsTheVietnameseReason(string savedReason, string shown)
    {
        ReasonShownInDetail(savedReason).Should().Be(shown);
    }

    [Theory]
    [InlineData("Hợp sở thích của bạn · Gần lộ trình")]
    [InlineData("Tham quan cùng hướng dẫn viên")]
    public void Detail_KeepsAnyOtherReason(string savedReason)
    {
        ReasonShownInDetail(savedReason).Should().Be(savedReason);
    }

    private static string? ReasonShownInDetail(string savedReason)
    {
        var itinerary = Itinerary.CreateManual(1, "Edited trip", Itinerary.ActiveStatus, Arrival);
        itinerary.AddItem(ItineraryItem.CreateVisit(
            1,
            101,
            Arrival,
            Arrival.AddMinutes(60),
            false,
            0m,
            savedReason));

        return GetItineraryDetailQueryHandler.ToResponse(itinerary, true, 1).Items.Single().RecommendationReason;
    }
}