using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Itineraries.Delete;

/// <summary>
/// The owner deletes a draft itinerary with every version of it. An itinerary past the draft stage, or one that a
/// trip, booking, group, review or pre-trip check points at, is never deleted.
/// </summary>
public sealed record DeleteDraftItineraryCommand(long ItineraryId, long TravelerUserId) : IRequest<Result>;