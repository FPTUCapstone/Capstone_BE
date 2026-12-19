using System.Globalization;
using System.Text.RegularExpressions;

namespace TripMate.Application.Features.Itineraries.Common;

/// <summary>
/// The title a traveler reads where BE writes text for them (a shared itinerary, a support-chat answer). Generated
/// itineraries are stored with the sentinel <c>Generated itinerary - …</c>; Web and Mobile recognise that exact text and
/// build a route title from it, so the stored value stays. Everything BE shows by itself goes through here
/// (UC-10 QA 2026-12-18, BUG-13).
/// </summary>
public static partial class ItineraryTitle
{
    private const string TimeZoneId = "Asia/Ho_Chi_Minh";
    private const string GenericTitle = "Lịch trình";

    // The same pattern the clients use, so BE and clients agree on what counts as "generated".
    [GeneratedRegex(@"^Generated itinerary(?:\s*-\s*.+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GeneratedBoilerplate();

    /// <summary>
    /// <c>null</c> for a blank title (the caller keeps its own fallback). A generated title becomes
    /// <c>Lịch trình dd/MM/yyyy</c> (Vietnam date of <paramref name="startAt"/>), or just <c>Lịch trình</c> when the start
    /// is unknown. A title the traveler chose is returned trimmed and otherwise unchanged.
    /// </summary>
    public static string? ForDisplay(string? title, DateTimeOffset? startAt)
    {
        var trimmed = title?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (!GeneratedBoilerplate().IsMatch(trimmed))
        {
            return trimmed;
        }

        if (startAt is not { } start)
        {
            return GenericTitle;
        }

        var local = TimeZoneInfo.ConvertTime(start, TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId));
        return string.Create(CultureInfo.InvariantCulture, $"{GenericTitle} {local:dd/MM/yyyy}");
    }
}
