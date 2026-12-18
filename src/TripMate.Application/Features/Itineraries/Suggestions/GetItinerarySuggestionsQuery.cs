using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.ExternalReviews;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.Suggestions;

/// <summary>
/// Places the traveler can add to or swap into the current itinerary. <c>Food</c> suggests restaurants to
/// insert after <see cref="AfterItemId"/>; <c>Replace</c> suggests places of the same category as the stop
/// <see cref="ReplaceItemId"/>. Each suggestion is scheduled first (nothing saved) to tell whether it fits.
/// <see cref="IndoorOnly"/> (TM-234, <c>Replace</c> only) swaps the same-category rule for "Indoor and reviewed",
/// the bad-weather alternative: any sightseeing category, never food or accommodation.
/// </summary>
public sealed record GetItinerarySuggestionsQuery(
    long ItineraryId,
    long TravelerUserId,
    string Kind,
    long? AfterItemId,
    long? ReplaceItemId,
    bool IndoorOnly = false)
    : IRequest<Result<ItinerarySuggestionsDto>>
{
    public const string KindFood = "Food";
    public const string KindReplace = "Replace";
    public const string KindFill = "Fill";
    public static readonly string[] AllowedKinds = [KindFood, KindReplace, KindFill];

    /// <summary>Nearest places scheduled per request; the best are returned.</summary>
    public const int CandidatesToEvaluate = 10;

    public const int MaxSuggestions = 5;
}

/// <summary>
/// For <c>Fill</c> only: <see cref="TravelPace"/> is the traveler's pace, <see cref="PaceStopLimit"/> the places per day
/// it allows and <see cref="PaceStopCount"/> the sightseeing places already planned (food stops do not count), so the
/// client can say the day is already full for that pace before it offers more places.
/// </summary>
public sealed record ItinerarySuggestionsDto(
    long ItineraryId,
    string Kind,
    decimal SearchRadiusKm,
    IReadOnlyList<ItinerarySuggestionDto> Items,
    int? SpareMinutes = null,
    string? TravelPace = null,
    int? PaceStopCount = null,
    int? PaceStopLimit = null);

/// <summary>
/// <see cref="FitsItinerary"/> is null when routing was unavailable and only straight-line distance is known.
/// <see cref="DetourMinutes"/> is how much longer the whole trip becomes (negative when it gets shorter).
/// <see cref="UnfitPoiId"/> is the stop that breaks: this place, or a later stop it pushes past closing time.
/// A null <see cref="UnfitReason"/> with <c>FitsItinerary = false</c> means the cause could not be pinned down.
/// </summary>
public sealed record ItinerarySuggestionDto(
    long PoiId,
    string Name,
    string? Category,
    string? ThumbnailUrl,
    string? Address,
    CostKind CostKind,
    decimal? EstimatedCost,
    int? DistanceFromPreviousMeters,
    int? DetourMinutes,
    string DistanceSource,
    DateTimeOffset? EstimatedArrival,
    bool? OpenAtArrival,
    string? ClosesAt,
    bool? FitsItinerary,
    string? UnfitReason,
    long? UnfitPoiId,
    int? OverflowMinutes,
    decimal? OverflowVnd,
    TripadvisorRating? Tripadvisor,
    int? InsertIndex = null,
    int? StayDurationMinutes = null);

public static class SuggestionDistanceSources
{
    public const string Road = "Road";
    public const string StraightLine = "StraightLine";
}