using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.Create;

/// <summary>The lunch break of one weekday in the Staff POI form (UC-52 batch D, B1).</summary>
public sealed record PoiOpeningBreakInput(int? DayOfWeek, TimeOnly? BreakStart, TimeOnly? BreakEnd)
{
    public const string InvalidMessage =
        "Each break needs an open day, at most one per day, and must lie strictly inside that day's hours.";

    /// <summary>Every break is complete, one per day and strictly inside the hours of an open day.</summary>
    public static bool FitHours(
        IReadOnlyCollection<PoiOpeningBreakInput>? breaks,
        IReadOnlyCollection<CreatePoiOpeningHourInput>? hours)
    {
        if (breaks is null || breaks.Count == 0)
        {
            return true;
        }

        if (breaks.Any(pause => pause is null
                || pause.DayOfWeek is null or < 0 or > 6
                || pause.BreakStart is null
                || pause.BreakEnd is null
                || pause.BreakStart >= pause.BreakEnd)
            || breaks.Select(pause => pause.DayOfWeek).Distinct().Count() != breaks.Count)
        {
            return false;
        }

        return breaks.All(pause =>
            hours?.FirstOrDefault(day => day?.DayOfWeek == pause.DayOfWeek)
                is { IsClosed: false, OpenTime: { } open, CloseTime: { } close }
            && pause.BreakStart > open
            && pause.BreakEnd < close);
    }

    public PoiOpeningBreakValue ToValue() =>
        new(checked((byte)DayOfWeek!.Value), BreakStart!.Value, BreakEnd!.Value);
}