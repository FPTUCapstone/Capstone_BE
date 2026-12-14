using FluentValidation;

namespace TripMate.Application.Features.Itineraries.FillPrompt;

public sealed class CloseFillPromptCommandValidator : AbstractValidator<CloseFillPromptCommand>
{
    public CloseFillPromptCommandValidator()
    {
        RuleFor(command => command.ItineraryId).GreaterThan(0);
        RuleFor(command => command.TravelerUserId).GreaterThan(0);
    }
}