using FluentValidation;

using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.VisitTips;

public sealed class UpdatePoiVisitTipsCommandValidator : AbstractValidator<UpdatePoiVisitTipsCommand>
{
    public UpdatePoiVisitTipsCommandValidator()
    {
        RuleFor(command => command.PoiId).GreaterThan(0);
        RuleFor(command => command.ExpectedUpdatedAtUtc).NotNull();

        RuleFor(command => command.VisitTips)
            .Must(Accepts)
            .WithMessage(
                $"'{{PropertyName}}' must be {PointOfInterest.VisitTipsMaxLength} characters or fewer " +
                "without control characters other than line breaks.");
    }

    private static bool Accepts(string? visitTips)
    {
        try
        {
            PointOfInterest.NormalizeVisitTips(visitTips);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
