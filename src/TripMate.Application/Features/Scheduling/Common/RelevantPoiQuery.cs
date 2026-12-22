using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Geo;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Common;

internal static class RelevantPoiQuery
{
    /// <summary>What <c>CreateSchedulingRequestCommandHandler.ToCandidate</c> and the planning rules read from a place.</summary>
    public static IQueryable<PointOfInterest> WithPlanningIncludes(this IQueryable<PointOfInterest> pois) => pois
        .AsNoTracking()
        .AsSplitQuery()
        .Include(poi => poi.Category)
        .Include(poi => poi.OpeningHours)
        .Include(poi => poi.OpeningBreaks)
        // Only the special days a plan can still meet; a day before yesterday is history (UC-52 batch D).
        .Include(poi => poi.OpeningExceptions.Where(exception => exception.Date >= RecentSpecialDays.Cutoff()))
        .Include(poi => poi.PoiTags)
        .ThenInclude(mapping => mapping.Tag);

    public static IQueryable<PointOfInterest> WithPlanningDetails(
        this IQueryable<PointOfInterest> pois,
        decimal explorationLatitude,
        decimal explorationLongitude,
        decimal searchRadiusKm,
        IEnumerable<long> mandatoryPoiIds,
        long? endPoiId)
    {
        var bounds = LocationBounds.From(
            explorationLatitude,
            explorationLongitude,
            (int)Math.Ceiling(searchRadiusKm));
        long[] mandatoryIds = mandatoryPoiIds.Distinct().ToArray();

        return pois
            .WithPlanningIncludes()
            .Where(poi => poi.Status == PointOfInterestStatus.Active
                && ((poi.Latitude >= bounds.MinimumLatitude
                    && poi.Latitude <= bounds.MaximumLatitude
                    && poi.Longitude >= bounds.MinimumLongitude
                    && poi.Longitude <= bounds.MaximumLongitude)
                    || mandatoryIds.Contains(poi.Id)
                    || (endPoiId.HasValue && poi.Id == endPoiId.Value)));
    }
}