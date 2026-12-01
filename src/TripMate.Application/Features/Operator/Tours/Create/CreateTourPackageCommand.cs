using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.Create;

public sealed record CreateTourItineraryItemRequest(int DayNo, int SequenceNo, long PoiId,
    TimeOnly? PlannedTime, int StayDurationMinutes, string? Notes,
    bool? IsRequiredForWeather = null,
    TransportMode? TransportModeToNext = null);

public sealed record CreateTourScheduleRequest(DateTimeOffset StartAtUtc, DateTimeOffset EndAtUtc,
    string? MeetingPoint, int TotalCapacity, int MinimumCapacity = 1,
    DateTimeOffset? RegistrationDeadlineAtUtc = null, decimal? AdultPrice = null,
    decimal? ChildPrice = null, decimal? InfantPrice = null,
    decimal? MeetingLatitude = null, decimal? MeetingLongitude = null);

public sealed record CreateTourPackageCommand(string Title, string Description, int? CategoryId,
    decimal BasePrice, int DurationDays,
    IReadOnlyList<long> DestinationIds, long CancellationPolicyTemplateId,
    string? Inclusions, string? Exclusions,
    IReadOnlyList<CreateTourItineraryItemRequest> ItineraryItems,
    IReadOnlyList<CreateTourScheduleRequest> Schedules,
    Guid IdempotencyKey = default,
    string? TimeZoneId = null,
    string? Highlights = null,
    string? TravellerRequirements = null,
    long? SourceTourId = null,
    bool AllowDeposit = false,
    decimal? DepositPercent = null,
    int? BalanceDueDaysBeforeDeparture = null,
    TransportMode? TransportMode = null)
    : IRequest<Result<CreateTourPackageResponse>>;

public sealed record CreateTourPackageResponse(long TourId, string Status, int VersionNo = 1)
{
    public IReadOnlyList<OperatorTourWarningDto> Warnings { get; init; } = [];
}