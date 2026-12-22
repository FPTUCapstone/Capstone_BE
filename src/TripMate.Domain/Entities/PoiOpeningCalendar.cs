namespace TripMate.Domain.Entities;

/// <summary>One open interval of a local day, [<see cref="Open"/>, <see cref="Close"/>).</summary>
public readonly record struct OpeningInterval(TimeOnly Open, TimeOnly Close);

/// <summary>What one source says about a day: closed, or open from <see cref="Open"/> to <see cref="Close"/>.</summary>
public readonly record struct OpeningDay(bool IsClosed, TimeOnly? Open, TimeOnly? Close)
{
    public static OpeningDay Closed => new(true, null, null);

    public static OpeningDay OpenBetween(TimeOnly open, TimeOnly close) => new(false, open, close);
}

/// <summary>
/// The open intervals of one day, in order: none (closed), one, or two around a break. A value type, so the planner
/// asks it in its inner loops without allocating.
/// </summary>
public readonly struct OpeningIntervals : IEquatable<OpeningIntervals>
{
    private readonly OpeningInterval _first;
    private readonly OpeningInterval _second;

    private OpeningIntervals(int count, OpeningInterval first, OpeningInterval second)
    {
        Count = count;
        _first = first;
        _second = second;
    }

    public static OpeningIntervals Closed => default;

    public int Count { get; }

    public OpeningInterval this[int index] => index switch
    {
        0 when Count > 0 => _first,
        1 when Count > 1 => _second,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    public static OpeningIntervals One(OpeningInterval interval) => new(1, interval, default);

    public static OpeningIntervals Two(OpeningInterval first, OpeningInterval second) => new(2, first, second);

    public OpeningInterval[] ToArray() => Count switch
    {
        0 => [],
        1 => [_first],
        _ => [_first, _second],
    };

    public bool Equals(OpeningIntervals other) =>
        Count == other.Count && _first == other._first && _second == other._second;

    public override bool Equals(object? obj) => obj is OpeningIntervals other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Count, _first, _second);
}

/// <summary>
/// The one rule for the open intervals of a place on a local date (UC-52 batch D, B4): a special day wins; otherwise
/// the weekday hours, split by that weekday's break. Every "is it open then" answer goes through it, so the planner, the
/// pre-trip check and the POI page never disagree.
/// </summary>
public static class PoiOpeningCalendar
{
    /// <param name="weekday">The weekday hours of that date, or null when the weekday has no entry.</param>
    /// <param name="lunchBreak">The weekday break, or null.</param>
    /// <param name="special">The special day of that date, or null.</param>
    /// <returns>
    /// Null when nothing is known for the date (no special day and no weekday entry); an empty list when it is closed;
    /// otherwise the open intervals in order.
    /// </returns>
    public static OpeningIntervals? IntervalsOn(
        OpeningDay? weekday,
        (TimeOnly Start, TimeOnly End)? lunchBreak,
        OpeningDay? special)
    {
        if (special is { } day)
        {
            return Open(day) is { } hours ? OpeningIntervals.One(hours) : OpeningIntervals.Closed;
        }

        if (weekday is not { } regular)
        {
            return null;
        }

        if (Open(regular) is not { } open)
        {
            return OpeningIntervals.Closed;
        }

        if (lunchBreak is not { } pause || pause.Start <= open.Open || pause.End >= open.Close || pause.End <= pause.Start)
        {
            return OpeningIntervals.One(open);
        }

        return OpeningIntervals.Two(
            new OpeningInterval(open.Open, pause.Start),
            new OpeningInterval(pause.End, open.Close));
    }

    private static OpeningInterval? Open(OpeningDay day) =>
        !day.IsClosed && day.Open is { } open && day.Close is { } close && open < close
            ? new OpeningInterval(open, close)
            : null;
}