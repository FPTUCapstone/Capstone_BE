using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Application.Features.Bookings.DirectRefunds.Create;
using TripMate.Application.Features.Bookings.Refunds;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Bookings.Cancel;

public sealed class CancelBookingCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IBookingCancellationPersistenceErrorClassifier persistenceErrors,
    IPiiProtector? piiProtector = null)
    : IRequestHandler<CancelBookingCommand, Result<CancelBookingResponse>>
{
    private const int MaxDeadlockAttempts = 3;
    private const int ReturnDeadlineWorkingDays = 3;

    public async Task<Result<CancelBookingResponse>> Handle(
        CancelBookingCommand request,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long actorUserId || actorUserId <= 0
            || !TryGetActor(currentUser.Role, out var actor))
        {
            return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.Unauthorized,
                "An authenticated Traveler or Tour Operator account is required.");
        }

        if (request.IdempotencyKey == Guid.Empty)
        {
            return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.IdempotencyPayloadMismatch,
                "A valid Idempotency-Key is required.");
        }

        IReadOnlyList<long>? participantIds = request.ParticipantIds is { Count: > 0 }
            ? request.ParticipantIds.Distinct().OrderBy(id => id).ToList()
            : null;
        string requestHash = ComputeRequestHash(request.BookingId, actor, request.ReasonCategory, request.ReasonDetail,
            request.Confirmed, participantIds);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await dbContext.ExecuteInSerializableTransactionAsync(async transactionCancellationToken =>
                {
                    var existingOperation = await FindOperationAsync(actorUserId, request.IdempotencyKey,
                        transactionCancellationToken);
                    if (existingOperation is not null)
                        return await ReplayOrMismatchAsync(existingOperation, request.BookingId, requestHash,
                            transactionCancellationToken);

                    var booking = await dbContext.Bookings
                        .Include(candidate => candidate.TourSchedule!)
                        .ThenInclude(schedule => schedule.Tour)
                        .Include(candidate => candidate.Tickets)
                        .Include(candidate => candidate.Participants)
                        .SingleOrDefaultAsync(candidate => candidate.Id == request.BookingId, transactionCancellationToken);
                    if (booking is null || booking.TourSchedule is null)
                    {
                        return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.NotFound,
                            "The booking could not be found.");
                    }

                    if (!IsAuthorized(booking, actorUserId, actor))
                    {
                        return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.Forbidden,
                            "You are not permitted to cancel this booking.");
                    }

                    if (!BookingCancelEligibility.Evaluate(booking.Status,
                            booking.Tickets.Any(ticket => ticket.Status == TicketStatus.Used)).CanCancel)
                    {
                        return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.InvalidState,
                            "This booking can no longer be cancelled.");
                    }

                    if (actor == BookingCancellationActor.TourOperator
                        && (string.IsNullOrWhiteSpace(request.ReasonCategory)
                            || string.IsNullOrWhiteSpace(request.ReasonDetail)))
                    {
                        return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.ReasonRequired,
                            "Tour Operator cancellations require a reason category and detail.");
                    }

                    if (participantIds is not null)
                    {
                        return await CancelParticipantsAsync(request, participantIds, booking, actorUserId, actor,
                            requestHash, transactionCancellationToken);
                    }

                    var nowUtc = clock.UtcNow;
                    VerifiedBookingPayments verifiedPayments = await BookingCancellationPaymentVerifier
                        .GetVerifiedPaymentsAsync(dbContext, booking, transactionCancellationToken);
                    PaymentTransaction? successfulPayment = verifiedPayments.IsAmountMatched
                        ? verifiedPayments.LatestPayment
                        : null;
                    var decision = BookingCancellationRefundRules.Evaluate(booking,
                        actor == BookingCancellationActor.Traveler, nowUtc, request.Confirmed, successfulPayment);
                    if (decision.ErrorCode is not null)
                    {
                        return Result.Failure<CancelBookingResponse>(decision.ErrorCode, decision.ErrorMessage!);
                    }

                    // UC-41 6.a1/6.b1 (SRS 3.8.4.2): a missing or amount-mismatched payment never
                    // blocks the cancellation itself (BR-137 covers only the atomicity of the
                    // cancellation + capacity release + refund-request creation, not whether a
                    // refund exists at all) — it only changes what, if anything, gets created.
                    PaymentTransaction? anyPaymentIfMismatched = decision.RefundAmount > 0m && successfulPayment is null
                        ? verifiedPayments.LatestPayment
                        : null;

                    decimal refundAmount = successfulPayment is null && anyPaymentIfMismatched is null
                        ? 0m // 6.a1: no verified payment at all — nothing to refund, MSG136.
                        : decision.RefundAmount;
                    // A zero-percent tier still creates no RefundRequest even when a matching
                    // payment exists — "refundAmount > 0" alone decides whether a Refund is
                    // created at all, below.
                    bool isOperatorDirect = booking.PaymentFlow == PaymentFlow.OperatorDirect;
                    decimal operatorReturnShare = 0m;
                    DateTimeOffset? returnDeadlineAtUtc = null;
                    string refundStatus = refundAmount <= 0m
                        ? "NotRequired"
                        : successfulPayment is not null
                            ? isOperatorDirect ? "OperatorDirectRefund" : nameof(RefundStatus.Pending)
                            : nameof(RefundStatus.Reconciliation); // 6.b1: amount mismatch, escalated.

                    if (!isOperatorDirect && refundAmount > 0m && successfulPayment is not null)
                    {
                        decimal transferredToOperator = await dbContext.PayoutSettlements.AsNoTracking()
                            .Where(settlement => settlement.BookingId == booking.Id &&
                                settlement.Status == PayoutSettlementStatus.Settled)
                            .SumAsync(settlement => (decimal?)settlement.PayoutAmount,
                                transactionCancellationToken) ?? 0m;
                        operatorReturnShare = RefundShareCalculator.CalculateOperatorReturnShare(refundAmount,
                            transferredToOperator, booking.TotalAmount);
                        returnDeadlineAtUtc = operatorReturnShare > 0m
                            ? WorkingDayCalculator.AddWorkingDays(nowUtc, ReturnDeadlineWorkingDays)
                            : null;
                        refundStatus = operatorReturnShare > 0m
                            ? nameof(RefundStatus.AwaitingPartnerReturn)
                            : nameof(RefundStatus.Pending);
                    }

                    var operation = BookingCancellationOperation.Create(booking.Id, actorUserId, actor,
                        request.IdempotencyKey, requestHash, refundAmount, refundStatus, nowUtc);
                    dbContext.BookingCancellationOperations.Add(operation);
                    await dbContext.SaveChangesAsync(transactionCancellationToken);

                    var beforeState = new { status = booking.Status.ToString(), paymentStatus = booking.PaymentStatus.ToString() };
                    string? reason = ComposeReason(request.ReasonCategory, request.ReasonDetail);
                    bool releaseCouponUsage = booking.Status == BookingStatus.PendingPayment &&
                                              booking.PaymentStatus == PaymentStatus.Unpaid;
                    booking.Cancel(nowUtc, reason);
                    booking.TourSchedule.ReleaseCapacity(booking.Quantity);
                    if (releaseCouponUsage)
                        await BookingVoucherUsage.ReleaseAsync(dbContext, booking, transactionCancellationToken);
                    foreach (var ticket in booking.Tickets) ticket.Cancel();
                    await dbContext.RevokeActiveTicketQrCodesAsync(booking.Id, nowUtc, transactionCancellationToken);

                    var initiator = actor == BookingCancellationActor.TourOperator
                        ? RefundInitiator.TourOperator : RefundInitiator.System;
                    Refund? createdRefund = null;
                    if (isOperatorDirect)
                    {
                        if (refundAmount > 0m && successfulPayment is not null)
                        {
                            string sourceType = actor == BookingCancellationActor.TourOperator
                                ? DirectRefundCase.SourceToCancellation
                                : DirectRefundCase.SourcePolicyCancellation;
                            var caseResult = await DirectRefundCaseCreator.CreateAsync(
                                dbContext, booking.Id, sourceType,
                                (long)Math.Round(refundAmount), (long)Math.Round(verifiedPayments.VerifiedPaidAmount),
                                nowUtc, operation.Id, transactionCancellationToken, piiProtector,
                                oneActivePerSource: false);
                            // Cap exceeded is unexpected on first obligation; fall back to admin review.
                            if (!caseResult.IsSuccess)
                                await NotifyAdministratorsOfReconciliationAsync(booking.Id, nowUtc,
                                    transactionCancellationToken);
                        }
                        // OperatorDirect reconciliation path: refundStatus="Reconciliation" is set above;
                        // no Refund or DirectRefundCase created — admin resolves manually.
                    }
                    else if (refundAmount > 0m && successfulPayment is not null)
                    {
                        createdRefund = Refund.CreateAutomatically(booking.Id, successfulPayment.Id, operation.Id,
                            refundAmount, reason, initiator, operatorReturnShare, returnDeadlineAtUtc, nowUtc);
                        dbContext.Refunds.Add(createdRefund);
                    }
                    else if (refundAmount > 0m && anyPaymentIfMismatched is not null)
                    {
                        createdRefund = Refund.CreateReconciliation(booking.Id, anyPaymentIfMismatched.Id,
                            operation.Id, refundAmount, reason, initiator, nowUtc);
                        dbContext.Refunds.Add(createdRefund);
                        await NotifyAdministratorsOfReconciliationAsync(booking.Id, nowUtc, transactionCancellationToken);
                    }

                    dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(actorUserId, AuditActionTypes.BookingCancel,
                        AuditEntityTypes.Booking, booking.Id, nowUtc, AuditOutcome.Success, reason,
                        beforeData: JsonSerializer.Serialize(beforeState),
                        afterData: JsonSerializer.Serialize(new
                        {
                            status = BookingStatus.Cancelled.ToString(),
                            refundAmount,
                            refundStatus,
                            operatorReturnShare,
                            returnDeadlineAtUtc,
                            actor,
                        })));
                    AddCancellationInAppNotification(booking, actor, reason, nowUtc);

                    await dbContext.SaveChangesAsync(transactionCancellationToken);
                    return Result.Success(ToResponse(operation, createdRefund?.Id));
                }, cancellationToken);
            }
            catch (DbUpdateException exception) when (persistenceErrors.IsIdempotencyKeyConflict(exception))
            {
                dbContext.ClearTrackedEntities();
                var operation = await FindOperationAsync(actorUserId, request.IdempotencyKey, cancellationToken);
                if (operation is not null)
                    return await ReplayOrMismatchAsync(operation, request.BookingId, requestHash, cancellationToken);
                throw;
            }
            catch (Exception exception) when (dbContext.IsDeadlock(exception))
            {
                dbContext.ClearTrackedEntities();
                if (attempt >= MaxDeadlockAttempts)
                {
                    return Result.Failure<CancelBookingResponse>(
                        BookingCancellationErrorCodes.ConcurrentRetryExhausted,
                        "Cancellation is busy because another request is updating this booking. Please try again.");
                }

                // Avoid immediately recreating the same lock cycle. The delay is bounded,
                // deterministic and cancellation-aware: 25ms, then 50ms.
                await Task.Delay(TimeSpan.FromMilliseconds(25 * (1 << (attempt - 1))), cancellationToken);
            }
        }
    }

    private static bool TryGetActor(string? role, out BookingCancellationActor actor)
    {
        actor = role == nameof(UserRole.TourOperator)
            ? BookingCancellationActor.TourOperator
            : BookingCancellationActor.Traveler;
        return role is nameof(UserRole.Traveler) or nameof(UserRole.TourOperator);
    }

    private static bool IsAuthorized(Booking booking, long actorUserId, BookingCancellationActor actor) =>
        actor == BookingCancellationActor.Traveler
            ? booking.TravelerUserId == actorUserId
            : booking.TourSchedule!.Tour.OperatorUserId == actorUserId;

    private Task<BookingCancellationOperation?> FindOperationAsync(long actorUserId, Guid idempotencyKey,
        CancellationToken cancellationToken) => dbContext.BookingCancellationOperations.AsNoTracking()
        .SingleOrDefaultAsync(operation => operation.ActorUserId == actorUserId
            && operation.IdempotencyKey == idempotencyKey, cancellationToken);

    private async Task<Result<CancelBookingResponse>> ReplayOrMismatchAsync(BookingCancellationOperation operation,
        long bookingId, string requestHash, CancellationToken cancellationToken)
    {
        if (operation.BookingId != bookingId || operation.RequestHash != requestHash)
        {
            return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.IdempotencyPayloadMismatch,
                "This idempotency key has already been used with a different cancellation request.");
        }

        long? refundId = await dbContext.Refunds.AsNoTracking()
            .Where(refund => refund.CancellationOperationId == operation.Id)
            .Select(refund => (long?)refund.Id)
            .SingleOrDefaultAsync(cancellationToken);
        List<long> partialIds = await dbContext.BookingParticipants.AsNoTracking()
            .Where(participant => participant.CancellationOperationId == operation.Id)
            .Select(participant => participant.Id)
            .ToListAsync(cancellationToken);
        if (partialIds.Count > 0)
        {
            var current = await dbContext.Bookings.AsNoTracking()
                .Where(booking => booking.Id == operation.BookingId)
                .Select(booking => new { booking.Status, booking.Quantity })
                .SingleAsync(cancellationToken);
            return Result.Success(new CancelBookingResponse(operation.BookingId, current.Status.ToString(),
                operation.RefundAmount, operation.RefundStatus, operation.CancelledAtUtc, refundId,
                partialIds.OrderBy(id => id).ToList(), current.Quantity));
        }

        return Result.Success(ToResponse(operation, refundId));
    }

    private static string? ComposeReason(string? category, string? detail) =>
        string.IsNullOrWhiteSpace(category)
            ? string.IsNullOrWhiteSpace(detail) ? null : detail.Trim()
            : string.IsNullOrWhiteSpace(detail) ? category.Trim() : $"{category.Trim()}: {detail.Trim()}";

    private static string ComputeRequestHash(long bookingId, BookingCancellationActor actor, string? category, string? detail,
        bool confirmed, IReadOnlyList<long>? participantIds = null)
    {
        string canonical = $"{bookingId}\n{actor}\n{category?.Trim() ?? string.Empty}\n{detail?.Trim() ?? string.Empty}"
            + (confirmed ? "\nconfirmed" : string.Empty)
            + (participantIds is { Count: > 0 } ? "\nparticipants:" + string.Join(',', participantIds) : string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static CancelBookingResponse ToResponse(BookingCancellationOperation operation, long? refundId) =>
        new(operation.BookingId, nameof(BookingStatus.Cancelled), operation.RefundAmount,
            operation.RefundStatus, operation.CancelledAtUtc, refundId);

    /// <summary>
    /// BR-158: cancels some participants of a fully paid group booking. The BR-135 tier applies to
    /// the PaidAmount share of the cancelled participants; their seats return to the departure;
    /// the booking, its ticket and the remaining participants are unchanged (BR-137 atomicity).
    /// </summary>
    private async Task<Result<CancelBookingResponse>> CancelParticipantsAsync(CancelBookingCommand request,
        IReadOnlyList<long> participantIds, Booking booking, long actorUserId, BookingCancellationActor actor,
        string requestHash, CancellationToken cancellationToken)
    {
        if (actor != BookingCancellationActor.Traveler)
        {
            return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.Forbidden,
                "Only the Traveler who owns the booking can cancel individual participants.");
        }

        if (booking.Status != BookingStatus.Confirmed || booking.PaymentStatus != PaymentStatus.Paid)
        {
            return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.PartialUnavailable,
                "Chỉ có thể hủy bớt người khi đơn đã thanh toán đủ. Với đơn đặt cọc hoặc chưa thanh toán, "
                + "hãy thanh toán phần còn lại hoặc hủy toàn bộ đơn.");
        }

        var active = booking.GetActiveParticipants().Select(participant => participant.Id).ToHashSet();
        if (participantIds.Any(id => !active.Contains(id)))
        {
            return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.PartialParticipantInvalid,
                "Một hoặc nhiều hành khách được chọn không thuộc đơn này hoặc đã được hủy trước đó.");
        }

        if (participantIds.Count >= active.Count)
        {
            return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.PartialCoversAllParticipants,
                "Bạn đang chọn hủy tất cả hành khách. Hãy dùng chức năng hủy toàn bộ đơn.");
        }

        if (await dbContext.BookingParticipantCheckIns.AsNoTracking()
                .AnyAsync(checkIn => participantIds.Contains(checkIn.BookingParticipantId), cancellationToken))
        {
            return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.PartialParticipantInvalid,
                "Hành khách đã được điểm danh có mặt nên không thể hủy.");
        }

        if (PartialCancellationGuard.LeavesMinorsWithoutAdult(booking, participantIds.ToHashSet()))
        {
            return Result.Failure<CancelBookingResponse>(BookingCancellationErrorCodes.PartialLeavesNoAdult,
                PartialCancellationGuard.NoAdultLeftMessage);
        }

        var nowUtc = clock.UtcNow;
        IReadOnlyDictionary<long, decimal> shares = ParticipantPaidShares.Compute(booking, participantIds);
        decimal cancelledShare = shares.Values.Sum();
        VerifiedBookingPayments verifiedPayments = await BookingCancellationPaymentVerifier
            .GetVerifiedPaymentsAsync(dbContext, booking, cancellationToken);
        PaymentTransaction? successfulPayment = verifiedPayments.IsAmountMatched ? verifiedPayments.LatestPayment : null;
        var decision = BookingCancellationRefundRules.EvaluatePartial(booking, nowUtc, request.Confirmed, cancelledShare);
        if (decision.ErrorCode is not null)
            return Result.Failure<CancelBookingResponse>(decision.ErrorCode, decision.ErrorMessage!);

        PaymentTransaction? anyPaymentIfMismatched = decision.RefundAmount > 0m && successfulPayment is null
            ? verifiedPayments.LatestPayment
            : null;
        decimal refundAmount = successfulPayment is null && anyPaymentIfMismatched is null ? 0m : decision.RefundAmount;
        bool isOperatorDirect = booking.PaymentFlow == PaymentFlow.OperatorDirect;
        decimal operatorReturnShare = 0m;
        DateTimeOffset? returnDeadlineAtUtc = null;
        string refundStatus = refundAmount <= 0m
            ? "NotRequired"
            : successfulPayment is not null
                ? isOperatorDirect ? "OperatorDirectRefund" : nameof(RefundStatus.Pending)
                : nameof(RefundStatus.Reconciliation);
        if (!isOperatorDirect && refundAmount > 0m && successfulPayment is not null)
        {
            decimal transferredToOperator = await dbContext.PayoutSettlements.AsNoTracking()
                .Where(settlement => settlement.BookingId == booking.Id
                    && settlement.Status == PayoutSettlementStatus.Settled)
                .SumAsync(settlement => (decimal?)settlement.PayoutAmount, cancellationToken) ?? 0m;
            operatorReturnShare = RefundShareCalculator.CalculateOperatorReturnShare(refundAmount,
                transferredToOperator, booking.TotalAmount);
            returnDeadlineAtUtc = operatorReturnShare > 0m
                ? WorkingDayCalculator.AddWorkingDays(nowUtc, ReturnDeadlineWorkingDays)
                : null;
            refundStatus = operatorReturnShare > 0m
                ? nameof(RefundStatus.AwaitingPartnerReturn)
                : nameof(RefundStatus.Pending);
        }

        var operation = BookingCancellationOperation.Create(booking.Id, actorUserId, actor,
            request.IdempotencyKey, requestHash, refundAmount, refundStatus, nowUtc);
        dbContext.BookingCancellationOperations.Add(operation);
        await dbContext.SaveChangesAsync(cancellationToken);

        int beforeQuantity = booking.Quantity;
        var cancelledNames = booking.Participants.Where(participant => shares.ContainsKey(participant.Id))
            .Select(participant => participant.FullName).ToList();
        booking.CancelParticipants(shares, operation.Id, nowUtc);
        booking.TourSchedule!.ReleaseCapacity(shares.Count);

        string? reason = ComposeReason(request.ReasonCategory, request.ReasonDetail);
        Refund? createdRefund = null;
        if (isOperatorDirect)
        {
            if (refundAmount > 0m && successfulPayment is not null)
            {
                var caseResult = await DirectRefundCaseCreator.CreateAsync(
                    dbContext, booking.Id, DirectRefundCase.SourcePolicyCancellation,
                    (long)Math.Round(refundAmount), (long)Math.Round(verifiedPayments.VerifiedPaidAmount),
                    nowUtc, operation.Id, cancellationToken, piiProtector, oneActivePerSource: false);
                if (!caseResult.IsSuccess)
                    await NotifyAdministratorsOfReconciliationAsync(booking.Id, nowUtc, cancellationToken);
            }
        }
        else if (refundAmount > 0m && successfulPayment is not null)
        {
            createdRefund = Refund.CreateAutomatically(booking.Id, successfulPayment.Id, operation.Id,
                refundAmount, reason, RefundInitiator.System, operatorReturnShare, returnDeadlineAtUtc, nowUtc);
            dbContext.Refunds.Add(createdRefund);
        }
        else if (refundAmount > 0m && anyPaymentIfMismatched is not null)
        {
            createdRefund = Refund.CreateReconciliation(booking.Id, anyPaymentIfMismatched.Id,
                operation.Id, refundAmount, reason, RefundInitiator.System, nowUtc);
            dbContext.Refunds.Add(createdRefund);
            await NotifyAdministratorsOfReconciliationAsync(booking.Id, nowUtc, cancellationToken);
        }

        dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(actorUserId, AuditActionTypes.BookingParticipantsCancelled,
            AuditEntityTypes.Booking, booking.Id, nowUtc, AuditOutcome.Success, reason,
            beforeData: JsonSerializer.Serialize(new { quantity = beforeQuantity }),
            afterData: JsonSerializer.Serialize(new
            {
                quantity = booking.Quantity,
                participantIds = shares.Keys.OrderBy(id => id),
                cancelledPaidShare = cancelledShare,
                refundAmount,
                refundStatus,
                operatorReturnShare,
            })));
        AddPartialCancellationNotifications(booking, cancelledNames, refundAmount, nowUtc);

        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success(new CancelBookingResponse(booking.Id, booking.Status.ToString(), refundAmount,
            refundStatus, nowUtc, createdRefund?.Id, shares.Keys.OrderBy(id => id).ToList(), booking.Quantity));
    }

    private void AddPartialCancellationNotifications(Booking booking, IReadOnlyList<string> cancelledNames,
        decimal refundAmount, DateTimeOffset nowUtc)
    {
        string tourTitle = booking.TourSchedule?.Tour?.Title?.Trim() ?? $"tour #{booking.TourScheduleId}";
        string names = string.Join(", ", cancelledNames);
        string refundText = refundAmount > 0m
            ? $"Số tiền hoàn dự kiến: {refundAmount:N0} VND."
            : "Theo chính sách hủy, phần này không được hoàn tiền.";
        string travelerBody = $"Đã hủy {cancelledNames.Count} hành khách ({names}) khỏi đơn {booking.BookingCode} ({tourTitle}). "
            + $"Đơn còn {booking.Quantity} khách và vé của họ vẫn dùng được. {refundText}";
        dbContext.Notifications.Add(new Notification
        {
            UserId = booking.TravelerUserId,
            Channel = NotificationChannel.InApp,
            Type = Notification.BookingParticipantsCancelledType,
            Title = "Đã hủy bớt hành khách",
            Body = travelerBody.Length > 1000 ? travelerBody[..997] + "..." : travelerBody,
            RelatedEntityType = Notification.BookingRelatedEntityType,
            RelatedEntityId = booking.Id,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = nowUtc,
        });

        if (booking.TourSchedule?.Tour is { OperatorUserId: > 0 } tour)
        {
            string operatorBody = $"Du khách đã hủy {cancelledNames.Count} người ({names}) khỏi đơn {booking.BookingCode} "
                + $"({tourTitle}). Đơn còn {booking.Quantity} khách; số chỗ đã được trả lại cho lịch khởi hành.";
            dbContext.Notifications.Add(new Notification
            {
                UserId = tour.OperatorUserId,
                Channel = NotificationChannel.InApp,
                Type = Notification.BookingParticipantsCancelledType,
                Title = "Du khách đã hủy bớt người trong đơn",
                Body = operatorBody.Length > 1000 ? operatorBody[..997] + "..." : operatorBody,
                RelatedEntityType = Notification.BookingRelatedEntityType,
                RelatedEntityId = booking.Id,
                Status = NotificationStatus.Pending,
                CreatedAtUtc = nowUtc,
            });
        }
    }

    private void AddCancellationInAppNotification(
        Booking booking,
        BookingCancellationActor actor,
        string? reason,
        DateTimeOffset nowUtc)
    {
        string tourTitle = string.IsNullOrWhiteSpace(booking.TourSchedule?.Tour?.Title)
            ? $"tour #{booking.TourScheduleId}"
            : booking.TourSchedule.Tour.Title.Trim();
        string reasonSnippet = string.IsNullOrWhiteSpace(reason)
            ? string.Empty
            : $" Lý do: {reason.Trim()}";

        if (actor == BookingCancellationActor.TourOperator)
        {
            string body = $"Nhà điều hành đã hủy đơn {booking.BookingCode} ({tourTitle}).{reasonSnippet}";
            if (body.Length > 1000) body = body[..997] + "...";
            dbContext.Notifications.Add(new Notification
            {
                UserId = booking.TravelerUserId,
                Channel = NotificationChannel.InApp,
                Type = "BookingCancelledByOperator",
                Title = "Đơn đặt tour đã bị nhà điều hành hủy",
                Body = body,
                RelatedEntityType = Notification.BookingRelatedEntityType,
                RelatedEntityId = booking.Id,
                Status = NotificationStatus.Pending,
                CreatedAtUtc = nowUtc,
            });
            return;
        }

        if (booking.TourSchedule?.Tour is { OperatorUserId: > 0 } tour)
        {
            string body = $"Đơn đặt tour {booking.BookingCode} ({tourTitle}) đã được du khách hủy.{reasonSnippet}";
            if (body.Length > 1000) body = body[..997] + "...";
            dbContext.Notifications.Add(new Notification
            {
                UserId = tour.OperatorUserId,
                Channel = NotificationChannel.InApp,
                Type = "BookingCancelledByTraveler",
                Title = "Du khách đã hủy đơn đặt tour",
                Body = body,
                RelatedEntityType = Notification.BookingRelatedEntityType,
                RelatedEntityId = booking.Id,
                Status = NotificationStatus.Pending,
                CreatedAtUtc = nowUtc,
            });
        }
    }

    /// <summary>UC-41 6.b1 (SRS 3.8.4.2, MSG136): "the system marks the refund request for
    /// reconciliation by the Administrator" — notifies every active Administrator.</summary>
    private async Task NotifyAdministratorsOfReconciliationAsync(long bookingId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var administratorIds = await dbContext.Users.AsNoTracking()
            .Where(user => user.Role == UserRole.Administrator && user.Status == AccountStatus.Active)
            .Select(user => user.Id)
            .ToListAsync(cancellationToken);

        foreach (var administratorId in administratorIds)
        {
            dbContext.Notifications.Add(new Notification
            {
                UserId = administratorId,
                Channel = NotificationChannel.Push,
                Type = "BookingRefundReconciliationRequired",
                Title = "Refund needs reconciliation",
                Body = $"Booking {bookingId}: the verified payment amount does not match the refund amount. Review required.",
                RelatedEntityType = Notification.BookingRelatedEntityType,
                RelatedEntityId = bookingId,
                Status = NotificationStatus.Pending,
                CreatedAtUtc = nowUtc,
            });
        }
    }
}