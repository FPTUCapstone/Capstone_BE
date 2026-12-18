using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Trips.Create;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Trips.Planning;

/// <summary>One day of a trip: its window, where it starts and ends, and how the end is stored on the request.</summary>
internal sealed record TripDayFrame(
    int DayNo,
    DateOnly Date,
    TimeOnly StartTime,
    DateTimeOffset StartAtUtc,
    int AvailableMinutes,
    RoutePoint Start,
    string? StartName,
    RoutePoint End,
    long? StoredEndPoiId,
    bool StoredReturnToStart);

internal static class TripDayLayout
{
    /// <summary>The days of the trip, per the table of spec section 5.1.</summary>
    public static IReadOnlyList<TripDayFrame> Build(
        CreateTripCommand command,
        TimeZoneInfo timeZone,
        PointOfInterest? lodging,
        PointOfInterest? endPoi)
    {
        var tripStart = new RoutePoint(
            Math.Round(command.StartLatitude, 6, MidpointRounding.AwayFromZero),
            Math.Round(command.StartLongitude, 6, MidpointRounding.AwayFromZero));
        var tripStartName = string.IsNullOrWhiteSpace(command.StartLocationName)
            ? null
            : command.StartLocationName.Trim();
        var frames = new List<TripDayFrame>(command.Days.Count);
        for (var index = 0; index < command.Days.Count; index++)
        {
            var hours = command.Days[index];
            var date = command.StartDate.AddDays(index);
            var local = date.ToDateTime(hours.Start);
            var startsAtLodging = lodging is not null && index > 0;
            var start = startsAtLodging ? new RoutePoint(lodging!.Latitude, lodging.Longitude) : tripStart;

            RoutePoint end;
            long? storedEndPoiId = null;
            var returnToStart = false;
            if (index == command.Days.Count - 1)
            {
                if (endPoi is not null)
                {
                    end = new RoutePoint(endPoi.Latitude, endPoi.Longitude, endPoi.Id);
                    storedEndPoiId = endPoi.Id;
                }
                else
                {
                    // Back to where the trip started; from a lodging TripDayEnd finds that point again.
                    end = tripStart;
                    returnToStart = true;
                }
            }
            else if (lodging is null || startsAtLodging)
            {
                end = start;
                returnToStart = true;
            }
            else
            {
                end = new RoutePoint(lodging.Latitude, lodging.Longitude, lodging.Id);
                storedEndPoiId = lodging.Id;
            }

            frames.Add(new TripDayFrame(
                index + 1,
                date,
                hours.Start,
                new DateTimeOffset(local, timeZone.GetUtcOffset(local)).ToUniversalTime(),
                (int)(hours.End - hours.Start).TotalMinutes,
                start,
                startsAtLodging ? lodging!.Name : tripStartName,
                end,
                storedEndPoiId,
                returnToStart));
        }

        return frames;
    }
}