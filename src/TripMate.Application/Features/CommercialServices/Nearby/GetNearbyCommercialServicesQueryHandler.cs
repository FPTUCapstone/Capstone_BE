using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Geo;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.CommercialServices.Nearby;

/// <summary>
/// TM-231 spec §12.1. Distance is the same equirectangular approximation as
/// <see cref="GeoDistance.EquirectangularKilometers"/> (cosine taken at the origin), evaluated as a
/// squared distance inside the database so filtering, ordering and paging stay exact and scalable.
/// </summary>
public sealed class GetNearbyCommercialServicesQueryHandler(IApplicationDbContext dbContext)
    : IRequestHandler<GetNearbyCommercialServicesQuery, Result<NearbyCommercialServicePageDto>>
{
    private const double PoleCosineThreshold = 0.000001d;
    private const int DistanceDecimals = 2;

    public async Task<Result<NearbyCommercialServicePageDto>> Handle(
        GetNearbyCommercialServicesQuery request,
        CancellationToken cancellationToken)
    {
        // The validator rejects this first; the guard keeps the handler total when called directly.
        if (request.Latitude is not decimal rawLatitude || request.Longitude is not decimal rawLongitude)
            return Result.Failure<NearbyCommercialServicePageDto>(
                GetNearbyCommercialServicesQuery.InvalidCoordinatesCode,
                "Latitude and longitude are both required and must be valid coordinates.");

        // N3: privacy rounding happens before any use of the caller's position.
        var latitude = Round(rawLatitude);
        var longitude = Round(rawLongitude);
        var radiusKm = request.EffectiveRadiusKm;
        var radiusSquared = radiusKm * radiusKm;
        var kmPerLatitudeDegree = GeoDistance.LatitudeKilometersPerDegree;
        var kmPerLongitudeDegree = GeoDistance.LongitudeKilometersPerDegree(latitude);

        var latitudeDelta = radiusKm / kmPerLatitudeDegree;
        var minimumLatitude = Math.Max(GetNearbyCommercialServicesQuery.MinLatitude, latitude - latitudeDelta);
        var maximumLatitude = Math.Min(GetNearbyCommercialServicesQuery.MaxLatitude, latitude + latitudeDelta);
        var cosine = Math.Abs(Math.Cos((double)latitude * Math.PI / 180d));
        var longitudeDelta = cosine < PoleCosineThreshold
            ? 360m
            : radiusKm / kmPerLongitudeDegree;
        var minimumLongitude = longitude - longitudeDelta;
        var maximumLongitude = longitude + longitudeDelta;

        var candidates =
            from service in PublicCommercialServiceCatalog.Listed(dbContext)
            join poi in dbContext.PointsOfInterest.AsNoTracking() on service.PoiId equals (long?)poi.Id
            where poi.Latitude >= minimumLatitude && poi.Latitude <= maximumLatitude
            select new { Service = service, Poi = poi };

        if (!string.IsNullOrWhiteSpace(request.Category))
            candidates = candidates.Where(item => item.Service.ServiceCategory == request.Category);

        // N4: longitude window, wrapping across ±180 when the box crosses the antimeridian.
        if (longitudeDelta < 180m)
        {
            if (minimumLongitude < GetNearbyCommercialServicesQuery.MinLongitude)
            {
                var wrapped = minimumLongitude + 360m;
                candidates = candidates.Where(item => item.Poi.Longitude >= wrapped || item.Poi.Longitude <= maximumLongitude);
            }
            else if (maximumLongitude > GetNearbyCommercialServicesQuery.MaxLongitude)
            {
                var wrapped = maximumLongitude - 360m;
                candidates = candidates.Where(item => item.Poi.Longitude >= minimumLongitude || item.Poi.Longitude <= wrapped);
            }
            else
            {
                candidates = candidates.Where(item =>
                    item.Poi.Longitude >= minimumLongitude && item.Poi.Longitude <= maximumLongitude);
            }
        }

        var measured = candidates
            .Select(item => new
            {
                item.Service,
                item.Poi,
                LatitudeKm = (item.Poi.Latitude - latitude) * kmPerLatitudeDegree,
                LongitudeKm = (item.Poi.Longitude - longitude > 180m
                        ? item.Poi.Longitude - longitude - 360m
                        : item.Poi.Longitude - longitude < -180m
                            ? item.Poi.Longitude - longitude + 360m
                            : item.Poi.Longitude - longitude)
                    * kmPerLongitudeDegree,
            })
            .Select(item => new
            {
                item.Service,
                item.Poi,
                DistanceSquared = item.LatitudeKm * item.LatitudeKm + item.LongitudeKm * item.LongitudeKm,
            })
            .Where(item => item.DistanceSquared <= radiusSquared);

        var totalCount = await measured.CountAsync(cancellationToken);
        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)request.PageSize);
        if (totalCount == 0 || request.Page > totalPages)
            return Result.Success(new NearbyCommercialServicePageDto(
                request.Page, request.PageSize, totalCount, totalPages, radiusKm, []));

        var offset = checked((request.Page - 1) * request.PageSize);
        var rows = await measured
            .OrderBy(item => item.DistanceSquared)
            .ThenBy(item => item.Service.Id)
            .Skip(offset)
            .Take(request.PageSize)
            .Select(item => new
            {
                item.Service.Id,
                item.Service.ServiceCategory,
                item.Service.Name,
                ProviderName = item.Service.Provider.Name,
                item.Service.PriceAmount,
                item.Service.CurrencyCode,
                item.Service.PriceUnit,
                item.Service.CoverImageUrl,
                PoiId = item.Poi.Id,
                PoiName = item.Poi.Name,
                PoiAddress = item.Poi.Address,
                item.Poi.Latitude,
                item.Poi.Longitude,
                item.DistanceSquared,
                item.Service.PaymentPolicy,
                item.Service.DepositPercent,
                // N6: the money goes to the provider linked to the POI (one link per POI), as in submit (B6).
                ChannelReady = dbContext.ProviderPoiLinks.Any(link =>
                    link.PointOfInterestId == item.Poi.Id
                    && dbContext.OperatorPaymentChannels.Any(channel =>
                        channel.TourOperatorUserId == link.Provider.UserId
                        && channel.Status == OperatorPaymentChannel.StatusReady)),
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(row => new NearbyCommercialServiceDto(
                row.Id,
                row.ServiceCategory,
                row.Name,
                row.ProviderName,
                row.PriceAmount,
                row.CurrencyCode,
                row.PriceUnit,
                row.CoverImageUrl,
                row.PoiId,
                row.PoiName,
                row.PoiAddress,
                row.Latitude,
                row.Longitude,
                decimal.Round((decimal)Math.Sqrt((double)row.DistanceSquared), DistanceDecimals, MidpointRounding.AwayFromZero),
                NearbyCommercialServiceDto.BookingModeFor(row.PaymentPolicy, row.ChannelReady),
                row.PaymentPolicy,
                row.DepositPercent))
            .ToList();

        return Result.Success(new NearbyCommercialServicePageDto(
            request.Page, request.PageSize, totalCount, totalPages, radiusKm, items));
    }

    private static decimal Round(decimal coordinate) =>
        decimal.Round(coordinate, GetNearbyCommercialServicesQuery.CoordinateDecimals, MidpointRounding.AwayFromZero);
}