using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.Get;

public sealed record GetOperatorTourQuery(long TourId) : IRequest<Result<OperatorTourDetailDto>>;

public static class WeatherReadinessIssueCodes
{
    public const string StopClassificationMissing = "weather_stop_classification_missing";
    public const string MeetingCoordinatesMissing = "weather_meeting_coordinates_missing";
}

public sealed record OperatorTourDetailDto(
    long Id,
    string Title,
    string Destination,
    string Description,
    int? CategoryId,
    decimal BasePrice,
    int DurationDays,
    int VersionNo,
    string Status,
    string? RejectionReason,
    string? Inclusions,
    string? Exclusions,
    IReadOnlyList<OperatorTourDestinationDto> Destinations,
    long? CancellationPolicyTemplateId,
    IReadOnlyList<OperatorTourCancellationRuleDto> CancellationPolicyRules,
    IReadOnlyList<OperatorTourItineraryItemDto> ItineraryItems,
    IReadOnlyList<OperatorTourDepartureDto> Departures)
{
    /// <summary>Number of active media items; computed by the server, never client-provided.</summary>
    public DateTimeOffset? SubmittedAtUtc { get; init; }

    public DateTimeOffset? PublishedAtUtc { get; init; }

    public string? SubmissionNote { get; init; }

    public int MediaCount { get; init; }

    public bool HasPrimaryImage { get; init; }

    /// <summary>True only when the tour is editable and no review blocker remains.</summary>
    public bool CanSubmitForReview { get; init; }

    /// <summary>Stable codes from <c>TourReviewBlockers</c>; empty when the prerequisites are met.</summary>
    public IReadOnlyList<string> ReviewBlockers { get; init; } = [];

    /// <summary>Non-blocking itinerary feasibility warnings computed by the server.</summary>
    public IReadOnlyList<OperatorTourWarningDto> Warnings { get; init; } = [];

    public string TimeZoneId { get; init; } = TripMate.Domain.Entities.Tour.DefaultTimeZoneId;

    public TransportMode? TransportMode { get; init; }

    public string? Highlights { get; init; }

    public string? TravellerRequirements { get; init; }

    public bool AllowDeposit { get; init; }

    public decimal? DepositPercent { get; init; }

    public int? BalanceDueDaysBeforeDeparture { get; init; }

    public IReadOnlyList<OperatorTourVersionDto> Versions { get; init; } = [];

    public IReadOnlyList<string> WeatherReadinessIssues { get; init; } = [];
}

public sealed record OperatorTourVersionDto(
    long TourId,
    int VersionNo,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? PublishedAtUtc,
    string? RejectionReason);

public sealed record OperatorTourDestinationDto(long DestinationId, string Name);

public sealed record OperatorTourCancellationRuleDto(int DaysBeforeDeparture, decimal CancellationFeePercent);

public sealed record OperatorTourItineraryItemDto(
    int DayNo,
    int SequenceNo,
    long PoiId,
    TimeOnly? PlannedTime,
    int StayDurationMinutes,
    string? Notes)
{
    public string? PoiName { get; init; }

    public bool? IsRequiredForWeather { get; init; }

    public TransportMode? TransportModeToNext { get; init; }
}

public sealed record OperatorTourDepartureDto(
    long Id,
    DateTimeOffset StartAtUtc,
    DateTimeOffset EndAtUtc,
    string? MeetingPoint,
    int MinimumCapacity,
    int TotalCapacity,
    int ReservedCapacity,
    DateTimeOffset? RegistrationDeadlineAtUtc,
    decimal? AdultPrice,
    decimal? ChildPrice,
    decimal? InfantPrice,
    string Status)
{
    public decimal? MeetingLatitude { get; init; }

    public decimal? MeetingLongitude { get; init; }

    public bool WeatherReady { get; init; }

    public bool IsCompleted { get; init; }
}