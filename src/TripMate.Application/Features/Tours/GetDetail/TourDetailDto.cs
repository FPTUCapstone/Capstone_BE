namespace TripMate.Application.Features.Tours.GetDetail;

/// <summary>
/// Public tour detail (UC-26). Identity values are strings so 64-bit ids survive JSON clients;
/// prices are whole VND. Never serialize entities: every field here is an explicit allow-list entry.
/// </summary>
public sealed record TourDetailDto(
    string TourId,
    string Title,
    string? Description,
    string Destination,
    IReadOnlyList<string> Destinations,
    int DurationDays,
    long BasePrice,
    string Currency,
    TourDetailOperatorDto Operator,
    IReadOnlyList<TourDetailImageDto> Images,
    string? Inclusions,
    string? Exclusions,
    TourDetailCancellationPolicyDto CancellationPolicy,
    IReadOnlyList<TourDetailItineraryDayDto> Itinerary,
    IReadOnlyList<TourDetailScheduleDto> Schedules,
    bool HasBookableSchedule,
    TourDetailRatingDto Rating,
    IReadOnlyList<TourDetailPublishedReviewDto> Reviews,
    DateTime AsOfUtc)
{
    public string? Category { get; init; }

    public string? Highlights { get; init; }

    public string? TravellerRequirements { get; init; }

    public string TimeZoneId { get; init; } = TripMate.Domain.Entities.Tour.DefaultTimeZoneId;

    public bool AllowDeposit { get; init; }

    public decimal? DepositPercent { get; init; }

    public int? BalanceDueDaysBeforeDeparture { get; init; }
}

/// <summary>Only the company name and contact phone are public; nothing else about the operator.</summary>
public sealed record TourDetailOperatorDto(string Name, string? ContactPhone);

public sealed record TourDetailImageDto(string Url, string AltText, string? Caption, bool IsPrimary);

public sealed record TourDetailCancellationRuleDto(int DaysBeforeDeparture, decimal CancellationFeePercent);

public sealed record TourDetailCancellationPolicyDto(IReadOnlyList<TourDetailCancellationRuleDto> Rules);

public sealed record TourDetailPoiDto(
    string PoiId,
    string Name,
    string? Address,
    decimal Latitude,
    decimal Longitude);

public sealed record TourDetailItineraryItemDto(
    int SequenceNo,
    TourDetailPoiDto Poi,
    string? PlannedTime,
    int StayDurationMinutes,
    string? Notes);

public sealed record TourDetailItineraryDayDto(int DayNo, IReadOnlyList<TourDetailItineraryItemDto> Items);

/// <summary>
/// One future departure. <c>RemainingSlots</c> and <c>AvailabilityStatus</c> are a snapshot at
/// <c>AsOfUtc</c>, not a reservation (BR-59).
/// </summary>
public sealed record TourDetailScheduleDto(
    string ScheduleId,
    DateTime StartAtUtc,
    DateTime EndAtUtc,
    string? MeetingPoint,
    DateTime? RegistrationDeadlineAtUtc,
    long AdultPrice,
    long? ChildPrice,
    long? InfantPrice,
    int? RemainingSlots,
    string AvailabilityStatus,
    bool Bookable)
{
    public int MinimumCapacity { get; init; } = 1;

    /// <summary>
    /// True once paid or deposit-paid participants reach <see cref="MinimumCapacity"/>: the
    /// operator has the group it needs, so the Traveler can plan around this date.
    /// </summary>
    public bool IsDepartureGuaranteed { get; init; }

    /// <summary>Participants still needed before the departure is guaranteed (0 once it is).</summary>
    public int ParticipantsNeededForGuarantee { get; init; }

    public decimal? MeetingLatitude { get; init; }

    public decimal? MeetingLongitude { get; init; }

    public string? BookingBlockedReason { get; init; }
}

public sealed record TourDetailRatingDto(decimal? Average, int Count);

/// <summary>Explicit public allow-list. DisplayName is the review's stored privacy choice.</summary>
public sealed record TourDetailPublishedReviewDto(
    string ReviewId, string DisplayName, byte Rating, string Title, string Content,
    DateTime CreatedAtUtc, DateTime UpdatedAtUtc);
