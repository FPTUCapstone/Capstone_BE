using FluentValidation;

namespace TripMate.Application.Features.PointsOfInterest.Explore;

public sealed class DiscoverPoisQueryValidator : AbstractValidator<DiscoverPoisQuery>
{
    public DiscoverPoisQueryValidator()
    {
        RuleFor(x => x.TravelerId).GreaterThan(0);
        RuleFor(x => x.Filters).SetValidator(new ExplorePoisQueryValidator());
        RuleFor(x => x.Feed).Must(DiscoverPoisQuery.Feeds.Contains);
        RuleFor(x => x.Style).Must(style => style is null || DiscoverPoisQuery.Styles.Contains(style));
    }
}
