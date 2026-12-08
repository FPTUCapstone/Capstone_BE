using System.Security.Cryptography;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.CommercialServices.Payments;

/// <summary>TM-231 C13: completes the open Mock attempt; exists only when the server runs the Mock payment provider.</summary>
public sealed record MockCompleteServicePayment(long BookingId) : IRequest<Result<ServicePaymentStateDto>>;

/// <summary>TM-231 C15: asks payOS for the booking's links and applies a payment it reports as fully paid.</summary>
public sealed record SyncServicePayment(long BookingId) : IRequest<Result<ServicePaymentStateDto>>;

public sealed record ServicePaymentStateDto(
    long BookingId,
    string Status,
    string PaymentStatus,
    decimal AmountPaid,
    DateTimeOffset? PaymentDeadline,
    string RefundStatus,
    decimal RefundAmount);

/// <summary>
/// TM-231 plan C6. Both paths go through <see cref="ServicePaymentCompletion"/>, like the webhook, so a booking is
/// never confirmed by the return URL (C15) and a replay changes nothing (C7).
/// </summary>
public sealed class ServicePaymentStatusHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IPaymentCredentialProtector credentialProtector,
    IOperatorPaymentGatewayFactory gatewayFactory,
    PaymentOptions paymentOptions,
    ServicePaymentCompletion completion)
    : IRequestHandler<MockCompleteServicePayment, Result<ServicePaymentStateDto>>,
      IRequestHandler<SyncServicePayment, Result<ServicePaymentStateDto>>
{
    private const int LinksCheckedPerSync = 3;

    public async Task<Result<ServicePaymentStateDto>> Handle(MockCompleteServicePayment request, CancellationToken cancellationToken)
    {
        if (!string.Equals(paymentOptions.Provider, "Mock", StringComparison.OrdinalIgnoreCase)) return NotFound();
        if (TravelerId() is not long travelerId) return Forbidden();

        var attempt = await OwnedAttempts(request.BookingId, travelerId)
            .Where(item => item.Gateway == PaymentGateway.Mock && item.Status == ServicePaymentAttempt.Pending)
            .OrderByDescending(item => item.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (attempt is null) return NotFound();

        await completion.CompleteAsync(new VerifiedServicePayment(attempt.OrderCode, attempt.AmountVnd, attempt.PaymentLinkId!,
            $"MOCK-{attempt.OrderCode}", clock.UtcNow), cancellationToken);
        return Result.Success(await StateAsync(request.BookingId, cancellationToken));
    }

    public async Task<Result<ServicePaymentStateDto>> Handle(SyncServicePayment request, CancellationToken cancellationToken)
    {
        if (TravelerId() is not long travelerId) return Forbidden();
        if (!await db.ServiceBookings.AnyAsync(item => item.Id == request.BookingId && item.TravelerUserId == travelerId,
                cancellationToken))
            return NotFound();

        var attempts = await OwnedAttempts(request.BookingId, travelerId)
            .Where(item => item.PaymentLinkId != null && item.Status != ServicePaymentAttempt.Success)
            .OrderByDescending(item => item.Id)
            .Take(LinksCheckedPerSync)
            .ToListAsync(cancellationToken);
        var answered = attempts.Count == 0;
        foreach (var attempt in attempts)
        {
            PaymentLinkStatus? remote;
            try
            {
                var gateway = await GatewayForAsync(attempt.ChannelId, cancellationToken);
                if (gateway is null) continue;
                remote = await gateway.GetPaymentLinkStatusAsync(attempt.OrderCode, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                continue;
            }

            answered = true;
            // Only the exact amount of this attempt counts; anything else is left to Staff reconciliation.
            if (remote is not { IsPaid: true } || remote.OrderCode != attempt.OrderCode || remote.Amount != attempt.AmountVnd)
                continue;
            await completion.CompleteAsync(new VerifiedServicePayment(attempt.OrderCode, attempt.AmountVnd,
                attempt.PaymentLinkId!, remote.Reference ?? attempt.PaymentLinkId!, remote.PaidAtUtc ?? clock.UtcNow),
                cancellationToken);
        }

        if (!answered)
            return Result.Failure<ServicePaymentStateDto>(CommercialServiceErrorCodes.PaymentGatewayUnavailable,
                "The payment provider could not be reached. Please try again in a few minutes.");
        return Result.Success(await StateAsync(request.BookingId, cancellationToken));
    }

    /// <summary>The gateway of the channel that took the link, with its current credentials (a query needs no checksum).</summary>
    private async Task<IPaymentGateway?> GatewayForAsync(long channelId, CancellationToken token)
    {
        var channel = await db.OperatorPaymentChannels.AsNoTracking().SingleOrDefaultAsync(item => item.Id == channelId, token);
        if (channel?.ClientIdRef is null || channel.ApiKeyRef is null || channel.ChecksumKeyRef is null) return null;
        try
        {
            return gatewayFactory.Create(new OperatorChannelSnapshot(
                credentialProtector.Unprotect(channel.ClientIdRef),
                credentialProtector.Unprotect(channel.ApiKeyRef),
                credentialProtector.Unprotect(channel.ChecksumKeyRef),
                paymentOptions.PayOs.ReturnUrl,
                paymentOptions.PayOs.CancelUrl));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private IQueryable<ServicePaymentAttempt> OwnedAttempts(long bookingId, long travelerId) =>
        db.ServicePaymentAttempts.AsNoTracking().Where(item => item.ServiceBookingId == bookingId
            && db.ServiceBookings.Any(booking => booking.Id == bookingId && booking.TravelerUserId == travelerId));

    private async Task<ServicePaymentStateDto> StateAsync(long bookingId, CancellationToken token)
    {
        db.ClearTrackedEntities();
        return await db.ServiceBookings.AsNoTracking().Where(item => item.Id == bookingId)
            .Select(item => new ServicePaymentStateDto(item.Id, item.Status, item.PaymentStatus, item.AmountPaid,
                item.PaymentDeadlineUtc, item.RefundStatus, item.RefundAmount))
            .SingleAsync(token);
    }

    private long? TravelerId() =>
        currentUser.UserId is long id && currentUser.Role == nameof(UserRole.Traveler) ? id : null;

    private static Result<ServicePaymentStateDto> NotFound() =>
        Result.Failure<ServicePaymentStateDto>(ProviderRequestErrors.NotFound, "No payment could be found for this booking.");

    private static Result<ServicePaymentStateDto> Forbidden() =>
        Result.Failure<ServicePaymentStateDto>(ProviderRequestErrors.Forbidden, "A traveler account is required.");
}