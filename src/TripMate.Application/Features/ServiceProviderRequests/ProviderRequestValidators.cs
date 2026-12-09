using FluentValidation;

using TripMate.Domain.Entities;

namespace TripMate.Application.Features.ServiceProviderRequests;

public sealed class ListServiceProviderRequestsValidator : AbstractValidator<ListServiceProviderRequests>
{
    public ListServiceProviderRequestsValidator()
    {
        RuleFor(query => query.PageNumber).InclusiveBetween(1, 1_000_000);
        RuleFor(query => query.PageSize).InclusiveBetween(1, 100);
        RuleFor(query => query.Keyword).MaximumLength(200);
        RuleFor(query => query.Status).Must(status => status is null or ServiceBooking.PendingConfirmation
            or ServiceBooking.Confirmed or ServiceBooking.Rejected or ServiceBooking.Expired
            or ServiceBooking.Completed or ServiceBooking.NoShow or ServiceBooking.Cancelled
            or ServiceBooking.AwaitingPayment or ServiceBooking.PaymentExpired);
        RuleFor(query => query).Must(query => !query.RequestedDateFrom.HasValue || !query.RequestedDateTo.HasValue
            || query.RequestedDateFrom <= query.RequestedDateTo);
        RuleFor(query => query.RequestedDateTo).Must(day => day is null || day < DateOnly.MaxValue);
    }
}

public sealed class DecideServiceProviderRequestValidator : AbstractValidator<DecideServiceProviderRequest>
{
    public DecideServiceProviderRequestValidator()
    {
        RuleFor(command => command.Id).GreaterThan(0);
        RuleFor(command => command.IdempotencyKey).NotEmpty();
        RuleFor(command => command.RowVersion).Must(ProviderRequestValidation.IsVersion);
        RuleFor(command => command.Decision).Must(decision => decision is ServiceBooking.Confirmed or ServiceBooking.Rejected);
        RuleFor(command => command.Reason).MaximumLength(ServiceBooking.RejectionReasonMaxLength);
        RuleFor(command => command.Reason).NotEmpty().When(command => command.Decision == ServiceBooking.Rejected);
    }
}

public sealed class RecordServiceProviderOutcomeValidator : AbstractValidator<RecordServiceProviderOutcome>
{
    public RecordServiceProviderOutcomeValidator()
    {
        RuleFor(command => command.Id).GreaterThan(0);
        RuleFor(command => command.IdempotencyKey).NotEmpty();
        RuleFor(command => command.RowVersion).Must(ProviderRequestValidation.IsVersion);
        RuleFor(command => command.Outcome).Must(outcome => outcome is ServiceBooking.Completed or ServiceBooking.NoShow);
        // TM-231 SB-11: a prepaid booking is billed on its price, so the amount may be omitted; the handler requires it
        // for pay-at-venue bookings, where the provider still reports what was actually paid.
        RuleFor(command => command.ActualAmount).Must(amount => amount is null || (amount > 0
                && amount <= ServiceBooking.MaximumAmount && decimal.Round(amount.Value, 2) == amount))
            .When(command => command.Outcome == ServiceBooking.Completed);
        RuleFor(command => command.ActualAmount).Must(amount => amount is null or 0)
            .When(command => command.Outcome == ServiceBooking.NoShow);
    }
}

public sealed class CancelServiceProviderRequestValidator : AbstractValidator<CancelServiceProviderRequest>
{
    public CancelServiceProviderRequestValidator()
    {
        RuleFor(command => command.Id).GreaterThan(0);
        RuleFor(command => command.IdempotencyKey).NotEmpty();
        RuleFor(command => command.RowVersion).Must(ProviderRequestValidation.IsVersion);
        RuleFor(command => command.Reason).Must(reason => !string.IsNullOrWhiteSpace(reason)
            && reason.Trim().Length <= ServiceBooking.CancellationReasonMaxLength);
    }
}

public sealed class ConfirmServiceRefundValidator : AbstractValidator<ConfirmServiceRefund>
{
    public ConfirmServiceRefundValidator()
    {
        RuleFor(command => command.Id).GreaterThan(0);
        RuleFor(command => command.IdempotencyKey).NotEmpty();
        RuleFor(command => command.RowVersion).Must(ProviderRequestValidation.IsVersion);
        RuleFor(command => command.Reference).Must(reference => !string.IsNullOrWhiteSpace(reference)
            && reference.Trim().Length <= ServiceBooking.RefundReferenceMaxLength);
    }
}

internal static class ProviderRequestValidation
{
    public static bool IsVersion(string? version) => version is not null
        && Convert.TryFromBase64String(version, new byte[8], out var written) && written == 8;
}