using System.Globalization;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Application.Features.Traveler.Invoices.Common;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Payments.Common;

public sealed class PaymentCompletionProcessor(
    IApplicationDbContext dbContext,
    IDateTimeProvider clock,
    IBookingInvoiceEmailQueue? invoiceEmailQueue = null) : IPaymentCompletionProcessor
{
    private static readonly CultureInfo VietnamCulture = CultureInfo.GetCultureInfo("vi-VN");

    private const int MaxAttempts = 3;

    public async Task<Result<PaymentCompletionResult>> CompleteAsync(
        long? transactionId,
        long? orderCode,
        PaymentTransactionStatus outcome,
        string? gatewayRef,
        string? rawResponse,
        decimal? verifiedAmount,
        string? verifiedCurrency,
        CancellationToken cancellationToken, DateTimeOffset? verifiedPaidAtUtc = null)
    {
        // Bounded retry coordinator: only a concurrent winner of the unique
        // Itineraries.source_booking_id index (or a deadlock victim) may be re-run; every
        // other persistence failure propagates untouched. The final attempt is never caught.
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var completion = await dbContext.ExecuteInSerializableTransactionAsync(
                    token => CompleteOnceAsync(transactionId, orderCode, outcome, gatewayRef,
                        rawResponse, verifiedAmount, verifiedCurrency, token, verifiedPaidAtUtc),
                    cancellationToken);

                if (completion.IsSuccess
                    && completion.Value.StatusChanged
                    && outcome == PaymentTransactionStatus.Success
                    && completion.Value.Transaction.Status == PaymentTransactionStatus.Success
                    && completion.Value.Booking.Status is BookingStatus.Confirmed or BookingStatus.Completed
                    && completion.Value.Booking.PaymentStatus != PaymentStatus.Unpaid)
                {
                    invoiceEmailQueue?.TryEnqueue(new BookingInvoiceEmailDispatch(
                        completion.Value.Booking.Id,
                        completion.Value.Transaction.Id));
                }

                return completion;
            }
            catch (DbUpdateException exception) when (attempt < MaxAttempts
                && (dbContext.IsSourceBookingUniqueConflict(exception)
                    || dbContext.IsDeadlock(exception)))
            {
                dbContext.ClearTrackedEntities();
            }
            catch (Exception exception) when (attempt < MaxAttempts
                && dbContext.IsDeadlock(exception))
            {
                // Reads can surface SQL Server error 1205 directly instead of wrapping it in
                // DbUpdateException. Retry those deadlocks through the same bounded loop.
                dbContext.ClearTrackedEntities();
            }
        }
    }

    private async Task<Result<PaymentCompletionResult>> CompleteOnceAsync(
        long? transactionId,
        long? orderCode,
        PaymentTransactionStatus outcome,
        string? gatewayRef,
        string? rawResponse,
        decimal? verifiedAmount,
        string? verifiedCurrency,
        CancellationToken cancellationToken, DateTimeOffset? verifiedPaidAtUtc)
    {
        if (transactionId is not > 0 && orderCode is not > 0)
        {
            return Result.Failure<PaymentCompletionResult>(
                PaymentErrorCodes.PaymentNotFound, "Payment transaction identification is required.");
        }

        PaymentTransaction? transaction = null;
        if (transactionId is > 0)
        {
            transaction = await dbContext.PaymentTransactions
                .Include(t => t.Booking)
                .FirstOrDefaultAsync(t => t.Id == transactionId.Value, cancellationToken);
        }
        else if (orderCode is > 0)
        {
            transaction = await dbContext.PaymentTransactions
                .Include(t => t.Booking)
                .FirstOrDefaultAsync(t => t.OrderCode == orderCode.Value, cancellationToken);
        }

        if (transaction is null)
        {
            return Result.Failure<PaymentCompletionResult>(
                PaymentErrorCodes.PaymentNotFound, "Payment transaction was not found.");
        }

        var booking = transaction.Booking
            ?? await dbContext.Bookings.FirstOrDefaultAsync(b => b.Id == transaction.BookingId, cancellationToken);

        if (booking is null)
        {
            return Result.Failure<PaymentCompletionResult>(
                PaymentErrorCodes.PaymentNotFound, "Booking associated with transaction was not found.");
        }

        if (verifiedAmount.HasValue && verifiedAmount.Value != transaction.Amount)
        {
            await PaymentCallbackAudit.RecordRejectionAsync(
                dbContext, transaction.Id, clock.UtcNow, PaymentCallbackAudit.AmountMismatch, cancellationToken);
            return Result.Failure<PaymentCompletionResult>(
                PaymentErrorCodes.PaymentCallbackInvalid, PaymentCallbackAudit.AmountMismatch);
        }

        if (!string.IsNullOrWhiteSpace(verifiedCurrency) &&
            !string.Equals(verifiedCurrency.Trim(), transaction.Currency, StringComparison.OrdinalIgnoreCase))
        {
            await PaymentCallbackAudit.RecordRejectionAsync(
                dbContext, transaction.Id, clock.UtcNow, PaymentCallbackAudit.CurrencyMismatch, cancellationToken);
            return Result.Failure<PaymentCompletionResult>(
                PaymentErrorCodes.PaymentCallbackInvalid, PaymentCallbackAudit.CurrencyMismatch);
        }

        var now = clock.UtcNow;
        var statusChanged = false;
        var acceptedPayment = false;
        long? operatorUserId = null;

        var effectivePaidAt = verifiedPaidAtUtc ?? now;
        bool isBookingExpired = booking.Status == BookingStatus.Expired;
        bool isTransactionExpired = transaction.Status == PaymentTransactionStatus.Expired
            && booking.Status != BookingStatus.Cancelled;
        bool isPendingPastDeadline = booking.Status == BookingStatus.PendingPayment
            && (booking.IsPaymentDeadlineReached(effectivePaidAt)
                || (transaction.InstallmentType == PaymentInstallmentType.Deposit
                    && booking.IsBalanceDeadlineReached(effectivePaidAt)));

        if (outcome == PaymentTransactionStatus.Success
            && booking.PaymentFlow == PaymentFlow.OperatorDirect
            && (isBookingExpired || isTransactionExpired || isPendingPastDeadline)
            && verifiedAmount is { } amount && amount > 0 && amount == decimal.Truncate(amount)
            && amount <= long.MaxValue
            && string.Equals(verifiedCurrency, PaymentTransaction.DefaultCurrency, StringComparison.OrdinalIgnoreCase))
        {
            if (isPendingPastDeadline)
            {
                DateTimeOffset expireStamp = booking.PaymentExpiresAtUtc is { } holdDeadline
                    && holdDeadline > effectivePaidAt
                    ? holdDeadline
                    : effectivePaidAt;
                await BookingExpiryEffects.ExpireAsync(dbContext, booking, expireStamp, cancellationToken);
            }

            var exists = await dbContext.DirectRefundCases.AnyAsync(
                item => item.BookingId == booking.Id
                    && item.SourceType == DirectRefundCase.SourceLatePayment
                    && item.SourceRefId == transaction.Id, cancellationToken);
            if (!exists)
            {
                transaction.MarkExpired(rawResponse, now);
                transaction.RecordLateGatewayNotification(gatewayRef, rawResponse, now);
                dbContext.DirectRefundCases.Add(DirectRefundCase.Create(
                    booking.Id, DirectRefundCase.SourceLatePayment, (long)amount, (long)amount, now, transaction.Id));
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            return Result.Success(new PaymentCompletionResult(transaction, booking, !exists));
        }

        // A Balance webhook can arrive after BalancePaymentLifecycleProcessor has already
        // forfeited the deposit on overdue (Status Cancelled, PaymentStatus DepositForfeited) and
        // marked this same transaction Expired — the gateway still took the traveler's money even
        // though the local state moved on. Neither switch-case below handles a Cancelled booking,
        // so without this guard the payment would be silently dropped: no refund case, no audit.
        if (outcome == PaymentTransactionStatus.Success
            && transaction.InstallmentType == PaymentInstallmentType.Balance
            && booking.Status == BookingStatus.Cancelled
            && booking.PaymentStatus == PaymentStatus.DepositForfeited
            && verifiedAmount is { } balanceAmount && balanceAmount > 0 && balanceAmount == decimal.Truncate(balanceAmount)
            && balanceAmount <= long.MaxValue && verifiedCurrency == "VND")
        {
            var balanceRefundExists = await dbContext.DirectRefundCases.AnyAsync(
                item => item.BookingId == booking.Id
                    && item.SourceType == DirectRefundCase.SourceLatePayment
                    && item.SourceRefId == transaction.Id, cancellationToken);
            if (!balanceRefundExists)
            {
                transaction.RecordLateGatewayNotification(gatewayRef, rawResponse, now);
                dbContext.DirectRefundCases.Add(DirectRefundCase.Create(
                    booking.Id, DirectRefundCase.SourceLatePayment, (long)balanceAmount, (long)balanceAmount,
                    now, transaction.Id));
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            return Result.Success(new PaymentCompletionResult(transaction, booking, !balanceRefundExists));
        }

        switch (outcome)
        {
            case PaymentTransactionStatus.Success:
                if (transaction.InstallmentType == PaymentInstallmentType.Balance
                    && booking.Status == BookingStatus.DepositPaid
                    && booking.IsBalanceDeadlineReached(effectivePaidAt))
                {
                    if (booking.ForfeitDepositOnOverdue(effectivePaidAt))
                    {
                        var overdueSchedule = await dbContext.TourSchedules
                            .SingleOrDefaultAsync(candidate => candidate.Id == booking.TourScheduleId, cancellationToken);
                        if (overdueSchedule is not null && overdueSchedule.ReservedCapacity >= booking.Quantity)
                            overdueSchedule.ReleaseCapacity(booking.Quantity);

                        dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
                            actorUserId: null,
                            AuditActionTypes.BookingBalanceOverdueCancelled,
                            AuditEntityTypes.Booking,
                            booking.Id,
                            now,
                            AuditOutcome.Success,
                            Booking.BalanceOverdueCancelReason));
                        statusChanged = true;
                    }

                    if (transaction.MarkExpired(rawResponse, now))
                        statusChanged = true;

                    transaction.RecordLateGatewayNotification(gatewayRef, rawResponse, now);

                    if (verifiedAmount is { } overdueBalanceAmount && overdueBalanceAmount > 0
                        && overdueBalanceAmount == decimal.Truncate(overdueBalanceAmount)
                        && overdueBalanceAmount <= long.MaxValue
                        && string.Equals(verifiedCurrency, PaymentTransaction.DefaultCurrency, StringComparison.OrdinalIgnoreCase))
                    {
                        var overdueRefundExists = await dbContext.DirectRefundCases.AnyAsync(
                            item => item.BookingId == booking.Id
                                && item.SourceType == DirectRefundCase.SourceLatePayment
                                && item.SourceRefId == transaction.Id, cancellationToken);
                        if (!overdueRefundExists)
                        {
                            dbContext.DirectRefundCases.Add(DirectRefundCase.Create(
                                booking.Id, DirectRefundCase.SourceLatePayment,
                                (long)overdueBalanceAmount, (long)overdueBalanceAmount, now, transaction.Id));
                            statusChanged = true;
                        }
                    }

                    break;
                }

                if (transaction.Status == PaymentTransactionStatus.Pending)
                {
                    var operatorDetails = await dbContext.TourSchedules
                        .Where(schedule => schedule.Id == booking.TourScheduleId)
                        .Select(schedule => new
                        {
                            schedule.Tour.OperatorUserId,
                            CommissionRate = dbContext.OperatorProfiles
                                .Where(profile => profile.UserId == schedule.Tour.OperatorUserId)
                                .Select(profile => profile.CommissionRate)
                                .FirstOrDefault(),
                        })
                        .FirstOrDefaultAsync(cancellationToken);
                    operatorUserId = operatorDetails?.OperatorUserId;
                    transaction.MarkSuccess(gatewayRef, rawResponse, now, operatorDetails?.CommissionRate ?? 0);
                    statusChanged = true;
                    acceptedPayment = true;
                }
                else if (transaction.Status != PaymentTransactionStatus.Success)
                {
                    // A terminal transaction must never be reopened by a late PayOS webhook.
                    // Retain its gateway evidence for reconciliation/refund processing instead.
                    transaction.RecordLateGatewayNotification(gatewayRef, rawResponse, now);
                }

                // Decision 6 & 8: If booking is still eligible, transition according to installment type.
                // If booking has already expired or been cancelled, keep terminal and do not reinstate.
                if (acceptedPayment && transaction.InstallmentType == PaymentInstallmentType.Deposit
                    && booking.Status == BookingStatus.PendingPayment)
                {
                    if (booking.IsPaymentDeadlineReached(now)
                        || (booking.BalanceDueAtUtc.HasValue && now >= booking.BalanceDueAtUtc.Value))
                    {
                        DateTimeOffset expireStamp = booking.PaymentExpiresAtUtc.HasValue && booking.PaymentExpiresAtUtc.Value > now
                            ? booking.PaymentExpiresAtUtc.Value
                            : now;
                        await BookingExpiryEffects.ExpireAsync(dbContext, booking, expireStamp, cancellationToken);
                    }
                    else if (booking.MarkDepositPaid(transaction.Amount, now))
                    {
                        // D5: deposit reserves seats without issuing e-ticket QR or BookedTour itinerary.
                        AddDepositConfirmationNotice(booking, booking.TravelerUserId, now);
                        if (operatorUserId is > 0)
                            AddDepositConfirmationNotice(booking, operatorUserId.Value, now);
                        statusChanged = true;
                    }
                }
                else if (acceptedPayment && transaction.InstallmentType == PaymentInstallmentType.Balance
                    && booking.Status == BookingStatus.DepositPaid)
                {
                    if (booking.MarkBalancePaid(transaction.Amount, effectivePaidAt))
                    {
                        booking.IssueTicket(now);
                        AddConfirmationNotice(booking, booking.TravelerUserId, now);
                        if (operatorUserId is > 0)
                            AddConfirmationNotice(booking, operatorUserId.Value, now);
                        statusChanged = true;
                        await MaterializeAndEnsureTravelGroupAsync(
                            booking, now, cancellationToken);
                    }
                }
                else if (acceptedPayment && booking.Status == BookingStatus.PendingPayment)
                {
                    if (booking.IsPaymentDeadlineReached(verifiedPaidAtUtc ?? now))
                    {
                        await BookingExpiryEffects.ExpireAsync(dbContext, booking, now, cancellationToken);
                    }
                    else
                    {
                        // UC-29: only the transition to Confirmed issues the ticket, so repeated or late
                        // notifications never create a second one (UC-28 10.a2). The QR is issued on first view.
                        if (booking.MarkPaid(verifiedPaidAtUtc ?? now))
                        {
                            booking.IssueTicket(now);
                            AddConfirmationNotice(booking, booking.TravelerUserId, now);
                            if (operatorUserId is > 0)
                                AddConfirmationNotice(booking, operatorUserId.Value, now);
                        }
                        statusChanged = true;
                        await MaterializeAndEnsureTravelGroupAsync(
                            booking, now, cancellationToken);
                    }
                }
                break;

            case PaymentTransactionStatus.Cancelled:
                if (transaction.Status == PaymentTransactionStatus.Pending)
                {
                    transaction.MarkCancelled(rawResponse, now);
                    statusChanged = true;
                }
                // Decision 2: Booking remains PendingPayment until its normal expiry
                break;

            case PaymentTransactionStatus.Expired:
                if (transaction.Status == PaymentTransactionStatus.Pending)
                {
                    transaction.MarkExpired(rawResponse, now);
                    statusChanged = true;
                }
                // Check if booking hold has expired too
                if (booking.Status == BookingStatus.PendingPayment && booking.IsPaymentDeadlineReached(now))
                {
                    await BookingExpiryEffects.ExpireAsync(dbContext, booking, now, cancellationToken);
                    statusChanged = true;
                }
                break;

            case PaymentTransactionStatus.Failed:
                if (transaction.Status == PaymentTransactionStatus.Pending)
                {
                    transaction.MarkFailed(rawResponse, now);
                    statusChanged = true;
                }
                break;
        }

        if (outcome == PaymentTransactionStatus.Success
            && booking.PaymentFlow == PaymentFlow.PlatformCollectedLegacy
            && (booking.Status == BookingStatus.Expired || transaction.Status == PaymentTransactionStatus.Expired)
            && (verifiedAmount ?? transaction.Amount) > 0m)
        {
            bool refundExists = await dbContext.Refunds.AnyAsync(
                r => r.BookingId == booking.Id && r.TransactionId == transaction.Id,
                cancellationToken);
            if (!refundExists)
            {
                dbContext.Refunds.Add(Refund.CreateForLatePayment(
                    booking.Id,
                    transaction.Id,
                    verifiedAmount ?? transaction.Amount,
                    now));
                statusChanged = true;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(new PaymentCompletionResult(transaction, booking, statusChanged));
    }

    private void AddDepositConfirmationNotice(Booking booking, long recipientId, DateTimeOffset now)
    {
        string dueText = booking.BalanceDueAtUtc.HasValue
            ? booking.BalanceDueAtUtc.Value.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + " (giờ Việt Nam)"
            : string.Empty;
        dbContext.Notifications.Add(new Notification
        {
            UserId = recipientId,
            Channel = NotificationChannel.InApp,
            Type = Notification.DepositConfirmedType,
            Title = "Đã xác nhận đặt cọc",
            Body = $"Đơn {booking.BookingCode} đã thanh toán cọc {booking.PaidAmount.ToString("N0", VietnamCulture)} VNĐ. Số dư còn lại {booking.BalanceAmount.ToString("N0", VietnamCulture)} VNĐ cần tất toán trước {dueText}.",
            RelatedEntityType = Notification.BookingRelatedEntityType,
            RelatedEntityId = booking.Id,
            CreatedAtUtc = now,
        });
    }

    private void AddConfirmationNotice(Booking booking, long recipientId, DateTimeOffset now)
    {
        dbContext.Notifications.Add(new Notification
        {
            UserId = recipientId,
            Channel = NotificationChannel.InApp,
            Type = Notification.PaymentConfirmedType,
            Title = "Đã xác nhận thanh toán",
            Body = $"TripMate đã xác nhận thanh toán cho đơn đặt tour {booking.BookingCode}.",
            RelatedEntityType = Notification.BookingRelatedEntityType,
            RelatedEntityId = booking.Id,
            CreatedAtUtc = now,
        });
    }

    private async Task MaterializeAndEnsureTravelGroupAsync(
        Booking booking, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (departure, itinerary) = await MaterializeBookedTourItineraryAsync(
            booking, now, cancellationToken);
        if (departure?.Tour is not null && itinerary is not null)
        {
            await EnsureTourTravelGroupAsync(
                booking, departure, itinerary, now, cancellationToken);
        }
    }

    private async Task<(TourSchedule? Departure, Itinerary? Itinerary)> MaterializeBookedTourItineraryAsync(
        Booking booking, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var departure = await dbContext.TourSchedules
            .Include(scheduleEntity => scheduleEntity.Tour)
            .ThenInclude(tour => tour.ItineraryItems)
            .FirstOrDefaultAsync(scheduleEntity => scheduleEntity.Id == booking.TourScheduleId,
                cancellationToken);

        // UC-70 exact commercial session identity: the paid booking gets one immutable
        // BookedTour itinerary snapshot. Gateway replays skip the MarkPaid branch and the
        // SourceBookingId guard keeps concurrent confirmations idempotent; the unique
        // filtered index IX_Itineraries_SourceBookingId is the final race protection.
        var existingItinerary = await dbContext.Itineraries.FirstOrDefaultAsync(
            candidate => candidate.SourceBookingId == booking.Id, cancellationToken);
        if (existingItinerary is not null)
        {
            return (departure, existingItinerary);
        }

        if (departure?.Tour is null)
        {
            AuditMaterializationFailure(booking, BookedTourItineraryMaterializer.DepartureNotFoundFailureCode, now);
            return (null, null);
        }

        BookedTourItineraryMaterializer.MaterializationResult materialized =
            BookedTourItineraryMaterializer.Materialize(departure.Tour, departure, booking, now);
        if (materialized.Itinerary is null)
        {
            // Payment truth survives: the gateway acknowledgement and the confirmed booking
            // are still committed; the operational failure is recorded for recovery instead
            // of persisting a misleading empty Active itinerary or inventing times.
            AuditMaterializationFailure(booking, materialized.FailureCode!, now);
            return (departure, null);
        }

        dbContext.Itineraries.Add(materialized.Itinerary);
        return (departure, materialized.Itinerary);
    }

    private async Task EnsureTourTravelGroupAsync(
        Booking booking,
        TourSchedule departure,
        Itinerary itinerary,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var operatorUserId = departure.Tour.OperatorUserId;
        var tourId = departure.Tour.Id;
        var departureStartUtc = departure.StartAtUtc;

        var existingGroup = await dbContext.TravelGroups
            .Include(group => group.GroupMembers)
            .FirstOrDefaultAsync(
                group => group.HostUserId == operatorUserId
                    && group.Status == TravelGroupStatus.Active
                    && group.Itinerary.SourceType == Itinerary.BookedTourSourceType
                    && group.Itinerary.SourceTourId == tourId
                    && group.Itinerary.ValidFromUtc == departureStartUtc,
                cancellationToken);

        if (existingGroup is not null)
        {
            var existingMember = existingGroup.GroupMembers
                .FirstOrDefault(member => member.UserId == booking.TravelerUserId);
            if (existingMember is null)
            {
                var newMember = GroupMember.CreateMember(existingGroup, booking.TravelerUserId, now);
                existingGroup.AddMember(newMember);
                dbContext.GroupMembers.Add(newMember);
            }
            else if (existingMember.Status != GroupMemberStatus.Active)
            {
                existingMember.Reactivate(now);
            }

            return;
        }

        var groupName = FormatTourGroupName(
            departure.Tour.Title,
            booking.BookingCode,
            departureStartUtc,
            departure.Tour.TimeZoneId);

        var group = TravelGroup.CreateForItinerary(itinerary, operatorUserId, groupName, now);
        group.AddMember(GroupMember.CreateHost(group, operatorUserId, now));
        if (booking.TravelerUserId != operatorUserId)
        {
            group.AddMember(GroupMember.CreateMember(group, booking.TravelerUserId, now));
        }

        dbContext.TravelGroups.Add(group);
    }

    private static string FormatTourGroupName(
        string? tourTitle,
        string bookingCode,
        DateTimeOffset departureStartUtc,
        string? timeZoneId)
    {
        var resolvedTz = TimeZoneInfo.TryFindSystemTimeZoneById(
            (timeZoneId ?? Tour.DefaultTimeZoneId).Trim(), out var tz)
            ? tz
            : TimeZoneInfo.Utc;
        var localStart = TimeZoneInfo.ConvertTime(departureStartUtc, resolvedTz);
        var suffix = string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            " ({0:dd/MM/yyyy})",
            localStart);
        var rawBase = string.IsNullOrWhiteSpace(tourTitle)
            ? bookingCode.Trim()
            : tourTitle.Trim();
        var maxBaseLength = Math.Max(1, 150 - suffix.Length);
        var baseName = rawBase.Length > maxBaseLength
            ? rawBase[..maxBaseLength].TrimEnd()
            : rawBase;
        return string.Concat(baseName, suffix);
    }

    private void AuditMaterializationFailure(Booking booking, string failureCode, DateTimeOffset now)
    {
        // System workflow outcome: no traveler or operator performed the failed step, so the
        // audit actor stays null (the repository's convention for system records).
        dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
            actorUserId: null,
            AuditActionTypes.BookingItineraryMaterializationFailed,
            AuditEntityTypes.Booking, booking.Id, now, AuditOutcome.Failure,
            $"Booked-tour itinerary materialization failed: {failureCode}."));
    }
}