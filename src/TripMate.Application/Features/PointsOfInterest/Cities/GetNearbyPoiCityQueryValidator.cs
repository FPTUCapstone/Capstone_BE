using FluentValidation;

using TripMate.Application.Features.PointsOfInterest.Explore;

namespace TripMate.Application.Features.PointsOfInterest.Cities;

public sealed class GetNearbyPoiCityQueryValidator : AbstractValidator<GetNearbyPoiCityQuery>
{
    public GetNearbyPoiCityQueryValidator()
    {
        RuleFor(x => x.Latitude).InclusiveBetween(ExplorePoisQuery.MinLatitude, ExplorePoisQuery.MaxLatitude);
        RuleFor(x => x.Longitude).InclusiveBetween(ExplorePoisQuery.MinLongitude, ExplorePoisQuery.MaxLongitude);
    }
}
