using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.Common;

/// <summary>
/// Pure calculator for Vietnam-time opening state.
/// Uses fixed UTC+07:00 offset (Asia/Ho_Chi_Minh).
/// Sunday = day 0. Open when: openTime &lt;= localTime &lt; closeTime.
/// Missing day or isClosed=true → closed.
/// </summary>
public static class PoiOpeningState
{
    private static readonly TimeSpan VietnamUtcOffset = TimeSpan.FromHours(7);

    /// <summary>
    /// Determines whether a POI is currently open based on its opening hours DTOs
    /// and the current UTC time converted to Vietnam time (UTC+07:00).
    /// </summary>
    public static bool IsOpenNow(
        IEnumerable<PoiOpeningHourDto> openingHours,
        DateTimeOffset utcNow)
    {
        var (vietnamDay, vietnamTime) = GetVietnamDayAndTime(utcNow);

        foreach (var hours in openingHours)
        {
            if (hours.DayOfWeek != vietnamDay)
            {
                continue;
            }

            if (hours.IsClosed)
            {
                return false;
            }

            return hours.OpenTime.HasValue
                && hours.CloseTime.HasValue
                && hours.OpenTime.Value <= vietnamTime
                && vietnamTime < hours.CloseTime.Value;
        }

        // No entry for this day → closed
        return false;
    }

    /// <summary>
    /// Determines whether a POI is currently open based on its opening hours entities
    /// and the current UTC time converted to Vietnam time (UTC+07:00).
    /// </summary>
    public static bool IsOpenNow(
        IEnumerable<PoiOpeningHour> openingHours,
        DateTimeOffset utcNow) =>
        IsOpenNow(
            openingHours.Select(h => new PoiOpeningHourDto(h.DayOfWeek, h.OpenTime, h.CloseTime, h.IsClosed)),
            utcNow);

    /// <summary>
    /// Whether the place is open now and whether it is on its lunch break, by <see cref="PoiOpeningCalendar"/>
    /// (UC-52 batch D, B6): a special day of today wins, otherwise today's hours split by the break. A day without
    /// hours is closed, as <see cref="IsOpenNow(IEnumerable{PoiOpeningHourDto}, DateTimeOffset)"/> reads it.
    /// </summary>
    public static (bool IsOpen, bool IsOnBreak) StateNow(
        IEnumerable<PoiOpeningHourDto> openingHours,
        IEnumerable<PoiOpeningBreakDto> openingBreaks,
        IEnumerable<(DateOnly Date, bool IsClosed, TimeOnly? OpenTime, TimeOnly? CloseTime)> specialDays,
        DateTimeOffset utcNow)
    {
        var (day, time) = GetVietnamDayAndTime(utcNow);
        var today = DateOnly.FromDateTime(utcNow.ToOffset(VietnamUtcOffset).Date);
        var hours = openingHours.FirstOrDefault(item => item.DayOfWeek == day);
        var pause = openingBreaks.FirstOrDefault(item => item.DayOfWeek == day);
        var special = specialDays.Where(item => item.Date == today).Select(item => (OpeningDay?)(item.IsClosed
                ? OpeningDay.Closed
                : new OpeningDay(false, item.OpenTime, item.CloseTime)))
            .FirstOrDefault();
        OpeningDay? weekday = hours is null ? null : new OpeningDay(hours.IsClosed, hours.OpenTime, hours.CloseTime);
        var intervals = PoiOpeningCalendar.IntervalsOn(
            weekday,
            pause is null ? null : (pause.BreakStart, pause.BreakEnd),
            special) ?? OpeningIntervals.Closed;

        var isOpen = false;
        for (var index = 0; index < intervals.Count; index++)
        {
            isOpen |= time >= intervals[index].Open && time < intervals[index].Close;
        }

        var isOnBreak = special is null
            && intervals.Count == 2
            && time >= intervals[0].Close
            && time < intervals[1].Open;
        return (isOpen, isOnBreak);
    }

    /// <summary>
    /// Converts a UTC timestamp to Vietnam local day-of-week (Sunday=0)
    /// and time-of-day. The returned day uses the POI schema convention:
    /// 0=Sunday, 1=Monday, ..., 6=Saturday.
    /// </summary>
    public static (byte Day, TimeOnly Time) GetVietnamDayAndTime(DateTimeOffset utcNow)
    {
        var vietnamDateTime = utcNow.ToOffset(VietnamUtcOffset);
        var vietnamDay = vietnamDateTime.DayOfWeek switch
        {
            System.DayOfWeek.Sunday => (byte)0,
            System.DayOfWeek.Monday => (byte)1,
            System.DayOfWeek.Tuesday => (byte)2,
            System.DayOfWeek.Wednesday => (byte)3,
            System.DayOfWeek.Thursday => (byte)4,
            System.DayOfWeek.Friday => (byte)5,
            System.DayOfWeek.Saturday => (byte)6,
            _ => throw new ArgumentOutOfRangeException(),
        };
        var vietnamTime = TimeOnly.FromTimeSpan(vietnamDateTime.TimeOfDay);

        return (vietnamDay, vietnamTime);
    }
}