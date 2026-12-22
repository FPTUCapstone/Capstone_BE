using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>A weekday break of a candidate: closed from <see cref="Start"/> to <see cref="End"/>.</summary>
public sealed record GenerationOpeningBreak(byte DayOfWeek, TimeOnly Start, TimeOnly End);

/// <summary>A special day of a candidate: closed when <see cref="OpenTime"/> is null, else its own hours.</summary>
public sealed record GenerationOpeningException(DateOnly Date, TimeOnly? OpenTime, TimeOnly? CloseTime);

/// <summary>
/// The open intervals of a candidate on a local date, by <see cref="PoiOpeningCalendar"/> (UC-52 batch D, B4). The
/// planner reads a weekday without hours as closed, so an unknown day has no interval here.
/// </summary>
public static class GenerationOpeningSchedule
{
    public static OpeningIntervals IntervalsOn(GenerationCandidate candidate, DateTime localDate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var date = DateOnly.FromDateTime(localDate);
        var dayOfWeek = (byte)date.DayOfWeek;

        OpeningDay? special = null;
        if (candidate.OpeningExceptions is { Count: > 0 } exceptions)
        {
            foreach (var exception in exceptions)
            {
                if (exception.Date == date)
                {
                    special = exception.OpenTime is { } open && exception.CloseTime is { } close
                        ? OpeningDay.OpenBetween(open, close)
                        : OpeningDay.Closed;
                    break;
                }
            }
        }

        OpeningDay? weekday = null;
        foreach (var hours in candidate.OpeningHours)
        {
            if (hours.DayOfWeek == dayOfWeek)
            {
                weekday = OpeningDay.OpenBetween(hours.OpenTime, hours.CloseTime);
                break;
            }
        }

        (TimeOnly, TimeOnly)? lunchBreak = null;
        if (candidate.OpeningBreaks is { Count: > 0 } breaks)
        {
            foreach (var pause in breaks)
            {
                if (pause.DayOfWeek == dayOfWeek)
                {
                    lunchBreak = (pause.Start, pause.End);
                    break;
                }
            }
        }

        return PoiOpeningCalendar.IntervalsOn(weekday, lunchBreak, special) ?? OpeningIntervals.Closed;
    }
}