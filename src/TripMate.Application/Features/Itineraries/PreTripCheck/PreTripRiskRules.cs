using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.PreTripCheck;

/// <summary>One risk on one stop of a pre-trip check (TM-234 spec §5).</summary>
public sealed record PreTripRiskDto(string Code, string Severity, string Text);

/// <summary>
/// TM-234 per-stop risk rules. The storm threshold is the Warning rule of <see cref="WeatherTipRules"/> (spec P4);
/// the closure rule never guesses: a day without opening hours is not flagged (spec P5).
/// </summary>
public static class PreTripRiskRules
{
    public const string WarningSeverity = WeatherTipRules.WarningSeverity;

    public const string StormCode = "pre_trip.storm";
    public const string PoiInactiveCode = "pre_trip.poi_inactive";
    public const string PoiClosedCode = "pre_trip.poi_closed";

    public const string StormText = "Dự báo có dông hoặc mưa to trong giờ ghé điểm ngoài trời này";
    public const string PoiInactiveText = "Điểm này hiện đã ngừng hoạt động";
    public const string PoiClosedText = "Điểm này có thể đóng cửa vào giờ bạn đến";

    public const string TimeZoneId = "Asia/Ho_Chi_Minh";

    /// <summary>Vietnam has no daylight saving, so a fixed offset is the same as <see cref="TimeZoneId"/>.</summary>
    public static readonly TimeSpan LocalOffset = TimeSpan.FromHours(7);

    public static bool IsStorm(IEnumerable<HourlyForecast> hours)
    {
        ArgumentNullException.ThrowIfNull(hours);
        return hours.Any(hour => hour.Thunderstorm || hour.RainMmPerHour >= WeatherTipRules.StormRainMmPerHour);
    }

    public static PreTripRiskDto Storm() => new(StormCode, WarningSeverity, StormText);

    /// <summary>
    /// <c>Inactive</c> when the POI no longer operates; <c>Closed</c> when that weekday's opening hours do not cover
    /// the whole visit; <c>null</c> when the visit fits or the hours for that day are unknown.
    /// Opening hours never cross midnight (<see cref="PoiOpeningHour"/> requires open &lt; close), so a visit that
    /// leaves on a later local day than it arrives is past closing time.
    /// </summary>
    public static PreTripRiskDto? Closure(
        PointOfInterestStatus status,
        IEnumerable<PoiOpeningHour> openingHours,
        DateTimeOffset arrivalUtc,
        DateTimeOffset departureUtc)
    {
        ArgumentNullException.ThrowIfNull(openingHours);
        if (status == PointOfInterestStatus.Inactive)
        {
            return new PreTripRiskDto(PoiInactiveCode, WarningSeverity, PoiInactiveText);
        }

        var arrival = arrivalUtc.ToOffset(LocalOffset);
        var departure = (departureUtc > arrivalUtc ? departureUtc : arrivalUtc).ToOffset(LocalOffset);
        var day = openingHours.FirstOrDefault(hours => hours.DayOfWeek == (byte)arrival.DayOfWeek);
        if (day is null)
        {
            return null;
        }

        if (day.IsClosed)
        {
            return Closed();
        }

        if (day.OpenTime is not { } open || day.CloseTime is not { } close)
        {
            return null;
        }

        var leavesLaterDay = departure.Date > arrival.Date;
        var outside = TimeOnly.FromTimeSpan(arrival.TimeOfDay) < open
            || TimeOnly.FromTimeSpan(arrival.TimeOfDay) >= close
            || leavesLaterDay
            || TimeOnly.FromTimeSpan(departure.TimeOfDay) > close;
        return outside ? Closed() : null;
    }

    private static PreTripRiskDto Closed() => new(PoiClosedCode, WarningSeverity, PoiClosedText);
}