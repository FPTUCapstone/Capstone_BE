using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Detail;
using TripMate.Domain.Common;

namespace TripMate.Application.Features.PointsOfInterest.AdminDetail;

internal static class AdminPoiDetailReader
{
    public static async Task<AdminPoiDetailDto?> ReadAsync(
        IApplicationDbContext db,
        long poiId,
        CancellationToken cancellationToken)
    {
        var poi = await db.PointsOfInterest
            .AsNoTracking()
            .Where(p => p.Id == poiId)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.CategoryId,
                CategoryName = p.Category.Name,
                p.Description,
                p.Latitude,
                p.Longitude,
                p.Address,
                p.IndoorOutdoor,
                p.OpeningHoursStatus,
                p.AverageVisitDurationMinutes,
                p.HasShelter,
                p.Status,
                p.CreatedAtUtc,
                p.UpdatedAtUtc,
                p.PhoneNumber,
                p.WebsiteUrl,
                p.VisitTips,
                p.GoogleMapsUrl,
                p.GooglePlaceId,
                p.SourceUrl,
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (poi is null)
        {
            return null;
        }

        var openingHours = await db.PoiOpeningHours
            .AsNoTracking()
            .Where(h => h.PointOfInterestId == poiId)
            .OrderBy(h => h.DayOfWeek)
            .Select(h => new PoiOpeningHourDto(h.DayOfWeek, h.OpenTime, h.CloseTime, h.IsClosed))
            .ToListAsync(cancellationToken);

        var openingBreaks = await db.PoiOpeningBreaks
            .AsNoTracking()
            .Where(pause => pause.PointOfInterestId == poiId)
            .OrderBy(pause => pause.DayOfWeek)
            .Select(pause => new PoiOpeningBreakDto(pause.DayOfWeek, pause.BreakStart, pause.BreakEnd))
            .ToListAsync(cancellationToken);

        var tagIds = await db.PoiTags
            .AsNoTracking()
            .Where(mapping => mapping.PointOfInterestId == poiId)
            .Select(mapping => mapping.TagId)
            .OrderBy(tagId => tagId)
            .ToListAsync(cancellationToken);

        var photos = await db.PoiPhotos
            .AsNoTracking()
            .Where(photo => photo.PointOfInterestId == poiId)
            .OrderBy(photo => photo.SortOrder)
            .ThenBy(photo => photo.Id)
            .Select(photo => new PoiPhotoDto(photo.Id, photo.Url, photo.Caption, photo.SortOrder))
            .ToListAsync(cancellationToken);

        var hasProviderLink = await db.ProviderPoiLinks
            .AsNoTracking()
            .AnyAsync(link => link.PointOfInterestId == poiId, cancellationToken);
        var commercialServiceCount = await db.CommercialServices
            .AsNoTracking()
            .CountAsync(service => service.PoiId == poiId, cancellationToken);

        var routeIds = await PoiReferenceSnapshot.ActiveRoutes(db, poiId)
            .Select(route => route.Id)
            .OrderBy(id => id)
            .ToListAsync(cancellationToken);
        var snapshot = await PoiReferenceSnapshot.ReadAsync(db, poiId, routeIds, cancellationToken);
        var references = new AdminPoiReferencesDto(
            snapshot.ItineraryIds.Count,
            snapshot.RouteIds.Count,
            snapshot.BookingIds.Count,
            snapshot.ItineraryIds.Count > 0 || snapshot.RouteIds.Count > 0 || snapshot.BookingIds.Count > 0,
            snapshot.CreateToken(poiId));

        return new AdminPoiDetailDto(
            poi.Id,
            poi.Name,
            poi.CategoryId,
            poi.CategoryName,
            poi.Description,
            poi.Latitude,
            poi.Longitude,
            poi.Address,
            poi.IndoorOutdoor,
            poi.AverageVisitDurationMinutes,
            poi.HasShelter,
            poi.Status,
            openingHours,
            tagIds,
            poi.CreatedAtUtc,
            poi.UpdatedAtUtc,
            new AdminPoiCommercialLinksDto(hasProviderLink, commercialServiceCount),
            references,
            photos,
            poi.PhoneNumber,
            poi.WebsiteUrl,
            poi.VisitTips,
            poi.GoogleMapsUrl,
            poi.GooglePlaceId,
            PoiGoogleMaps.FromSource(poi.SourceUrl),
            poi.OpeningHoursStatus,
            openingBreaks);
    }
}