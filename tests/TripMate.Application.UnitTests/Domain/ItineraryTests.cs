using FluentAssertions;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Domain;

public class ItineraryTests
{
    [Fact]
    public void CreateCspGenerated_WithNewSchedulingRequest_AttachesRequestAndItemsAsGraph()
    {
        var createdAt = new DateTimeOffset(2026, 10, 20, 1, 0, 0, TimeSpan.Zero);
        var request = SchedulingRequest.Create(
            42,
            Guid.Parse("2e962d31-cef4-43d5-aec4-b71a285d8eaa"),
            new string('a', 64),
            createdAt,
            "Asia/Ho_Chi_Minh",
            16.0544m,
            108.2022m,
            16.0471m,
            108.2068m,
            null,
            true,
            480,
            TransportMode.Motorbike,
            10m,
            null,
            "[]",
            RestPreference.Auto,
            createdAt);

        var itinerary = Itinerary.CreateCspGenerated(
            request,
            "Generated itinerary - 20 Oct 2026",
            createdAt,
            createdAt.AddHours(8));
        var rest = ItineraryItem.CreateRest(
            1,
            createdAt.AddHours(3),
            createdAt.AddHours(3.5),
            "Free/rest time");

        itinerary.AddItem(rest);

        itinerary.SourceType.Should().Be(Itinerary.CspGeneratedSourceType);
        itinerary.Status.Should().Be(Itinerary.DraftStatus);
        itinerary.Version.Should().Be(1);
        itinerary.SchedulingRequest.Should().BeSameAs(request);
        itinerary.Items.Should().ContainSingle().Which.Should().BeSameAs(rest);
        rest.Itinerary.Should().BeSameAs(itinerary);
    }

    [Fact]
    public void RecordGenerationProvenance_StoresHowTheScheduleWasProduced()
    {
        var itinerary = CreateCspItinerary();

        itinerary.RecordGenerationProvenance("heuristic_fallback_csp_time_limit", "WeightedUtility", false, true);

        itinerary.SolverOutcome.Should().Be("heuristic_fallback_csp_time_limit");
        itinerary.ObjectiveMode.Should().Be("WeightedUtility");
        itinerary.SearchCompleted.Should().BeFalse();
        itinerary.TimeOfDayRefined.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RecordGenerationProvenance_RejectsAMissingOutcome(string outcome)
    {
        var record = () => CreateCspItinerary().RecordGenerationProvenance(outcome, null, null, false);

        record.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void RecordGenerationProvenance_RejectsOverlongValues()
    {
        var itinerary = CreateCspItinerary();

        var longOutcome = () => itinerary.RecordGenerationProvenance(
            new string('a', Itinerary.SolverOutcomeMaxLength + 1), null, null, false);
        var longMode = () => itinerary.RecordGenerationProvenance(
            "csp", new string('a', Itinerary.ObjectiveModeMaxLength + 1), null, false);

        longOutcome.Should().Throw<ArgumentException>();
        longMode.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void RecordBoundaryLegs_StoresApproachAndReturnMetricsIncludingZeroAndNullDistance()
    {
        var itinerary = CreateCspItinerary();

        itinerary.RecordBoundaryLegs(
            initialDurationMinutes: 11,
            initialDistanceMeters: 4520,
            returnDurationMinutes: 0,
            returnDistanceMeters: null);

        itinerary.InitialTravelDurationMinutes.Should().Be(11);
        itinerary.InitialTravelDistanceMeters.Should().Be(4520);
        itinerary.ReturnTravelDurationMinutes.Should().Be(0);
        itinerary.ReturnTravelDistanceMeters.Should().BeNull();
        itinerary.InitialBoundaryLeg.Should().Be(new Itinerary.BoundaryLeg(11, 4520));
        itinerary.ReturnBoundaryLeg.Should().Be(new Itinerary.BoundaryLeg(0, null));

        itinerary.RecordBoundaryLegs(null, null);

        itinerary.InitialTravelDurationMinutes.Should().BeNull();
        itinerary.InitialTravelDistanceMeters.Should().BeNull();
        itinerary.ReturnTravelDurationMinutes.Should().BeNull();
        itinerary.ReturnTravelDistanceMeters.Should().BeNull();
        itinerary.InitialBoundaryLeg.Should().BeNull();
        itinerary.ReturnBoundaryLeg.Should().BeNull();
    }

    [Theory]
    [InlineData(-1, 100, 10, 1000)]
    [InlineData(10, -1, 10, 1000)]
    [InlineData(10, 100, -1, 1000)]
    [InlineData(10, 100, 10, -1)]
    public void RecordBoundaryLegs_RejectsNegativeValues(
        int? initMin, int? initMeters, int? retMin, int? retMeters)
    {
        var record = () => CreateCspItinerary().RecordBoundaryLegs(initMin, initMeters, retMin, retMeters);

        record.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(null, 500, 10, 1000)]
    [InlineData(10, 1000, null, 500)]
    public void RecordBoundaryLegs_RejectsDistanceWithoutDuration(
        int? initMin, int? initMeters, int? retMin, int? retMeters)
    {
        var record = () => CreateCspItinerary().RecordBoundaryLegs(initMin, initMeters, retMin, retMeters);

        record.Should().Throw<ArgumentException>();
    }

    private static Itinerary CreateCspItinerary()
    {
        var createdAt = new DateTimeOffset(2026, 10, 20, 1, 0, 0, TimeSpan.Zero);
        var request = SchedulingRequest.Create(
            42,
            Guid.Parse("7c7e7a5e-3f0c-4a64-9b8e-3cb2d7f2a1d1"),
            new string('b', 64),
            createdAt,
            "Asia/Ho_Chi_Minh",
            16.0544m,
            108.2022m,
            16.0471m,
            108.2068m,
            null,
            true,
            480,
            TransportMode.Motorbike,
            10m,
            null,
            "[]",
            RestPreference.Auto,
            createdAt);
        return Itinerary.CreateCspGenerated(request, "Generated itinerary", createdAt, createdAt.AddHours(8));
    }
}