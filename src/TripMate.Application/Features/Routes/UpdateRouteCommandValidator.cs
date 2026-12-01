using FluentValidation;

namespace TripMate.Application.Features.Routes;

public sealed class UpdateRouteCommandValidator : AbstractValidator<UpdateRouteCommand>
{
    public UpdateRouteCommandValidator()
    {
        this.AddRequiredRules();
        RuleFor(command => command.ConcurrencyToken).NotEmpty().WithMessage(RouteErrors.Required).WithErrorCode(RouteErrors.Msg01);
        this.AddValueRules();
    }
}
