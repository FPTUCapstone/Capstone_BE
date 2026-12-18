using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Itineraries.FillPrompt;

/// <summary>
/// UC-10 fill prompt: the Traveler answered the spare-time prompt ("Add" or "No"), so no device asks again for this
/// draft until an edit frees time or the draft is regenerated.
/// </summary>
public sealed record CloseFillPromptCommand(long ItineraryId, long TravelerUserId) : IRequest<Result>;