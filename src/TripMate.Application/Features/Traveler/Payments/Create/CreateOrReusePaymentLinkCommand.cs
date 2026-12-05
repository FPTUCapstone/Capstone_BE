using MediatR;

using TripMate.Application.Common.Models;

using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Payments.Create;

public record CreatePaymentLinkResponse(
    long PaymentId,
    long BookingId,
    string Gateway,
    string CheckoutUrl,
    string Status,
    decimal Amount,
    string Currency,
    string? QrCode,
    DateTimeOffset? PaymentLinkExpiresAtUtc,
    DateTimeOffset? BookingPaymentExpiresAtUtc,
    string InstallmentType = nameof(PaymentInstallmentType.Full),
    DateTimeOffset? BalanceDueAtUtc = null);

public record CreateOrReusePaymentLinkCommand(long BookingId) : IRequest<Result<CreatePaymentLinkResponse>>;