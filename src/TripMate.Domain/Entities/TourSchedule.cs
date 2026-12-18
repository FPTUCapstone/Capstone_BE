using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/// <summary>
/// Read model for a dated tour departure stored in commerce.TourSchedules.
/// </summary>
public class TourSchedule : BaseEntity
{
    public const int MeetingPointMaxLength = 500;

    private TourSchedule()
    {
    }

    public long TourId { get; private set; }

    public Tour Tour { get; private set; } = null!;

    public DateTimeOffset StartAtUtc { get; private set; }

    public DateTimeOffset EndAtUtc { get; private set; }

    public string? MeetingPoint { get; private set; }

    public decimal? MeetingLatitude { get; private set; }

    public decimal? MeetingLongitude { get; private set; }

    public int TotalCapacity { get; private set; }

    public int MinimumCapacity { get; private set; }

    public DateTimeOffset? RegistrationDeadlineAtUtc { get; private set; }

    public decimal? AdultPrice { get; private set; }

    public decimal? ChildPrice { get; private set; }

    public decimal? InfantPrice { get; private set; }

    public int ReservedCapacity { get; private set; }

    public TourScheduleStatus Status { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public static TourSchedule Create(DateTimeOffset startAtUtc, DateTimeOffset endAtUtc,
        string? meetingPoint, int totalCapacity, DateTimeOffset createdAtUtc,
        int minimumCapacity = 1, DateTimeOffset? registrationDeadlineAtUtc = null,
        decimal? adultPrice = null, decimal? childPrice = null, decimal? infantPrice = null,
        decimal? meetingLatitude = null, decimal? meetingLongitude = null)
    {
        if (endAtUtc <= startAtUtc) throw new ArgumentOutOfRangeException(nameof(endAtUtc));
        if (totalCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(totalCapacity));
        if (minimumCapacity <= 0 || minimumCapacity > totalCapacity)
            throw new ArgumentOutOfRangeException(nameof(minimumCapacity));
        if (registrationDeadlineAtUtc.HasValue && registrationDeadlineAtUtc >= startAtUtc)
            throw new ArgumentOutOfRangeException(nameof(registrationDeadlineAtUtc));
        if (adultPrice is <= 0 || childPrice is < 0 || infantPrice is < 0)
            throw new ArgumentOutOfRangeException(nameof(adultPrice));
        if (HasFraction(adultPrice) || HasFraction(childPrice) || HasFraction(infantPrice))
            throw new ArgumentOutOfRangeException(nameof(adultPrice), "Prices must be whole VND amounts.");
        var normalizedMeetingPoint = string.IsNullOrWhiteSpace(meetingPoint) ? null : meetingPoint.Trim();
        if (normalizedMeetingPoint?.Length > MeetingPointMaxLength)
            throw new ArgumentOutOfRangeException(nameof(meetingPoint));
        if (meetingLatitude.HasValue != meetingLongitude.HasValue)
            throw new ArgumentException("Meeting coordinates must be provided together.");
        var schedule = new TourSchedule
        {
            StartAtUtc = startAtUtc.ToUniversalTime(),
            EndAtUtc = endAtUtc.ToUniversalTime(),
            MeetingPoint = normalizedMeetingPoint,
            TotalCapacity = totalCapacity,
            MinimumCapacity = minimumCapacity,
            RegistrationDeadlineAtUtc = registrationDeadlineAtUtc?.ToUniversalTime(),
            AdultPrice = adultPrice,
            ChildPrice = childPrice,
            InfantPrice = infantPrice,
            ReservedCapacity = 0,
            Status = TourScheduleStatus.Scheduled,
            CreatedAtUtc = createdAtUtc.ToUniversalTime(),
        };
        if (meetingLatitude.HasValue)
            schedule.SetVerifiedMeetingCoordinates(meetingLatitude.Value, meetingLongitude!.Value);
        return schedule;
    }

    internal void AttachTo(Tour tour)
    {
        Tour = tour ?? throw new ArgumentNullException(nameof(tour));
    }

    /// <summary>
    /// Updates this schedule's own fields in place from a matched proposed schedule
    /// (<c>Tour.ApplyPendingChange</c>, TM-82). <see cref="BaseEntity.Id"/> and
    /// <see cref="ReservedCapacity"/> (the sold-slot counter) are never touched here — the caller
    /// has already matched <paramref name="proposed"/> to this row by id, and the point of this
    /// method is precisely to preserve both while every other field moves to the proposed value.
    /// </summary>
    internal void ApplyProposedFields(TourSchedule proposed)
    {
        ArgumentNullException.ThrowIfNull(proposed);
        StartAtUtc = proposed.StartAtUtc;
        EndAtUtc = proposed.EndAtUtc;
        MeetingPoint = proposed.MeetingPoint;
        MeetingLatitude = proposed.MeetingLatitude;
        MeetingLongitude = proposed.MeetingLongitude;
        TotalCapacity = proposed.TotalCapacity;
        MinimumCapacity = proposed.MinimumCapacity;
        RegistrationDeadlineAtUtc = proposed.RegistrationDeadlineAtUtc;
        AdultPrice = proposed.AdultPrice;
        ChildPrice = proposed.ChildPrice;
        InfantPrice = proposed.InfantPrice;
    }

    /// <summary>
    /// BR-63 effective-price policy (UC-27): Adult uses this schedule's override or the tour's
    /// BasePrice; Child/Infant use their own override or fall back to the resolved Adult price.
    /// Null on Child/Infant means "no override", never "not permitted" — an age or
    /// allowed-participant-type rule must be modelled separately, not inferred from this method.
    /// </summary>
    public decimal GetEffectivePrice(ParticipantType participantType, decimal tourBasePrice)
    {
        var effectiveAdultPrice = AdultPrice ?? tourBasePrice;
        return participantType switch
        {
            ParticipantType.Adult => effectiveAdultPrice,
            ParticipantType.Child => ChildPrice ?? effectiveAdultPrice,
            ParticipantType.Infant => InfantPrice ?? effectiveAdultPrice,
            _ => throw new ArgumentOutOfRangeException(nameof(participantType)),
        };
    }

    public int RemainingCapacity => TotalCapacity - ReservedCapacity;

    /// <summary>Soft-reserves seats for a PendingPayment booking (UC-27). Caller must hold a
    /// row lock/serializable read first; this only re-asserts the invariant, it does not lock.</summary>
    public void ReserveCapacity(int participantCount)
    {
        if (participantCount <= 0) throw new ArgumentOutOfRangeException(nameof(participantCount));
        if (participantCount > RemainingCapacity)
            throw new InvalidOperationException("Not enough remaining capacity for this schedule.");
        ReservedCapacity += participantCount;
    }

    /// <summary>Releases seats previously soft-reserved by a cancelled or expired booking.</summary>
    public void ReleaseCapacity(int participantCount)
    {
        if (participantCount <= 0) throw new ArgumentOutOfRangeException(nameof(participantCount));
        if (participantCount > ReservedCapacity)
            throw new InvalidOperationException("Cannot release more capacity than is reserved for this schedule.");
        ReservedCapacity -= participantCount;
    }

    /// <summary>BR-154: bookings and payments close 72 hours before departure.</summary>
    public static readonly TimeSpan BookingCutoffBeforeDeparture = TimeSpan.FromHours(72);

    public DateTimeOffset BookingCutoffAtUtc => StartAtUtc - BookingCutoffBeforeDeparture;

    public bool IsWithinBookingCutoff(DateTimeOffset nowUtc) =>
        nowUtc.ToUniversalTime() >= BookingCutoffAtUtc;

    public bool IsOpenForBooking(DateTimeOffset nowUtc) =>
        Status == TourScheduleStatus.Scheduled &&
        (!RegistrationDeadlineAtUtc.HasValue || nowUtc < RegistrationDeadlineAtUtc.Value) &&
        nowUtc < StartAtUtc;

    public void SetVerifiedMeetingCoordinates(decimal latitude, decimal longitude)
    {
        if (latitude is < -90 or > 90) throw new ArgumentOutOfRangeException(nameof(latitude));
        if (longitude is < -180 or > 180) throw new ArgumentOutOfRangeException(nameof(longitude));
        MeetingLatitude = latitude;
        MeetingLongitude = longitude;
    }

    public void ReviewWeatherMeetingPoint(string meetingPoint, decimal latitude, decimal longitude)
    {
        if (string.IsNullOrWhiteSpace(meetingPoint))
            throw new ArgumentException("A meeting point name is required.", nameof(meetingPoint));
        var normalized = meetingPoint.Trim();
        if (normalized.Length > MeetingPointMaxLength)
            throw new ArgumentOutOfRangeException(nameof(meetingPoint));

        SetVerifiedMeetingCoordinates(latitude, longitude);
        MeetingPoint = normalized;
    }

    public bool CancelBeforeDeparture(DateTimeOffset nowUtc)
    {
        if (Status != TourScheduleStatus.Scheduled || nowUtc.ToUniversalTime() >= StartAtUtc)
            return false;

        Status = TourScheduleStatus.Cancelled;
        return true;
    }

    /// <summary>A departure that ran to its end is closed as Completed (Tour Completion Service).</summary>
    public bool MarkCompleted(DateTimeOffset nowUtc)
    {
        if (Status != TourScheduleStatus.Scheduled || nowUtc.ToUniversalTime() < EndAtUtc)
            return false;

        Status = TourScheduleStatus.Completed;
        return true;
    }

    /// <summary>Departure is guaranteed once paid/deposit-paid participants reach the minimum.</summary>
    public static bool IsGuaranteed(int committedParticipants, int minimumCapacity) =>
        committedParticipants >= Math.Max(1, minimumCapacity);

    public bool EmergencyStop(DateTimeOffset nowUtc)
    {
        DateTimeOffset now = nowUtc.ToUniversalTime();
        if (Status != TourScheduleStatus.Scheduled || now < StartAtUtc || now >= EndAtUtc)
            return false;

        Status = TourScheduleStatus.EmergencyStopped;
        return true;
    }

    private static bool HasFraction(decimal? price) => price.HasValue && price.Value != decimal.Truncate(price.Value);
}