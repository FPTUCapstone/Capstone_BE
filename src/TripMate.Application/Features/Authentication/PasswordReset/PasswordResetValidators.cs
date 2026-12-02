using FluentValidation;

using TripMate.Application.Features.Authentication.Common;
using TripMate.Application.Features.Authentication.PasswordReset;

namespace TripMate.Application.Features.Authentication.PasswordReset;

public class RequestPasswordResetCommandValidator : AbstractValidator<RequestPasswordResetCommand>
{
    public RequestPasswordResetCommandValidator()
    {
        RuleFor(x => x.Email).ApplyEmailRule();
    }
}

public class ConfirmPasswordResetCommandValidator : AbstractValidator<ConfirmPasswordResetCommand>
{
    public ConfirmPasswordResetCommandValidator()
    {
        RuleFor(x => x.Email).ApplyEmailRule();

        RuleFor(x => x.Code)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode(AuthErrorCodes.Msg01).WithMessage("Code is required.")
            .Must(code => code is not null && code.Trim().Length == 6 && code.Trim().All(char.IsAsciiDigit))
            .WithErrorCode(AuthErrorCodes.Msg14).WithMessage("Invalid verification code.");

        RuleFor(x => x.NewPassword).ApplyPasswordPolicy();
    }
}