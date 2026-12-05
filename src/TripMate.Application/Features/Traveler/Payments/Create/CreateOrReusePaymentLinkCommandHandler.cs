using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Payments.Create;

public sealed class CreateOrReusePaymentLinkCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IPaymentGateway paymentGateway,
    IPaymentCredentialProtector credentialProtector,
    IOperatorPaymentGatewayFactory operatorGatewayFactory,
    PaymentOptions paymentOptions,
    ILogger<CreateOrReusePaymentLinkCommandHandler> logger)
    : IRequestHandler<CreateOrReusePaymentLinkCommand, Result<CreatePaymentLinkResponse>>
{
    private const int MaxAttempts = 3;
    private const int OperatorDirectLinkExpiryMinutes = 15;

    public async Task<Result<CreatePaymentLinkResponse>> Handle(
        CreateOrReusePaymentLinkCommand request,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId || currentUser.Role != nameof(UserRole.Traveler))
        {
            return Result.Failure<CreatePaymentLinkResponse>(
                PaymentErrorCodes.AccessDenied, "Traveler authorization is required.");
        }

        if (request.BookingId <= 0)
        {
            return Result.Failure<CreatePaymentLinkResponse>(
                PaymentErrorCodes.PaymentNotFound, "Booking was not found.");
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await CreateOrReuseAttemptAsync(request.BookingId, travelerId, cancellationToken);
            }
            catch (DbUpdateException) when (attempt < MaxAttempts)
            {
                dbContext.ClearTrackedEntities();
            }
            catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
            {
                dbContext.ClearTrackedEntities();
                return Result.Failure<CreatePaymentLinkResponse>(
                    PaymentErrorCodes.PaymentGatewayUnavailable,
                    "Unable to prepare payment link due to concurrent updates. Please try again.");
            }
        }
    }

    private async Task<Result<CreatePaymentLinkResponse>> CreateOrReuseAttemptAsync(
        long bookingId,
        long travelerId,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;

        // Resolve gateway outside the serializable transaction (read-only channel lookup).
        var gatewayResult = await ResolveGatewayAsync(bookingId, travelerId, now, cancellationToken);
        if (!gatewayResult.IsSuccess)
        {
            return Result.Failure<CreatePaymentLinkResponse>(
                gatewayResult.ErrorCode!, gatewayResult.ErrorMessage!);
        }

        var (resolvedGateway, booking, channel, scheduleStartAtUtc) = gatewayResult.Value;

        var claim = await dbContext.ExecuteInSerializableTransactionAsync(
            token => ClaimPaymentTransactionAsync(booking, channel, resolvedGateway, scheduleStartAtUtc, now, token),
            cancellationToken);

        if (!claim.IsSuccess)
        {
            return Result.Failure<CreatePaymentLinkResponse>(
                claim.ErrorCode ?? PaymentErrorCodes.PaymentGatewayUnavailable,
                claim.ErrorMessage ?? "The payment link could not be prepared.");
        }

        if (claim.Value.ExistingResponse is not null)
        {
            return Result.Success(claim.Value.ExistingResponse);
        }

        var transaction = claim.Value.Transaction!;
        PaymentLinkResult linkResult;
        try
        {
            linkResult = await resolvedGateway.CreatePaymentLinkAsync(new PaymentLinkRequest(
                BookingId: booking.Id,
                OrderCode: transaction.OrderCode,
                Amount: transaction.Amount,
                Currency: PaymentTransaction.DefaultCurrency,
                Description: BuildGatewayDescription(booking.BookingCode, transaction.InstallmentType),
                ExpiresAtUtc: transaction.ExpiresAtUtc,
                ReturnUrl: AppendBookingId(paymentOptions.PayOs.ReturnUrl, booking.Id),
                CancelUrl: AppendBookingId(paymentOptions.PayOs.CancelUrl, booking.Id)), cancellationToken);
        }
        catch (Exception)
        {
            transaction.MarkFailed("Payment gateway link creation failed.", clock.UtcNow);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Result.Failure<CreatePaymentLinkResponse>(
                PaymentErrorCodes.PaymentGatewayUnavailable, "The payment gateway is temporarily unavailable.");
        }

        transaction.UpdateCheckoutDetails(
            linkResult.PaymentLinkId,
            linkResult.CheckoutUrl,
            linkResult.QrCode,
            linkResult.ExpiresAtUtc ?? transaction.ExpiresAtUtc);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Never leave a remote link payable when its checkout metadata cannot be persisted.
            try
            {
                await resolvedGateway.CancelPaymentLinkAsync(
                    new PaymentLinkCancellationRequest(
                        transaction.OrderCode,
                        linkResult.PaymentLinkId,
                        "TripMate could not persist payment link details"),
                    cancellationToken);
            }
            catch (Exception)
            {
                // The recorded claim lets operational reconciliation locate this attempt.
            }

            dbContext.ClearTrackedEntities();
            var claimedTransaction = await dbContext.PaymentTransactions
                .FirstOrDefaultAsync(t => t.OrderCode == transaction.OrderCode, cancellationToken);
            if (claimedTransaction is not null && claimedTransaction.Status == PaymentTransactionStatus.Pending)
            {
                claimedTransaction.MarkFailed("Payment link details could not be persisted.", clock.UtcNow);
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return Result.Failure<CreatePaymentLinkResponse>(
                PaymentErrorCodes.PaymentGatewayUnavailable, "The payment gateway is temporarily unavailable.");
        }

        return Result.Success(MapResponse(transaction, booking));
    }

    private async Task<Result<(IPaymentGateway Gateway, Booking Booking, OperatorPaymentChannel? Channel, DateTimeOffset? ScheduleStartAtUtc)>> ResolveGatewayAsync(
        long bookingId,
        long travelerId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var booking = await dbContext.Bookings
            .FirstOrDefaultAsync(b => b.Id == bookingId, cancellationToken);

        if (booking is null || booking.TravelerUserId != travelerId)
        {
            return Result.Failure<(IPaymentGateway, Booking, OperatorPaymentChannel?, DateTimeOffset?)>(
                PaymentErrorCodes.PaymentNotFound, "The requested booking was not found.");
        }

        bool isPendingInitial = booking.Status == BookingStatus.PendingPayment && booking.PaymentStatus == PaymentStatus.Unpaid;
        bool isPendingBalance = booking.Status == BookingStatus.DepositPaid && booking.PaymentStatus == PaymentStatus.DepositPaid;
        if (!isPendingInitial && !isPendingBalance)
        {
            return Result.Failure<(IPaymentGateway, Booking, OperatorPaymentChannel?, DateTimeOffset?)>(
                PaymentErrorCodes.PaymentBookingNotEligible, "The booking is not eligible for payment.");
        }

        var scheduleInfo = await dbContext.TourSchedules.AsNoTracking()
            .Where(ts => ts.Id == booking.TourScheduleId)
            .Select(ts => new { ts.StartAtUtc, OperatorUserId = ts.Tour != null ? ts.Tour.OperatorUserId : 0L })
            .FirstOrDefaultAsync(cancellationToken);

        if (booking.PaymentFlow == PaymentFlow.PlatformCollectedLegacy)
            return Result.Success((paymentGateway, booking, (OperatorPaymentChannel?)null, scheduleInfo?.StartAtUtc));

        var operatorUserId = scheduleInfo?.OperatorUserId ?? 0L;

        // OperatorDirect: resolve the TO's Ready channel — no fallback (CR-01).
        var channel = await dbContext.OperatorPaymentChannels
            .FirstOrDefaultAsync(
                c => c.TourOperatorUserId == operatorUserId && c.Status == OperatorPaymentChannel.StatusReady,
                cancellationToken);

        if (channel is null)
        {
            return Result.Failure<(IPaymentGateway, Booking, OperatorPaymentChannel?, DateTimeOffset?)>(
                PaymentErrorCodes.ChannelNotReady,
                "The tour operator's payment channel is not ready. Please try again later or contact support.");
        }

        string clientId, apiKey, checksumKey;
        try
        {
            clientId = credentialProtector.Unprotect(channel.ClientIdRef!);
            apiKey = credentialProtector.Unprotect(channel.ApiKeyRef!);
            checksumKey = credentialProtector.Unprotect(channel.ChecksumKeyRef!);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to decrypt credentials for operator channel {ChannelId}", channel.Id);
            return Result.Failure<(IPaymentGateway, Booking, OperatorPaymentChannel?, DateTimeOffset?)>(
                PaymentErrorCodes.ChannelNotReady,
                "The tour operator's payment channel is temporarily unavailable.");
        }

        var snapshot = new OperatorChannelSnapshot(
            clientId, apiKey, checksumKey,
            ReturnUrl: paymentOptions.PayOs.ReturnUrl,
            CancelUrl: paymentOptions.PayOs.CancelUrl);

        return Result.Success((operatorGatewayFactory.Create(snapshot), booking, (OperatorPaymentChannel?)channel, scheduleInfo?.StartAtUtc));
    }

    private async Task<Result<PaymentLinkClaim>> ClaimPaymentTransactionAsync(
        Booking booking,
        OperatorPaymentChannel? channel,
        IPaymentGateway? gateway,
        DateTimeOffset? scheduleStartAtUtc,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // The booking was read by ResolveGatewayAsync before this transaction opened — a
        // concurrent webhook could have confirmed or cancelled it in between. Re-querying alone
        // is not enough: this same booking instance is already tracked by this DbContext (it
        // came from ResolveGatewayAsync on the same context), so EF Core's identity resolution
        // hands back the *same, stale* in-memory object on a plain re-query instead of the row
        // SQL Server just returned — an explicit ReloadAsync is required to actually refresh its
        // property values. Nor is a plain re-read enough on its own for the race itself: if this
        // path only reads the booking and writes elsewhere (the "reuse an existing link" branch
        // touches no rows at all), there is no write-write conflict for SQL Server to serialize
        // against, so a concurrent webhook's own Booking UPDATE can still commit on either side
        // of this read without ever blocking it. Taking the UPDLOCK/HOLDLOCK explicitly forces
        // exactly that conflict — this call blocks until any already-committed concurrent writer
        // has finished, and holds the lock until this transaction ends.
        await dbContext.AcquireBookingLockAsync(booking.Id, cancellationToken);
        await dbContext.ReloadBookingAsync(booking, cancellationToken);
        if (booking.PaymentStatus == PaymentStatus.Paid)
        {
            return Result.Failure<PaymentLinkClaim>(
                PaymentErrorCodes.PaymentBookingNotEligible, "The booking is not eligible for payment.");
        }

        DateTimeOffset? bookingCutoffAtUtc = scheduleStartAtUtc?.Subtract(TourSchedule.BookingCutoffBeforeDeparture);

        if (booking.Status == BookingStatus.PendingPayment)
        {
            // BR-154: payment started within 72h of departure is refused and the hold is released.
            if (bookingCutoffAtUtc.HasValue && now >= bookingCutoffAtUtc.Value)
            {
                await ExpirePendingHoldAsync(booking, now, cancellationToken);
                return Result.Failure<PaymentLinkClaim>(
                    PaymentErrorCodes.PaymentBookingCutoffReached,
                    "Payment is no longer accepted within 72 hours of departure. Your booking has been released.");
            }

            // Expiry is checked inside the tx so its save is atomic with other booking state changes.
            bool depositDeadlineReached = booking.PaymentPlan == BookingPaymentPlan.Deposit
                && booking.BalanceDueAtUtc.HasValue
                && booking.BalanceDueAtUtc.Value <= now;
            if ((booking.PaymentExpiresAtUtc.HasValue && booking.PaymentExpiresAtUtc.Value <= now) || depositDeadlineReached)
            {
                await ExpirePendingHoldAsync(booking, now, cancellationToken);
                return Result.Failure<PaymentLinkClaim>(
                    PaymentErrorCodes.PaymentBookingExpired, "The booking payment window has expired.");
            }
        }
        else if (booking.Status == BookingStatus.DepositPaid)
        {
            if ((booking.BalanceDueAtUtc.HasValue && now >= booking.BalanceDueAtUtc.Value)
                || (bookingCutoffAtUtc.HasValue && now >= bookingCutoffAtUtc.Value))
            {
                return Result.Failure<PaymentLinkClaim>(
                    PaymentErrorCodes.PaymentBalanceDeadlinePassed,
                    "The balance settlement deadline for this booking has passed.");
            }
        }
        else
        {
            return Result.Failure<PaymentLinkClaim>(
                PaymentErrorCodes.PaymentBookingNotEligible, "The booking is not eligible for payment.");
        }

        PaymentInstallmentType installmentType = booking.Status == BookingStatus.DepositPaid
            ? PaymentInstallmentType.Balance
            : booking.PaymentPlan == BookingPaymentPlan.Deposit
                ? PaymentInstallmentType.Deposit
                : PaymentInstallmentType.Full;

        decimal installmentAmount = installmentType switch
        {
            PaymentInstallmentType.Deposit => booking.DepositAmount ?? booking.TotalAmount,
            PaymentInstallmentType.Balance => booking.BalanceAmount,
            _ => booking.TotalAmount,
        };

        if (installmentAmount <= 0m)
        {
            return Result.Failure<PaymentLinkClaim>(
                PaymentErrorCodes.PaymentBookingNotEligible, "No payable amount remains for this booking.");
        }

        var existingPending = await dbContext.PaymentTransactions
            .Where(t => t.BookingId == booking.Id && t.Status == PaymentTransactionStatus.Pending)
            .OrderByDescending(t => t.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingPending is not null)
        {
            if ((existingPending.ExpiresAtUtc.HasValue && existingPending.ExpiresAtUtc.Value <= now)
                || existingPending.InstallmentType != installmentType)
            {
                existingPending.MarkExpired(null, now);
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            else if (!string.IsNullOrWhiteSpace(existingPending.CheckoutUrl))
            {
                if (booking.PaymentFlow == PaymentFlow.OperatorDirect
                    && (existingPending.OperatorChannelId is null || existingPending.OperatorChannelVersion is not > 0
                        || string.IsNullOrWhiteSpace(existingPending.OperatorChecksumKeyRef)))
                    return Result.Failure<PaymentLinkClaim>(PaymentErrorCodes.PaymentReconciliationRequired,
                        "This older payment link requires reconciliation before another payment can be requested.");
                return Result.Success(PaymentLinkClaim.Reuse(booking, MapResponse(existingPending, booking)));
            }
            else
            {
                return Result.Failure<PaymentLinkClaim>(
                    PaymentErrorCodes.PaymentGatewayUnavailable,
                    "The payment link is being prepared. Please try again shortly.");
            }
        }

        var linkExpiry = GetLinkExpiry(booking, installmentType, bookingCutoffAtUtc, now);
        var transaction = PaymentTransaction.Create(
            bookingId: booking.Id,
            gateway: gateway!.Gateway,
            amount: installmentAmount,
            orderCode: GenerateOrderCode(now),
            createdAtUtc: now,
            expiresAtUtc: linkExpiry,
            currency: PaymentTransaction.DefaultCurrency,
            installmentType: installmentType);

        if (channel is not null)
        {
            if (!await dbContext.OperatorPaymentChannels.AnyAsync(c => c.Id == channel.Id
                && c.ChannelVersion == channel.ChannelVersion && c.Status == OperatorPaymentChannel.StatusReady, cancellationToken))
                return Result.Failure<PaymentLinkClaim>(PaymentErrorCodes.ChannelNotReady, "The channel changed before payment creation.");
            transaction.BindOperatorChannel(channel.Id, channel.ChannelVersion, channel.ChecksumKeyRef!);
        }

        // Persist the Pending claim before calling the external gateway. The filtered unique
        // index and serializable transaction guarantee one active attempt per booking.
        dbContext.PaymentTransactions.Add(transaction);
        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success(PaymentLinkClaim.Create(booking, transaction));
    }

    private async Task ExpirePendingHoldAsync(Booking booking, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (booking.Status == BookingStatus.PendingPayment)
        {
            // Force-expire hold if cutoff or deposit deadline arrived ahead of PaymentExpiresAtUtc.
            DateTimeOffset expireStamp = booking.PaymentExpiresAtUtc.HasValue && booking.PaymentExpiresAtUtc.Value > now
                ? booking.PaymentExpiresAtUtc.Value
                : now;
            await BookingExpiryEffects.ExpireAsync(dbContext, booking, expireStamp, cancellationToken);
            var activePending = await dbContext.PaymentTransactions
                .Where(t => t.BookingId == booking.Id && t.Status == PaymentTransactionStatus.Pending)
                .ToListAsync(cancellationToken);
            foreach (var tx in activePending)
                tx.MarkExpired(null, now);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private DateTimeOffset? GetLinkExpiry(
        Booking booking,
        PaymentInstallmentType installmentType,
        DateTimeOffset? bookingCutoffAtUtc,
        DateTimeOffset now)
    {
        DateTimeOffset? linkExpiry = installmentType == PaymentInstallmentType.Balance
            ? booking.BalanceDueAtUtc
            : booking.PaymentExpiresAtUtc;

        if (bookingCutoffAtUtc.HasValue && (!linkExpiry.HasValue || bookingCutoffAtUtc.Value < linkExpiry.Value))
            linkExpiry = bookingCutoffAtUtc.Value;

        if (booking.PaymentPlan == BookingPaymentPlan.Deposit && booking.BalanceDueAtUtc.HasValue
            && (!linkExpiry.HasValue || booking.BalanceDueAtUtc.Value < linkExpiry.Value))
            linkExpiry = booking.BalanceDueAtUtc.Value;

        if (booking.PaymentFlow == PaymentFlow.OperatorDirect)
        {
            // CR-03: 15-minute real UTC cap for OperatorDirect (not configurable).
            var directCap = now.AddMinutes(OperatorDirectLinkExpiryMinutes);
            if (!linkExpiry.HasValue || directCap < linkExpiry.Value)
                linkExpiry = directCap;
        }
        else if (paymentOptions.Mock.ExpiryMinutes > 0)
        {
            var mockExpiry = now.AddMinutes(paymentOptions.Mock.ExpiryMinutes);
            if (!linkExpiry.HasValue || mockExpiry < linkExpiry.Value)
                linkExpiry = mockExpiry;
        }
        else if (installmentType == PaymentInstallmentType.Balance)
        {
            // Balance links still cap to a reasonable session window when no Mock expiry is set.
            var defaultCap = now.AddMinutes(OperatorDirectLinkExpiryMinutes);
            if (!linkExpiry.HasValue || defaultCap < linkExpiry.Value)
                linkExpiry = defaultCap;
        }

        return linkExpiry;
    }

    private static string BuildGatewayDescription(string bookingCode, PaymentInstallmentType installmentType) =>
        installmentType switch
        {
            PaymentInstallmentType.Deposit => $"TM {bookingCode} COC",
            PaymentInstallmentType.Balance => $"TM {bookingCode} SD",
            _ => $"TM {bookingCode}",
        };

    private sealed record PaymentLinkClaim(
        Booking Booking,
        PaymentTransaction? Transaction,
        CreatePaymentLinkResponse? ExistingResponse)
    {
        public static PaymentLinkClaim Create(Booking booking, PaymentTransaction transaction) =>
            new(booking, transaction, null);

        public static PaymentLinkClaim Reuse(Booking booking, CreatePaymentLinkResponse response) =>
            new(booking, null, response);
    }

    private static CreatePaymentLinkResponse MapResponse(PaymentTransaction transaction, Booking booking) =>
        new(
            PaymentId: transaction.Id,
            BookingId: transaction.BookingId,
            Gateway: transaction.Gateway.ToString(),
            CheckoutUrl: transaction.CheckoutUrl ?? string.Empty,
            Status: transaction.Status.ToString(),
            Amount: transaction.Amount,
            Currency: transaction.Currency,
            QrCode: transaction.QrCode,
            PaymentLinkExpiresAtUtc: transaction.ExpiresAtUtc,
            BookingPaymentExpiresAtUtc: booking.PaymentExpiresAtUtc,
            InstallmentType: transaction.InstallmentType.ToString(),
            BalanceDueAtUtc: booking.BalanceDueAtUtc);

    private static long GenerateOrderCode(DateTimeOffset now)
    {
        var timestamp = now.ToUnixTimeMilliseconds();
        return timestamp > 0 ? timestamp : Math.Abs(timestamp) + 1;
    }

    private static string AppendBookingId(string callbackUrl, long bookingId)
    {
        var separator = callbackUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{callbackUrl}{separator}bookingId={bookingId}";
    }
}