using System.Security.Cryptography;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.CommercialServices.Payments;

public static class ServicePaymentLinks
{
    /// <summary>Spec P4: each payOS link lives 15 minutes and can be re-created until the payment deadline.</summary>
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(15);

    /// <summary>
    /// C3: a <see cref="ServicePaymentAttempt.Creating"/> attempt younger than this may still be waiting for payOS;
    /// an older one is reconciled (remote cancel by order code, then closed) before a new order is created.
    /// </summary>
    public static readonly TimeSpan CreatingReconcileAfter = TimeSpan.FromMinutes(2);

    /// <summary>C14 (decision 09/12/2026: keep the tour flow's 25-character form): no PII, booking id only.</summary>
    public static string Description(long serviceBookingId) => $"TM SB{serviceBookingId}";
}

public sealed record CreateServicePaymentLink(long BookingId) : IRequest<Result<ServicePaymentLinkDto>>;

public sealed record ServicePaymentLinkDto(
    long BookingId,
    long OrderCode,
    string CheckoutUrl,
    long AmountVnd,
    DateTimeOffset ExpiresAt,
    DateTimeOffset PaymentDeadline);

/// <summary>
/// TM-231 plan C3 (spec §12.3 C1–C4): the traveler of an accepted prepaid request gets a payOS link into the
/// provider's own channel. Three steps, so no database lock is held while payOS is called: (1) under the booking
/// lock, check the booking, reuse a valid link or record a new <see cref="ServicePaymentAttempt.Creating"/> attempt;
/// (2) call payOS; (3) attach the link. A failure in (2) leaves the attempt Creating for the next call to reconcile.
/// </summary>
public sealed class CreateServicePaymentLinkHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IServiceProviderRequestLock locks,
    IPaymentCredentialProtector credentialProtector,
    IOperatorPaymentGatewayFactory gatewayFactory,
    PaymentOptions paymentOptions)
    : IRequestHandler<CreateServicePaymentLink, Result<ServicePaymentLinkDto>>
{
    private sealed record StaleOrder(long OrderCode, string? PaymentLinkId);

    private sealed record Prepared(
        ServicePaymentLinkDto? Reused,
        long AttemptId,
        IPaymentGateway? Gateway,
        PaymentLinkRequest? Request,
        DateTimeOffset PaymentDeadline,
        IReadOnlyList<StaleOrder> StaleOrders);

    public async Task<Result<ServicePaymentLinkDto>> Handle(CreateServicePaymentLink request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId || currentUser.Role != nameof(UserRole.Traveler))
            return Result.Failure<ServicePaymentLinkDto>(ProviderRequestErrors.Forbidden, "A traveler account is required.");

        var prepared = await db.ExecuteInTransactionAsync(
            token => PrepareAsync(request.BookingId, travelerId, token), cancellationToken);
        if (!prepared.IsSuccess) return Result.Failure<ServicePaymentLinkDto>(prepared.ErrorCode!, prepared.ErrorMessage!);
        var plan = prepared.Value;
        if (plan.Reused is not null) return Result.Success(plan.Reused);

        foreach (var stale in plan.StaleOrders)
            await TryCancelRemoteAsync(plan.Gateway!, stale, cancellationToken);

        PaymentLinkResult link;
        try
        {
            link = await plan.Gateway!.CreatePaymentLinkAsync(plan.Request!, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return GatewayUnavailable();
        }

        return await db.ExecuteInTransactionAsync(async token =>
        {
            db.ClearTrackedEntities();
            var attempt = await db.ServicePaymentAttempts.SingleAsync(item => item.Id == plan.AttemptId, token);
            if (attempt.Status != ServicePaymentAttempt.Creating) return GatewayUnavailable();
            try
            {
                attempt.AttachLink(link.PaymentLinkId, link.CheckoutUrl, clock.UtcNow);
            }
            catch (ArgumentException)
            {
                return GatewayUnavailable();
            }

            await db.SaveChangesAsync(token);
            return Result.Success(ToDto(attempt, plan.PaymentDeadline));
        }, cancellationToken);
    }

    private async Task<Result<Prepared>> PrepareAsync(long bookingId, long travelerId, CancellationToken token)
    {
        // Execution-strategy retries must re-read state after a rollback.
        db.ClearTrackedEntities();
        await locks.AcquireBookingAsync(bookingId, token);
        var booking = await db.ServiceBookings.Include(item => item.Service)
            .SingleOrDefaultAsync(item => item.Id == bookingId && item.TravelerUserId == travelerId, token);
        if (booking is null)
            return Result.Failure<Prepared>(ProviderRequestErrors.NotFound, "The service booking could not be found.");
        if (booking.Status != ServiceBooking.AwaitingPayment || booking.PaymentDeadlineUtc is not DateTimeOffset deadline)
            return Result.Failure<Prepared>(ProviderRequestErrors.InvalidState, "This booking is not waiting for payment.");

        var now = clock.UtcNow;
        if (now >= deadline)
            return Result.Failure<Prepared>(CommercialServiceErrorCodes.PaymentWindowClosed, "The payment deadline has passed.");

        var recipientUserId = await CommercialServiceBookingHandler.PaymentRecipientUserIdAsync(db, booking.Service, token);
        var channel = recipientUserId is long providerUserId
            ? await db.OperatorPaymentChannels.AsNoTracking().SingleOrDefaultAsync(
                item => item.TourOperatorUserId == providerUserId && item.Status == OperatorPaymentChannel.StatusReady, token)
            : null;
        if (channel is null || channel.ClientIdRef is null || channel.ApiKeyRef is null || channel.ChecksumKeyRef is null)
            return ChannelNotReady();

        var stale = new List<StaleOrder>();
        var open = await db.ServicePaymentAttempts
            .Where(item => item.ServiceBookingId == booking.Id
                && (item.Status == ServicePaymentAttempt.Creating || item.Status == ServicePaymentAttempt.Pending))
            .SingleOrDefaultAsync(token);
        if (open is not null)
        {
            if (open.IsReusable(now)) return Result.Success(Reuse(open, deadline));
            if (open.Status == ServicePaymentAttempt.Creating && now - open.CreatedAtUtc < ServicePaymentLinks.CreatingReconcileAfter)
                return Result.Failure<Prepared>(CommercialServiceErrorCodes.PaymentLinkInProgress,
                    "A payment link is being created. Try again in a moment.");
            if (open.Status == ServicePaymentAttempt.Pending) open.Expire(now);
            else open.Cancel(now);
            stale.Add(new StaleOrder(open.OrderCode, open.PaymentLinkId));
            // Close it in its own statement first: UX_ServicePaymentAttempts_ActivePerBooking allows one open attempt.
            await db.SaveChangesAsync(token);
        }

        var returnUrls = ServicePaymentReturnUrls.For(
            paymentOptions.PayOs.ReturnUrl, paymentOptions.PayOs.CancelUrl, booking.Id);
        OperatorChannelSnapshot snapshot;
        try
        {
            snapshot = new OperatorChannelSnapshot(
                credentialProtector.Unprotect(channel.ClientIdRef),
                credentialProtector.Unprotect(channel.ApiKeyRef),
                credentialProtector.Unprotect(channel.ChecksumKeyRef),
                returnUrls.Return,
                returnUrls.Cancel);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return ChannelNotReady();
        }

        var gateway = gatewayFactory.Create(snapshot);
        var linkLifetimeEnd = now + ServicePaymentLinks.LinkLifetime;
        var expiresAt = linkLifetimeEnd < deadline ? linkLifetimeEnd : deadline;
        // VND has no minor unit; the amount due is floored like the deposit (spec B4).
        var amount = (long)decimal.Floor(booking.AmountDueOnline);
        var attempt = ServicePaymentAttempt.Create(booking.Id, gateway.Gateway, amount, channel.Id, channel.ChannelVersion,
            channel.ChecksumKeyRef, now, expiresAt);
        db.ServicePaymentAttempts.Add(attempt);
        await db.SaveChangesAsync(token);

        var linkRequest = new PaymentLinkRequest(booking.Id, attempt.OrderCode, amount, "VND",
            ServicePaymentLinks.Description(booking.Id), expiresAt);
        return Result.Success(new Prepared(null, attempt.Id, gateway, linkRequest, deadline, stale));
    }

    /// <summary>
    /// Best effort (C2/C3): a remote order that could not be cancelled may still be paid, and the completion then
    /// records that money on the closed attempt as a confirmation or a pending refund (C9–C11).
    /// </summary>
    private static async Task TryCancelRemoteAsync(IPaymentGateway gateway, StaleOrder stale, CancellationToken token)
    {
        try
        {
            await gateway.CancelPaymentLinkAsync(
                new PaymentLinkCancellationRequest(stale.OrderCode, stale.PaymentLinkId, "Replaced by a new payment link"), token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Swallowed on purpose; see the summary.
        }
    }

    private static Prepared Reuse(ServicePaymentAttempt attempt, DateTimeOffset deadline) =>
        new(ToDto(attempt, deadline), attempt.Id, null, null, deadline, []);

    private static ServicePaymentLinkDto ToDto(ServicePaymentAttempt attempt, DateTimeOffset deadline) =>
        new(attempt.ServiceBookingId, attempt.OrderCode, attempt.CheckoutUrl!, attempt.AmountVnd, attempt.ExpiresAtUtc, deadline);

    private static Result<Prepared> ChannelNotReady() =>
        Result.Failure<Prepared>(CommercialServiceErrorCodes.ChannelNotReady,
            "The provider's payment channel is not ready. Please contact the provider.");

    private static Result<ServicePaymentLinkDto> GatewayUnavailable() =>
        Result.Failure<ServicePaymentLinkDto>(CommercialServiceErrorCodes.PaymentGatewayUnavailable,
            "The payment provider could not create a link. Please try again in a few minutes.");
}