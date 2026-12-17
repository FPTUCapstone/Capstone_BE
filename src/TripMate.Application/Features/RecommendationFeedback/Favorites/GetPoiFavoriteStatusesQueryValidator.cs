using FluentValidation;

namespace TripMate.Application.Features.RecommendationFeedback.Favorites;

public sealed class GetPoiFavoriteStatusesQueryValidator : AbstractValidator<GetPoiFavoriteStatusesQuery>
{
    public GetPoiFavoriteStatusesQueryValidator()
    {
        RuleFor(x => x.Ids).NotNull().Must(ids => ids is null || ids.Length <= GetPoiFavoriteStatusesQuery.MaxIds);
        RuleForEach(x => x.Ids).GreaterThan(0);
    }
}
