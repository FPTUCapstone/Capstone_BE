namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>
/// The earliest special day a POI loader still reads (UC-52 batch D): yesterday in UTC, so every Vietnam date a plan,
/// a pre-trip check or a POI page can meet today is included. Older special days are history.
/// </summary>
internal static class RecentSpecialDays
{
    public static DateOnly Cutoff() => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
}