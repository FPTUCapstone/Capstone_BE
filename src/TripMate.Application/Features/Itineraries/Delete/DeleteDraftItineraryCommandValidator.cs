using FluentValidation;

namespace TripMate.Application.Features.Itineraries.Delete;

public sealed class DeleteDraftItineraryCommandValidator : AbstractValidator<DeleteDraftItineraryCommand>
{
    public DeleteDraftItineraryCommandValidator()
    {
        RuleFor(command => command.ItineraryId).GreaterThan(0);
        RuleFor(command => command.TravelerUserId).GreaterThan(0);
    }
}