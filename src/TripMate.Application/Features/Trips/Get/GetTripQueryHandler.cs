using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Trips.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Trips.Get;

public sealed class GetTripQueryHandler(IApplicationDbContext dbContext)
    : IRequestHandler<GetTripQuery, Result<TripResponse>>
{
    public Task<Result<TripResponse>> Handle(GetTripQuery query, CancellationToken cancellationToken) =>
        ReadAsync(dbContext, query.TripId, query.TravelerUserId, cancellationToken);

    /// <summary>The same view answers the query, the creation and its replay.</summary>
    internal static async Task<Result<TripResponse>> ReadAsync(
        IApplicationDbContext dbContext,
        long tripId,
        long travelerUserId,
        CancellationToken cancellationToken)
    {
        var trip = await dbContext.Trips
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == tripId, cancellationToken);
        if (trip is null)
        {
            return NotFound();
        }

        var isOwner = trip.TravelerUserId == travelerUserId;
        // Members of the trip's active group read it; only the owner changes it.
        if (!isOwner && !await dbContext.TravelGroups.AnyAsync(
                group => group.TripId == tripId
                    && group.Status == TravelGroupStatus.Active
                    && group.GroupMembers.Any(member =>
                        member.UserId == travelerUserId
                        && member.Status == GroupMemberStatus.Active),
                cancellationToken))
        {
            return Result.Failure<TripResponse>(
                TripErrorCodes.AccessDenied,
                "You do not have access to this trip.");
        }

        if (trip.Status != TripStatus.Completed)
        {
            return NotFound();
        }

        var requests = await dbContext.SchedulingRequests
            .AsNoTracking()
            .Where(request => request.TripId == tripId)
            .OrderBy(request => request.DayNo)
            .ToListAsync(cancellationToken);
        var requestIds = requests.Select(request => (long?)request.Id).ToArray();
        var versions = await dbContext.Itineraries
            .AsNoTracking()
            .Include(itinerary => itinerary.Items)
            .Where(itinerary => requestIds.Contains(itinerary.SchedulingRequestId))
            .ToListAsync(cancellationToken);

        var days = new List<TripDayDto>(requests.Count);
        var visited = new HashSet<long>();
        foreach (var request in requests)
        {
            var current = versions
                .Where(itinerary => itinerary.SchedulingRequestId == request.Id)
                .OrderByDescending(itinerary => itinerary.Version)
                .ThenByDescending(itinerary => itinerary.Id)
                .FirstOrDefault();
            if (current is null)
            {
                continue;
            }

            var visits = current.Items
                .Where(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId.HasValue)
                .Select(item => item.PointOfInterestId!.Value)
                .ToArray();
            visited.UnionWith(visits);
            var finished = current.Status != Itinerary.CancelledStatus
                && await ItineraryNavigationLock.IsRouteFinishedAsync(dbContext, request.Id, cancellationToken);
            var timeZone = TimeZoneInfo.FindSystemTimeZoneById(trip.TimeZoneId);
            days.Add(new TripDayDto(
                request.DayNo!.Value,
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(request.StartAtUtc, timeZone).DateTime),
                current.Id,
                request.Id,
                finished ? Itinerary.CompletedStatus : current.Status,
                current.ValidFromUtc,
                current.ValidToUtc,
                ItineraryOverflowDto.From(current, request).LateMinutes,
                current.Items.Sum(item => item.EstimatedCost ?? 0m),
                visits.Length));
        }

        var unplacedIds = (JsonSerializer.Deserialize<long[]>(trip.MandatoryPoiIdsJson) ?? [])
            .Where(id => !visited.Contains(id))
            .ToArray();
        var namedIds = unplacedIds.ToList();
        if (trip.LodgingPoiId is { } lodgingId)
        {
            namedIds.Add(lodgingId);
        }

        var names = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(poi => namedIds.Contains(poi.Id))
            .ToDictionaryAsync(poi => poi.Id, poi => poi.Name, cancellationToken);
        TripPlaceDto Place(long id) => new(id, names.GetValueOrDefault(id) ?? string.Empty);

        return Result.Success(new TripResponse(
            trip.Id,
            trip.Title,
            trip.StartDate,
            trip.DayCount,
            trip.TimeZoneId,
            trip.BudgetVnd,
            trip.LodgingPoiId is { } id ? Place(id) : null,
            days,
            unplacedIds.Select(Place).ToArray(),
            isOwner));
    }

    private static Result<TripResponse> NotFound() =>
        Result.Failure<TripResponse>(TripErrorCodes.NotFound, "The trip was not found.");
}