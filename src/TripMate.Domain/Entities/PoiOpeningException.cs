namespace TripMate.Domain.Entities;

/// <summary>
/// A special day of a place (UC-52 batch D, B2): it replaces the weekday hours and break of <see cref="Date"/>.
/// Closed all day when <see cref="IsClosed"/>, otherwise open from <see cref="OpenTime"/> to <see cref="CloseTime"/>.
/// </summary>
public class PoiOpeningException
{
    public const int NoteMaxLength = 200;

    private PoiOpeningException()
    {
    }

    public long PointOfInterestId { get; private set; }

    public DateOnly Date { get; private set; }

    public bool IsClosed { get; private set; }

    public TimeOnly? OpenTime { get; private set; }

    public TimeOnly? CloseTime { get; private set; }

    public string? Note { get; private set; }

    public long UpdatedById { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public PointOfInterest PointOfInterest { get; private set; } = null!;

    public static PoiOpeningException Create(
        PointOfInterest pointOfInterest,
        DateOnly date,
        bool isClosed,
        TimeOnly? openTime,
        TimeOnly? closeTime,
        string? note,
        long updatedById,
        DateTimeOffset updatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(pointOfInterest);
        var exception = new PoiOpeningException
        {
            PointOfInterest = pointOfInterest,
            PointOfInterestId = pointOfInterest.Id,
            Date = date,
        };
        exception.Update(isClosed, openTime, closeTime, note, updatedById, updatedAtUtc);
        return exception;
    }

    public void Update(
        bool isClosed,
        TimeOnly? openTime,
        TimeOnly? closeTime,
        string? note,
        long updatedById,
        DateTimeOffset updatedAtUtc)
    {
        PoiOpeningHour.Validate((byte)Date.DayOfWeek, openTime, closeTime, isClosed);
        if (updatedById <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(updatedById));
        }

        var trimmed = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (trimmed?.Length > NoteMaxLength)
        {
            throw new ArgumentException($"A note has at most {NoteMaxLength} characters.", nameof(note));
        }

        IsClosed = isClosed;
        OpenTime = openTime;
        CloseTime = closeTime;
        Note = trimmed;
        UpdatedById = updatedById;
        UpdatedAtUtc = updatedAtUtc.ToUniversalTime();
    }

    public OpeningDay ToOpeningDay() =>
        IsClosed ? OpeningDay.Closed : OpeningDay.OpenBetween(OpenTime!.Value, CloseTime!.Value);
}