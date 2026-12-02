using FluentValidation;

using TripMate.Domain.Entities;

namespace TripMate.Application.Features.AccountProvisioning;

public sealed class CreateStaffAccountValidator : AbstractValidator<CreateStaffAccountCommand>
{
    public CreateStaffAccountValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().WithErrorCode(ProvisioningErrors.Required)
            .MaximumLength(150).WithErrorCode(ProvisioningErrors.Invalid);
        RuleFor(x => x.Email).Cascade(CascadeMode.Stop).NotEmpty().WithErrorCode(ProvisioningErrors.Required)
            .EmailAddress().WithErrorCode(ProvisioningErrors.Invalid)
            .MaximumLength(256).WithErrorCode(ProvisioningErrors.Invalid);
        RuleFor(x => x.PhoneNumber).Cascade(CascadeMode.Stop).NotEmpty().WithErrorCode(ProvisioningErrors.Required)
            .MaximumLength(20).WithErrorCode(ProvisioningErrors.Invalid)
            .Must(phone => phone is not null && System.Text.RegularExpressions.Regex.IsMatch(phone.Trim(), @"\A(?:\+84|0)\d{9}\z"))
            .WithErrorCode(ProvisioningErrors.Invalid)
            .WithMessage("Phone number must be a valid Vietnamese phone number (10 digits starting with 0 or +84).");
    }
}

public sealed class CreateServiceProviderAccountValidator : AbstractValidator<CreateServiceProviderAccountCommand>
{
    public CreateServiceProviderAccountValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().WithErrorCode(ProvisioningErrors.Required)
            .MaximumLength(150).WithErrorCode(ProvisioningErrors.Invalid);
        RuleFor(x => x.Email).Cascade(CascadeMode.Stop).NotEmpty().WithErrorCode(ProvisioningErrors.Required)
            .EmailAddress().WithErrorCode(ProvisioningErrors.Invalid)
            .MaximumLength(ServiceProvider.ContactEmailMaxLength).WithErrorCode(ProvisioningErrors.Invalid);
        RuleFor(x => x.PhoneNumber).Cascade(CascadeMode.Stop).NotEmpty().WithErrorCode(ProvisioningErrors.Required)
            .MaximumLength(ServiceProvider.ContactPhoneMaxLength).WithErrorCode(ProvisioningErrors.Invalid)
            .Must(phone => phone is not null && System.Text.RegularExpressions.Regex.IsMatch(phone.Trim(), @"\A(?:\+84|0)\d{9}\z"))
            .WithErrorCode(ProvisioningErrors.Invalid)
            .WithMessage("Phone number must be a valid Vietnamese phone number (10 digits starting with 0 or +84).");
        RuleFor(x => x.BusinessName).NotEmpty().WithErrorCode(ProvisioningErrors.Required)
            .MaximumLength(ServiceProvider.NameMaxLength).WithErrorCode(ProvisioningErrors.Invalid);
        RuleFor(x => x.Category).Cascade(CascadeMode.Stop).NotEmpty().WithErrorCode(ProvisioningErrors.Required)
            .Must(value => AccountProvisioningHandler.NormalizeCategory(value) is not null).WithErrorCode(ProvisioningErrors.Invalid);
        RuleFor(x => x.LinkedPoiIds).Cascade(CascadeMode.Stop).NotEmpty().WithErrorCode(ProvisioningErrors.InvalidPoi)
            .Must(ids => ids.Count <= 50 && ids.All(id => id > 0)).WithErrorCode(ProvisioningErrors.InvalidPoi);
    }
}