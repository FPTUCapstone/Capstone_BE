using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Search;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.GetInput;

public sealed class GetSchedulingRequestInputQueryHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider? dateTimeProvider = null)
    : IRequestHandler<GetSchedulingRequestInputQuery, Result<SchedulingRequestInput>>
{
    public async Task<Result<SchedulingRequestInput>> Handle(
        GetSchedulingRequestInputQuery query,
        CancellationToken cancellationToken)
    {
        var request = await dbContext.SchedulingRequests
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == query.SchedulingRequestId && item.TravelerUserId == query.TravelerUserId,
                cancellationToken);
        if (request is null)
        {
            // The same answer for a request of someone else, so ids cannot be probed.
            return Result.Failure<SchedulingRequestInput>(
                GetSchedulingRequestInputQuery.NotFoundCode,
                "Không tìm thấy thông tin lập lịch của lịch trình này.");
        }

        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZoneId);
        var trip = request.TripId is { } tripId
            ? await dbContext.Trips.AsNoTracking().SingleOrDefaultAsync(item => item.Id == tripId, cancellationToken)
            : null;
        var days = trip is null
            ? [request]
            : await dbContext.SchedulingRequests
                .AsNoTracking()
                .Where(item => item.TripId == trip.Id)
                .OrderBy(item => item.DayNo)
                .ToListAsync(cancellationToken);
        var first = days[0];
        var last = days[^1];

        var chosenIds = (JsonSerializer.Deserialize<long[]>(trip?.MandatoryPoiIdsJson ?? request.MandatoryPoiIdsJson) ?? [])
            .Distinct()
            .ToArray();
        var endPoiId = last.EndPointOfInterestId;
        var lodgingId = trip?.LodgingPoiId;
        long[] placeIds =
        [
            .. chosenIds,
            .. endPoiId is { } end ? [end] : Array.Empty<long>(),
            .. lodgingId is { } lodging ? [lodging] : Array.Empty<long>(),
        ];
        var places = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Include(poi => poi.Category)
            .Include(poi => poi.OpeningHours)
            .Where(poi => poi.Status == PointOfInterestStatus.Active && placeIds.Contains(poi.Id))
            .ToDictionaryAsync(poi => poi.Id, cancellationToken);
        var explorationCandidates = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(poi => poi.Status == PointOfInterestStatus.Active
                && poi.Latitude == request.ExplorationLatitude
                && poi.Longitude == request.ExplorationLongitude)
            .OrderBy(poi => poi.Id)
            .Select(poi => new { poi.Id, poi.Name })
            .ToListAsync(cancellationToken);
        // Places can share a point; the one the traveler also chose is the likely area.
        var exploration = explorationCandidates.FirstOrDefault(poi => chosenIds.Contains(poi.Id))
            ?? explorationCandidates.FirstOrDefault();

        var today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(dateTimeProvider?.UtcNow ?? DateTimeOffset.UtcNow, timeZone).DateTime);
        var chosen = chosenIds
            .Where(places.ContainsKey)
            .Select(id => ToSelectable(places[id], (byte)today.DayOfWeek))
            .ToArray();

        SchedulingInputLocation? Place(long? id) =>
            id is { } value && places.TryGetValue(value, out var poi)
                ? new SchedulingInputLocation(poi.Latitude, poi.Longitude, poi.Name, poi.Id)
                : null;

        return Result.Success(new SchedulingRequestInput(
            request.Id,
            first.StartAtUtc,
            request.TimeZoneId,
            first.AvailableMinutes,
            new SchedulingInputLocation(first.StartLatitude, first.StartLongitude, first.StartLocationName, null),
            new SchedulingInputLocation(
                request.ExplorationLatitude, request.ExplorationLongitude, exploration?.Name, exploration?.Id),
            Place(endPoiId),
            last.ReturnToStart,
            request.TransportMode,
            request.SearchRadiusKm,
            trip is null ? request.BudgetVnd : trip.BudgetVnd,
            request.RestPreference,
            request.LunchBreak,
            chosen,
            chosenIds.Length - chosen.Length,
            trip is null
                ? null
                : new SchedulingTripInput(
                    trip.Title,
                    days.Select(day => ToTripDay(day, timeZone)).ToArray(),
                    Place(lodgingId))));
    }

    private static SchedulingTripDay ToTripDay(SchedulingRequest day, TimeZoneInfo timeZone)
    {
        var start = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(day.StartAtUtc, timeZone).DateTime);
        return new SchedulingTripDay(start, start.AddMinutes(day.AvailableMinutes));
    }

    private static SelectablePoiDto ToSelectable(PointOfInterest poi, byte today)
    {
        var hours = poi.OpeningHours.FirstOrDefault(item => item.DayOfWeek == today);
        var open = hours is { IsClosed: false };
        return new SelectablePoiDto(
            poi.Id,
            poi.Name,
            poi.Category.Name,
            poi.Address,
            poi.Latitude,
            poi.Longitude,
            poi.AverageVisitDurationMinutes,
            poi.EstimatedVisitCost,
            poi.OpeningHours.Count > 0,
            poi.HasShelter,
            open ? hours!.OpenTime : null,
            open ? hours!.CloseTime : null,
            hours?.IsClosed,
            poi.OpeningHoursStatus);
    }
}