using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Geo;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;


namespace TripMate.Application.Features.PointsOfInterest.Search;

// currentUserService is optional so callers that never ask for favorites can build the handler directly.
public sealed class SearchSelectablePoisQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService? currentUserService = null)
    : IRequestHandler<SearchSelectablePoisQuery, Result<SelectablePoiSearchResult>>
{
    /// <summary>The collation of the name column: "hoi an" finds "Hội An". The address column keeps the database one.</summary>
    private const string SearchCollation = "Latin1_General_100_CI_AI";

    // Shorter queries without their spaces would match across unrelated words.
    private const int MinCompactQueryLength = 4;

    public async Task<Result<SelectablePoiSearchResult>> Handle(
        SearchSelectablePoisQuery request,
        CancellationToken cancellationToken)
    {
        var normalizedQuery = request.Query?.Trim();
        DistanceCalculation? distance = null;
        IQueryable<PointOfInterest> activePois = dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(poi => poi.Status == PointOfInterestStatus.Active);
        if (request.FavoritesOnly)
        {
            var travelerUserId = currentUserService?.UserId;
            if (!travelerUserId.HasValue)
            {
                return Result.Success(new SelectablePoiSearchResult([], request.Page, request.PageSize, 0, 0));
            }

            var favoritePoiIds = dbContext.PoiFavorites.AsNoTracking()
                .Where(favorite => favorite.TravelerUserId == travelerUserId.Value)
                .Select(favorite => favorite.PointOfInterestId);
            activePois = activePois.Where(poi => favoritePoiIds.Contains(poi.Id));
        }

        IQueryable<PointOfInterest> eligiblePois = activePois
            .Where(poi =>
                poi.OpeningHours.Any()
                && poi.SourceUrl != null
                && poi.VerifiedAtUtc != null);

        if (request.ExcludeAccommodation)
        {
            var stays = PlanningPoiEligibility.AccommodationPoiIds(dbContext);
            eligiblePois = eligiblePois.Where(poi => !stays.Contains(poi.Id));
        }

        if (request.ExcludeFoodAndDrink)
        {
            // The mandatory-stop picker hides restaurants: generation cannot place them at a meal time.
            var foodAliases = PoiCategoryNames.FoodAndDrinkAliases
                .Select(alias => alias.ToLowerInvariant()).ToArray();
            eligiblePois = eligiblePois.Where(poi => !foodAliases.Contains(poi.Category.Name.Trim().ToLower()));
        }

        // Hearted places the planner cannot use (a stay or restaurant the caller excluded, missing hours or
        // verification), so the client can say why they are missing. The name query is left out: it narrows
        // the list, it does not hide places.
        int? hiddenFavoriteCount = request.FavoritesOnly
            ? await activePois.CountAsync(cancellationToken) - await eligiblePois.CountAsync(cancellationToken)
            : null;

        // QA 2026-12-19 (F05): spaces and dashes do not count in names, so "sunworld" finds "Sun World".
        var compactQuery = normalizedQuery?
            .Replace(" ", string.Empty).Replace("-", string.Empty).Replace("–", string.Empty) ?? string.Empty;
        var matchPartOfName = compactQuery.Length >= MinCompactQueryLength;
        var wrappedQuery = "|" + compactQuery + "|";

        if (!string.IsNullOrEmpty(normalizedQuery))
        {
            eligiblePois = eligiblePois.Where(poi =>
                poi.Name.Contains(normalizedQuery)
                || (poi.Address != null
                    && EF.Functions.Collate(poi.Address, SearchCollation).Contains(normalizedQuery))
                || (matchPartOfName
                    && poi.Name.Replace(" ", "").Replace("-", "").Replace("–", "").Contains(compactQuery))
                || (compactQuery != "" && poi.SearchAliases != null
                    && (matchPartOfName
                        ? EF.Functions.Collate(poi.SearchAliases, SearchCollation)
                            .Replace(" ", "").Replace("-", "").Replace("–", "").Contains(compactQuery)
                        : ("|" + EF.Functions.Collate(poi.SearchAliases, SearchCollation)
                            .Replace(" ", "").Replace("-", "").Replace("–", "") + "|").Contains(wrappedQuery))));
        }

        if (request.Latitude.HasValue && request.Longitude.HasValue && !request.RadiusKm.HasValue)
        {
            // Favorites tab: rank by distance with no radius limit.
            distance = DistanceCalculation.Create(request.Latitude.Value, request.Longitude.Value, 0);
        }

        if (request.Latitude.HasValue && request.Longitude.HasValue && request.RadiusKm.HasValue)
        {
            var bounds = LocationBounds.From(request.Latitude.Value, request.Longitude.Value, request.RadiusKm.Value);
            distance = DistanceCalculation.Create(
                request.Latitude.Value,
                request.Longitude.Value,
                request.RadiusKm.Value);
            eligiblePois = eligiblePois.Where(poi =>
                poi.Latitude >= bounds.MinimumLatitude
                && poi.Latitude <= bounds.MaximumLatitude
                && poi.Longitude >= bounds.MinimumLongitude
                && poi.Longitude <= bounds.MaximumLongitude
                && ((double)(poi.Latitude - distance.Latitude) * distance.LatitudeKilometersPerDegree)
                    * ((double)(poi.Latitude - distance.Latitude) * distance.LatitudeKilometersPerDegree)
                   + ((double)(poi.Longitude - distance.Longitude) * distance.LongitudeKilometersPerDegree)
                    * ((double)(poi.Longitude - distance.Longitude) * distance.LongitudeKilometersPerDegree)
                   <= distance.RadiusSquared);
        }

        var totalCount = await eligiblePois.CountAsync(cancellationToken);
        var offset = checked((long)(request.Page - 1) * request.PageSize);
        // Places named like the query come first: "Sơn Trà" is also the address of every bar of that district, and those
        // would push "Chùa Linh Ứng Sơn Trà" off the first page.
        var rankByName = !string.IsNullOrEmpty(normalizedQuery);
        // The place known by exactly this name is first, then names like it, then other names, then addresses.
        var rankedPois = rankByName
            ? eligiblePois.OrderBy(poi =>
                compactQuery != ""
                    && (poi.Name.Replace(" ", "").Replace("-", "").Replace("–", "") == compactQuery
                        || (poi.SearchAliases != null
                            && ("|" + EF.Functions.Collate(poi.SearchAliases, SearchCollation)
                                .Replace(" ", "").Replace("-", "").Replace("–", "") + "|").Contains(wrappedQuery)))
                    ? 0
                    : poi.Name.Contains(normalizedQuery!)
                        ? 1
                        : matchPartOfName
                            && (poi.Name.Replace(" ", "").Replace("-", "").Replace("–", "").Contains(compactQuery)
                                || (poi.SearchAliases != null
                                    && EF.Functions.Collate(poi.SearchAliases, SearchCollation)
                                        .Replace(" ", "").Replace("-", "").Replace("–", "").Contains(compactQuery)))
                            ? 2
                            : 3)
            : eligiblePois.OrderBy(poi => 0);
        IOrderedQueryable<PointOfInterest> orderedPois;
        if (distance is not null)
        {
            orderedPois = rankedPois
                .ThenBy(poi =>
                    ((double)(poi.Latitude - distance.Latitude) * distance.LatitudeKilometersPerDegree)
                    * ((double)(poi.Latitude - distance.Latitude) * distance.LatitudeKilometersPerDegree)
                    + ((double)(poi.Longitude - distance.Longitude) * distance.LongitudeKilometersPerDegree)
                    * ((double)(poi.Longitude - distance.Longitude) * distance.LongitudeKilometersPerDegree))
                .ThenBy(poi => poi.Name)
                .ThenBy(poi => poi.Id);
        }
        else
        {
            orderedPois = rankedPois.ThenBy(poi => poi.Name).ThenBy(poi => poi.Id);
        }
        // The visit day's day-of-week (0=Sunday … 6=Saturday); without one, today in Vietnam time.
        var vietnamZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
        var visitDay = request.VisitDate
            ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTime.UtcNow, vietnamZone).Date);
        var todayDow = (byte)visitDay.DayOfWeek;

        // Project only the columns we need; loading full entities would SELECT unmapped columns.
        var items = offset > int.MaxValue
            ? Array.Empty<SelectablePoiDto>()
            : await orderedPois
                .Skip((int)offset)
                .Take(request.PageSize)
                .Select(poi => new SelectablePoiDto(
                    poi.Id,
                    poi.Name,
                    poi.Category.Name,
                    poi.Address,
                    poi.Latitude,
                    poi.Longitude,
                    poi.AverageVisitDurationMinutes,
                    poi.EstimatedVisitCost,
                    true,
                    poi.HasShelter,
                    // A special day of the visit day replaces its weekday hours (UC-52 batch D, B6).
                    poi.OpeningExceptions.Any(e => e.Date == visitDay)
                        ? poi.OpeningExceptions
                            .Where(e => e.Date == visitDay && !e.IsClosed)
                            .Select(e => e.OpenTime)
                            .FirstOrDefault()
                        : poi.OpeningHours
                            .Where(h => h.DayOfWeek == todayDow && !h.IsClosed)
                            .Select(h => h.OpenTime)
                            .FirstOrDefault(),
                    poi.OpeningExceptions.Any(e => e.Date == visitDay)
                        ? poi.OpeningExceptions
                            .Where(e => e.Date == visitDay && !e.IsClosed)
                            .Select(e => e.CloseTime)
                            .FirstOrDefault()
                        : poi.OpeningHours
                            .Where(h => h.DayOfWeek == todayDow && !h.IsClosed)
                            .Select(h => h.CloseTime)
                            .FirstOrDefault(),
                    poi.OpeningExceptions.Any(e => e.Date == visitDay)
                        ? poi.OpeningExceptions.Any(e => e.Date == visitDay && e.IsClosed)
                        : poi.OpeningHours
                            .Where(h => h.DayOfWeek == todayDow)
                            .Select(h => (bool?)h.IsClosed)
                            .FirstOrDefault(),
                    poi.OpeningHoursStatus))
                .ToArrayAsync(cancellationToken);

        return Result.Success(new SelectablePoiSearchResult(
            items,
            request.Page,
            request.PageSize,
            totalCount,
            hiddenFavoriteCount));
    }

    // Distance terms are doubles: as decimals, EF Core types these parameters like the
    // decimal(9, 6) coordinate columns, and radius² above 999.999999 km² (radius >= 32 km)
    // fails with "Parameter value is out of range".
    private sealed record DistanceCalculation(
        decimal Latitude,
        decimal Longitude,
        double LatitudeKilometersPerDegree,
        double LongitudeKilometersPerDegree,
        double RadiusSquared)
    {
        public static DistanceCalculation Create(
            decimal latitude,
            decimal longitude,
            int radiusKm)
        {
            var longitudeKilometersPerDegree = GeoDistance.LongitudeKilometersPerDegree(latitude);
            return new DistanceCalculation(
                latitude,
                longitude,
                (double)GeoDistance.LatitudeKilometersPerDegree,
                (double)longitudeKilometersPerDegree,
                (double)radiusKm * radiusKm);
        }
    }

}