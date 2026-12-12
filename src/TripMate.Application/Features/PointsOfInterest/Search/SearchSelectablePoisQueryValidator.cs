using FluentValidation;

using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.Search;

public sealed class SearchSelectablePoisQueryValidator
    : AbstractValidator<SearchSelectablePoisQuery>
{
    public SearchSelectablePoisQueryValidator()
    {
        RuleFor(query => query)
            .Must(HasCompleteLocationOrNone)
            .WithMessage("Latitude and longitude must be supplied together, and radiusKm needs both.");
        When(
            query => query.Latitude.HasValue && query.Longitude.HasValue,
            () =>
        {
            RuleFor(query => query.Latitude!.Value).InclusiveBetween(-90m, 90m);
            RuleFor(query => query.Longitude!.Value).InclusiveBetween(-180m, 180m);
        });
        When(
            query => query.RadiusKm.HasValue,
            () =>
        {
            // Same bound as the planner, which narrows its POI pickers to this radius.
            RuleFor(query => query.RadiusKm!.Value)
                .InclusiveBetween(SchedulingRequest.MinSearchRadiusKm, SchedulingRequest.MaxSearchRadiusKm);
        });
        RuleFor(query => query.Page).GreaterThan(0);
        RuleFor(query => query.PageSize).InclusiveBetween(1, 50);
        RuleFor(query => query.Query).MaximumLength(200);
    }

    // A point without a radius ranks the nearest places first with no distance limit (the favorites tab and the
    // mandatory-places search, UC-10 draft overflow 5.7); a radius needs a point.
    private static bool HasCompleteLocationOrNone(SearchSelectablePoisQuery query) =>
        query.Latitude.HasValue == query.Longitude.HasValue
        && (query.Latitude.HasValue || !query.RadiusKm.HasValue);
}