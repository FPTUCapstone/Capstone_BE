using FluentValidation;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Coupons.Create;

public sealed class CreateCouponCommandValidator : AbstractValidator<CreateCouponCommand>
{
    public CreateCouponCommandValidator(IDateTimeProvider dateTimeProvider)
    {
        RuleFor(command => command.Name).Cascade(CascadeMode.Stop).NotEmpty().Must(name => name.Trim().Length <= Voucher.NameMaxLength);
        RuleFor(command => command.Code).Cascade(CascadeMode.Stop).NotEmpty().Must(code => code.Trim().Length is >= 3 and <= Voucher.CodeMaxLength)
            .Must(code => code.Trim().All(character => char.IsAsciiLetterOrDigit(character) || character == '-'));
        RuleFor(command => command.DiscountType).IsInEnum();
        RuleFor(command => command.DiscountValue)
            .GreaterThan(0m)
            .Must(IsSupportedMoneyAmount)
            .WithMessage("Discount value must have at most two decimal places and fit the supported currency range.");
        RuleFor(command => command.MinOrderAmount)
            .GreaterThanOrEqualTo(0m)
            .Must(IsSupportedMoneyAmount)
            .WithMessage("Minimum order amount must have at most two decimal places and fit the supported currency range.");
        RuleFor(command => command.MaxDiscountAmount)
            .Must(value => value is null || IsSupportedMoneyAmount(value.Value))
            .WithMessage("Maximum discount amount must have at most two decimal places and fit the supported currency range.");
        RuleFor(command => command.ValidToUtc).GreaterThan(command => command.ValidFromUtc);
        RuleFor(command => command.ValidToUtc).GreaterThan(dateTimeProvider.UtcNow)
            .WithMessage("The coupon end time must be in the future.");
        RuleFor(command => command.UsageLimit).GreaterThan(0).When(command => command.UsageLimit.HasValue);
        RuleFor(command => command.UsageLimitPerUser).GreaterThan(0).When(command => command.UsageLimitPerUser.HasValue);
        RuleFor(command => command)
            .Must(command => !command.UsageLimit.HasValue || !command.UsageLimitPerUser.HasValue
                || command.UsageLimitPerUser.Value <= command.UsageLimit.Value)
            .WithMessage("Per-user usage limit cannot exceed the total usage limit.");
        RuleFor(command => command.ApplicableTourIds).NotNull().NotEmpty()
            .Must(ids => ids is not null && ids.Distinct().Count() == ids.Count).WithMessage("Applicable tour IDs must be distinct.");
        RuleForEach(command => command.ApplicableTourIds).GreaterThan(0);
        When(command => command.DiscountType == VoucherDiscountType.Percentage, () =>
        {
            RuleFor(command => command.DiscountValue).InclusiveBetween(1m, 100m);
            RuleFor(command => command.MaxDiscountAmount).NotNull().GreaterThan(0m);
        });
        When(command => command.DiscountType == VoucherDiscountType.Flat, () =>
        {
            RuleFor(command => command.MaxDiscountAmount).Null();
            RuleFor(command => command)
                .Must(command => command.MinOrderAmount <= 0m || command.DiscountValue <= command.MinOrderAmount)
                .WithMessage("A flat discount cannot exceed the minimum order amount.");
        });
    }

    private static bool IsSupportedMoneyAmount(decimal value) =>
        value >= 0m && value <= Voucher.MaximumMoneyAmount && value == decimal.Round(value, 2);
}