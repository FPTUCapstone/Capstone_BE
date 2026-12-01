using FluentAssertions;

using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Application.Features.Operator.Tours.Warnings;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Operator.Tours.Common;

public sealed class TourWarningBoundaryTests
{
    [Fact]
    public void Preview_NullItinerary_IsValidationFailure()
    {
        var result = new EvaluateTourItineraryWarningsCommandValidator()
            .Validate(new EvaluateTourItineraryWarningsCommand(null!));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Preview_NullStop_IsValidationFailure()
    {
        var result = new EvaluateTourItineraryWarningsCommandValidator()
            .Validate(new EvaluateTourItineraryWarningsCommand([null!]));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Preview_DayOutsideTourDuration_IsValidationFailure()
    {
        var result = new EvaluateTourItineraryWarningsCommandValidator().Validate(
            new EvaluateTourItineraryWarningsCommand(
                [new EvaluateTourItineraryStopRequest(2, 1, 10, new TimeOnly(8, 0), 60)], DurationDays: 1));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_LargeStayAndRouteDuration_PreserveNegativeSlackAndPositiveShortfall()
    {
        var warnings = TourItineraryWarningEvaluator.Evaluate(
            [
                new TourItineraryItemFact(1, 1, 10, new TimeOnly(23, 0), int.MaxValue),
                new TourItineraryItemFact(1, 2, 20, new TimeOnly(0, 0), 60),
            ], null, [], TransportMode.Car,
            new Dictionary<TourLegKey, TourLegTravelResolution>
            {
                [new TourLegKey(1, 1, 2)] = new(TourLegResolutionStatus.Resolved, int.MaxValue),
            });

        var warning = warnings.Should().ContainSingle().Subject;
        Convert.ToInt64(warning.AvailableMinutes).Should().Be(-(long)int.MaxValue - 1380);
        Convert.ToInt64(warning.ShortfallMinutes).Should().Be(2L * int.MaxValue + 1380);
    }

    [Fact]
    public void Evaluate_DateBeyondSupportedCalendar_ReportsUnknownOpeningHours()
    {
        var warnings = TourItineraryWarningEvaluator.Evaluate(
            [new TourItineraryItemFact(int.MaxValue, 1, 10, new TimeOnly(8, 0), 60)],
            new DateOnly(2026, 11, 30), []);

        warnings.Should().ContainSingle().Which.Code.Should().Be(TourItineraryWarningCodes.OpeningHoursUnknown);
    }
}
