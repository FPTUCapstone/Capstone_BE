using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.CommercialServices.Nearby;

/// <summary>
/// TM-231 (spec §12.1): bookable commercial services around a coordinate, nearest first.
/// Coordinates are rounded to <see cref="CoordinateDecimals"/> before use and never stored or echoed.
/// </summary>
public sealed record GetNearbyCommercialServicesQuery(
    decimal? Latitude,
    decimal? Longitude,
    decimal? RadiusKm,
    string? Category,
    int Page = GetNearbyCommercialServicesQuery.DefaultPage,
    int PageSize = GetNearbyCommercialServicesQuery.DefaultPageSize)
    : IRequest<Result<NearbyCommercialServicePageDto>>
{
    public const string InvalidCoordinatesCode = "Nearby.InvalidCoordinates";
    public const decimal MinLatitude = -90m;
    public const decimal MaxLatitude = 90m;
    public const decimal MinLongitude = -180m;
    public const decimal MaxLongitude = 180m;
    public const decimal DefaultRadiusKm = 5m;
    public const decimal MaxRadiusKm = 20m;
    public const int CoordinateDecimals = 3;
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 20;
    public const int MinPage = 1;
    public const int MinPageSize = 1;
    public const int MaxPageSize = 100;

    public static readonly string[] AllowedCategories = CommercialService.AllowedCategories;

    public decimal EffectiveRadiusKm => RadiusKm ?? DefaultRadiusKm;
}