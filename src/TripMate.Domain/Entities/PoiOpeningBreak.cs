namespace TripMate.Domain.Entities;

/// <summary>
/// The lunch break of one weekday (UC-52 batch D, B1): the place is closed from <see cref="BreakStart"/> to
/// <see cref="BreakEnd"/>. At most one per weekday, strictly inside that day's open hours.
/// </summary>
public class PoiOpeningBreak
{
    private PoiOpeningBreak()
    {
    }

    public long PointOfInterestId { get; private set; }

    public byte DayOfWeek { get; private set; }

    public TimeOnly BreakStart { get; private set; }

    public TimeOnly BreakEnd { get; private set; }

    public PointOfInterest PointOfInterest { get; private set; } = null!;

    public static PoiOpeningBreak Create(byte dayOfWeek, TimeOnly breakStart, TimeOnly breakEnd)
    {
        Validate(dayOfWeek, breakStart, breakEnd);
        return new PoiOpeningBreak { DayOfWeek = dayOfWeek, BreakStart = breakStart, BreakEnd = breakEnd };
    }

    internal void Update(TimeOnly breakStart, TimeOnly breakEnd)
    {
        Validate(DayOfWeek, breakStart, breakEnd);
        BreakStart = breakStart;
        BreakEnd = breakEnd;
    }

    internal static void Validate(byte dayOfWeek, TimeOnly breakStart, TimeOnly breakEnd)
    {
        if (dayOfWeek > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(dayOfWeek), "Day must be between 0 and 6.");
        }

        if (breakStart >= breakEnd)
        {
            throw new ArgumentException("A break must end after it starts.");
        }
    }

    internal void AttachTo(PointOfInterest pointOfInterest)
    {
        PointOfInterest = pointOfInterest ?? throw new ArgumentNullException(nameof(pointOfInterest));
    }
}