using FluentValidation;

namespace TripMate.Application.Features.Itineraries.PreTripCheck;

public sealed class GetItineraryPreTripCheckQueryValidator : AbstractValidator<GetItineraryPreTripCheckQuery>
{
    public GetItineraryPreTripCheckQueryValidator()
    {
        RuleFor(query => query.ItineraryId).GreaterThan(0);
        RuleFor(query => query.TravelerUserId).GreaterThan(0);
    }
}