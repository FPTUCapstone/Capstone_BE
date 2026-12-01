using FluentAssertions;

using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Operator.Tours.Common;

public sealed class TourItineraryWarningEvaluatorTests
{
    // 2026-11-01 is a Sunday (DayOfWeek 0); day 2 is Monday (1).
    private static readonly DateOnly Sunday = new(2026, 11, 1);

    private static TourItineraryItemFact Item(int day, int sequence, long poi, string? time, int stay = 60) =>
        new(day, sequence, poi, time is null ? null : TimeOnly.Parse(time), stay);

    private static PoiOpeningHoursFact Open(long poi, byte day, string open, string close) =>
        new(poi, day, TimeOnly.Parse(open), TimeOnly.Parse(close), false);

    [Fact]
    public void Evaluate_FlagsEveryRepeatOfAPoiButNotTheFirstVisit()
    {
        var warnings = TourItineraryWarningEvaluator.Evaluate(
            [Item(1, 1, 5, null), Item(1, 2, 6, null), Item(2, 1, 5, null), Item(2, 2, 5, null)], null, []);

        warnings.Should().BeEquivalentTo([
            new OperatorTourWarningDto("duplicate_poi", 2, 1, 5),
            new OperatorTourWarningDto("duplicate_poi", 2, 2, 5),
        ]);
    }

    [Fact]
    public void Evaluate_WithinOpeningHours_HasNoWarning()
    {
        TourItineraryWarningEvaluator.Evaluate(
            [Item(1, 1, 5, "09:00", 120)], Sunday, [Open(5, 0, "08:00", "17:00")]).Should().BeEmpty();
    }

    [Theory]
    [InlineData("07:30", 60)]   // starts before opening
    [InlineData("16:30", 60)]   // stay runs past closing
    public void Evaluate_OutsideOpeningHours_Warns(string time, int stay)
    {
        TourItineraryWarningEvaluator.Evaluate(
            [Item(1, 1, 5, time, stay)], Sunday, [Open(5, 0, "08:00", "17:00")])
            .Should().ContainSingle().Which.Code.Should().Be("outside_opening_hours");
    }

    [Fact]
    public void Evaluate_ClosedDay_Warns()
    {
        TourItineraryWarningEvaluator.Evaluate(
            [Item(1, 1, 5, "09:00")], Sunday, [new PoiOpeningHoursFact(5, 0, null, null, true)])
            .Should().ContainSingle().Which.Code.Should().Be("poi_closed_on_day");
    }

    [Fact]
    public void Evaluate_UsesTheDayOfTheItineraryDay_NotTheDepartureDay()
    {
        // Day 2 falls on Monday; the POI is only open on Sunday, so Monday has no data.
        TourItineraryWarningEvaluator.Evaluate(
            [Item(2, 1, 5, "09:00")], Sunday, [Open(5, 0, "08:00", "17:00")])
            .Should().ContainSingle().Which.Code.Should().Be("opening_hours_unknown");
    }

    [Fact]
    public void Evaluate_WithoutAPlannedTimeOrDeparture_DoesNotInventAnOpeningHoursJudgement()
    {
        TourItineraryWarningEvaluator.Evaluate([Item(1, 1, 5, null)], Sunday, []).Should().BeEmpty();
        TourItineraryWarningEvaluator.Evaluate([Item(1, 1, 5, "09:00")], null, []).Should().BeEmpty();
    }

    [Theory]
    [InlineData(120, "08:00", 60, "09:15", true, 15, 105)]   // Case 1: need 120, have 15 -> shortfall 105
    [InlineData(120, "08:00", 60, "11:00", false, 180, 0)]   // exact slack > required -> no warning
    [InlineData(120, "08:00", 60, "10:59", true, 119, 1)]    // Case 3: need 120, have 119 -> shortfall 1
    [InlineData(120, "08:00", 60, "11:01", false, 121, 0)]   // Case 4: need 120, have 121 -> no warning
    public void Evaluate_TravelTimeBoundaries_MatchExactMinutesWithoutArbitraryBuffer(
        int requiredMinutes, string startA, int stayA, string startB, bool expectWarning, int expectedAvailable, int expectedShortfall)
    {
        // Note: 08:00 + 60m = 09:00. To have 120m available, startB = 11:00; 119m = 10:59; 121m = 11:01.
        var items = new[]
        {
            new TourItineraryItemFact(1, 1, 10, TimeOnly.Parse(startA), stayA, PoiName: "Stop A"),
            new TourItineraryItemFact(1, 2, 20, TimeOnly.Parse(startB), 60, PoiName: "Stop B"),
        };
        var legs = new Dictionary<TourLegKey, TourLegTravelResolution>
        {
            [new TourLegKey(1, 1, 2)] = new(TourLegResolutionStatus.Resolved, requiredMinutes, TourWarningDurationSources.Catalog),
        };

        var warnings = TourItineraryWarningEvaluator.Evaluate(items, null, [], TransportMode.Car, legs);

        if (expectWarning)
        {
            var warning = warnings.Should().ContainSingle(w => w.Code == TourItineraryWarningCodes.InsufficientTravelTime).Subject;
            warning.DayNo.Should().Be(1);
            warning.SequenceNo.Should().Be(1);
            warning.TargetSequenceNo.Should().Be(2);
            warning.PoiId.Should().Be(10);
            warning.TargetPoiId.Should().Be(20);
            warning.FromPoiName.Should().Be("Stop A");
            warning.ToPoiName.Should().Be("Stop B");
            warning.TransportMode.Should().Be("Car");
            warning.RequiredTravelMinutes.Should().Be(requiredMinutes);
            warning.AvailableMinutes.Should().Be(expectedAvailable);
            warning.ShortfallMinutes.Should().Be(expectedShortfall);
            warning.DurationSource.Should().Be("Catalog");
        }
        else
        {
            warnings.Should().BeEmpty();
        }
    }

    [Fact]
    public void Evaluate_ExactEquality120AvailableFor120Required_EmitsNoWarning()
    {
        var items = new[]
        {
            new TourItineraryItemFact(1, 1, 10, new TimeOnly(8, 0), 60, PoiName: "A"),
            new TourItineraryItemFact(1, 2, 20, new TimeOnly(11, 0), 60, PoiName: "B"),
        };
        var legs = new Dictionary<TourLegKey, TourLegTravelResolution>
        {
            [new TourLegKey(1, 1, 2)] = new(TourLegResolutionStatus.Resolved, 120, TourWarningDurationSources.Mapbox),
        };

        TourItineraryWarningEvaluator.Evaluate(items, null, [], TransportMode.Car, legs).Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_StayDurationAtA_AndEarlierStartAtB_ProduceNegativeAvailableMinutesWithoutMidnightWrap()
    {
        // Case 5 & 6 & 15: A starts 23:30 with stay 60m -> leaves at 24:30 same day. B starts 00:15 -> -1455m, never wrapped!
        var items = new[]
        {
            new TourItineraryItemFact(1, 1, 10, new TimeOnly(23, 30), 60, PoiName: "Late A"),
            new TourItineraryItemFact(1, 2, 20, new TimeOnly(0, 15), 30, PoiName: "Earlier B"),
        };
        var legs = new Dictionary<TourLegKey, TourLegTravelResolution>
        {
            [new TourLegKey(1, 1, 2)] = new(TourLegResolutionStatus.Resolved, 15, TourWarningDurationSources.Mapbox),
        };

        var warning = TourItineraryWarningEvaluator.Evaluate(items, null, [], TransportMode.Walking, legs)
            .Should().ContainSingle(w => w.Code == TourItineraryWarningCodes.InsufficientTravelTime).Subject;

        warning.AvailableMinutes.Should().Be(-1455);
        warning.ShortfallMinutes.Should().Be(1470);
    }

    [Fact]
    public void Evaluate_MultiDayOvernightTransition_AndSingleStopTour_EmitNoTravelTimeWarnings()
    {
        // Case 15 & 16: Day 1 ends at 22:00 + 60m; Day 2 starts at 08:00 -> overnight gap is skipped.
        var multiDay = new[]
        {
            new TourItineraryItemFact(1, 1, 10, new TimeOnly(22, 0), 60),
            new TourItineraryItemFact(2, 1, 20, new TimeOnly(8, 0), 60),
        };
        var legs = new Dictionary<TourLegKey, TourLegTravelResolution>();

        TourItineraryWarningEvaluator.Evaluate(multiDay, null, [], TransportMode.Car, legs).Should().BeEmpty();
        TourItineraryWarningEvaluator.Evaluate([multiDay[0]], null, [], TransportMode.Car, legs).Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_MissingPlannedTimeOrMissingTransportMode_YieldsTravelTimeUnverifiable()
    {
        var missingTime = new[]
        {
            new TourItineraryItemFact(1, 1, 10, null, 60, PoiName: "A"),
            new TourItineraryItemFact(1, 2, 20, new TimeOnly(10, 0), 60, PoiName: "B"),
        };
        var missingMode = new[]
        {
            new TourItineraryItemFact(1, 1, 10, new TimeOnly(8, 0), 60, PoiName: "A"),
            new TourItineraryItemFact(1, 2, 20, new TimeOnly(10, 0), 60, PoiName: "B"),
        };
        var legs = new Dictionary<TourLegKey, TourLegTravelResolution>();

        var timeWarn = TourItineraryWarningEvaluator.Evaluate(missingTime, null, [], TransportMode.Car, legs)
            .Should().ContainSingle().Subject;
        timeWarn.Code.Should().Be(TourItineraryWarningCodes.TravelTimeUnverifiable);
        timeWarn.Reason.Should().Be(TourWarningReasons.MissingPlannedTime);

        var modeWarn = TourItineraryWarningEvaluator.Evaluate(missingMode, null, [], null, legs)
            .Should().ContainSingle().Subject;
        modeWarn.Code.Should().Be(TourItineraryWarningCodes.TravelTimeUnverifiable);
        modeWarn.Reason.Should().Be(TourWarningReasons.MissingTransportMode);
        modeWarn.AvailableMinutes.Should().Be(60);
    }
}