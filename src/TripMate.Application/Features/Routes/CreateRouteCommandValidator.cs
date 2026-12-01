using FluentValidation;

namespace TripMate.Application.Features.Routes;

public sealed class CreateRouteCommandValidator : AbstractValidator<CreateRouteCommand>
{
    public CreateRouteCommandValidator()
    {
        this.AddRequiredRules();
        RuleFor(command => command.IdempotencyKey).NotEqual(Guid.Empty).WithMessage(RouteErrors.Required).WithErrorCode(RouteErrors.Msg01);
        this.AddValueRules();
    }
}
