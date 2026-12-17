using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Bookings.Cancel;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Bookings.Preview;

public sealed class GetBookingCancellationPreviewQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock)
    : IRequestHandler<GetBookingCancellationPreviewQuery, Result<BookingCancellationPreviewResponse>>
{
    public async Task<Result<BookingCancellationPreviewResponse>> Handle(
        GetBookingCancellationPreviewQuery request,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long actorUserId || actorUserId <= 0
            || currentUser.Role is not (nameof(UserRole.Traveler) or nameof(UserRole.TourOperator)))
        {
            return Result.Failure<BookingCancellationPreviewResponse>(BookingCancellationErrorCodes.Unauthorized,
                "An authenticated Traveler or Tour Operator account is required.");
        }

        var booking = await dbContext.Bookings.AsNoTracking()
            .Include(candidate => candidate.TourSchedule!).ThenInclude(schedule => schedule.Tour)
            .Include(candidate => candidate.Tickets)
            .Include(candidate => candidate.Participants)
            .SingleOrDefaultAsync(candidate => candidate.Id == request.BookingId, cancellationToken);
        if (booking is null || booking.TourSchedule is null)
        {
            return Result.Failure<BookingCancellationPreviewResponse>(BookingCancellationErrorCodes.NotFound,
                "The booking could not be found.");
        }

        bool isTraveler = currentUser.Role == nameof(UserRole.Traveler);
        if (isTraveler ? booking.TravelerUserId != actorUserId : booking.TourSchedule.Tour.OperatorUserId != actorUserId)
        {
            return Result.Failure<BookingCancellationPreviewResponse>(BookingCancellationErrorCodes.Forbidden,
                "You are not permitted to view this booking cancellation preview.");
        }

        DateTimeOffset now = clock.UtcNow;
        var allShares = ParticipantPaidShares.Compute(booking, booking.Participants.Select(p => p.Id));
        var participants = booking.Participants.OrderBy(p => p.Id).Select(p => new BookingCancellationPreviewParticipant(
            p.Id, p.FullName, p.ParticipantType.ToString(), p.IsCancelled, p.CancelledAtUtc,
            p.IsCancelled ? p.CancelledPaidShare ?? 0m : allShares.GetValueOrDefault(p.Id))).ToList();
        (bool partialAvailable, string? partialReason) = PartialAvailability(booking, isTraveler);

        IReadOnlyList<long>? selected = request.ParticipantIds is { Count: > 0 }
            ? request.ParticipantIds.Distinct().ToList()
            : null;
        PaymentTransaction? successfulPayment = await BookingCancellationPaymentVerifier
            .FindSuccessfulPaymentAsync(dbContext, booking, cancellationToken);

        BookingCancellationRefundDecision decision;
        decimal refundBase;
        string? partialSelectionError = null;
        if (selected is not null)
        {
            var activeIds = booking.GetActiveParticipants().Select(p => p.Id).ToHashSet();
            if (!partialAvailable)
                partialSelectionError = partialReason;
            else if (selected.Any(id => !activeIds.Contains(id)))
                partialSelectionError = "Một hoặc nhiều hành khách được chọn không thuộc đơn này hoặc đã được hủy trước đó.";
            else if (selected.Count >= activeIds.Count)
                partialSelectionError = "Bạn đang chọn tất cả hành khách. Hãy dùng chức năng hủy toàn bộ đơn.";
            else if (PartialCancellationGuard.LeavesMinorsWithoutAdult(booking, selected.ToHashSet()))
                partialSelectionError = PartialCancellationGuard.NoAdultLeftMessage;

            refundBase = ParticipantPaidShares.Compute(booking, selected).Values.Sum();
            decision = partialSelectionError is null
                ? BookingCancellationRefundRules.EvaluatePartial(booking, now, confirmed: false, refundBase)
                : new BookingCancellationRefundDecision(0m, BookingCancellationErrorCodes.PartialParticipantInvalid,
                    partialSelectionError);
        }
        else
        {
            decimal paidBase = booking.Status == BookingStatus.DepositPaid
                ? booking.PaidAmount
                : (booking.PaidAmount > 0m ? booking.PaidAmount : booking.TotalAmount);
            refundBase = booking.Status == BookingStatus.PendingPayment
                ? 0m
                : Math.Max(0m, paidBase - booking.CancelledParticipantsPaidShare);
            decision = BookingCancellationRefundRules.Evaluate(booking, isTraveler, now,
                confirmed: false, successfulPayment);
        }

        // UC-41 6.a1/6.b1 (SRS 3.8.4.2): a missing or amount-mismatched payment never blocks the
        // cancellation itself — it only changes the previewed refund outcome.
        bool canCancel = decision.ErrorCode is null
            || decision.ErrorCode == BookingCancellationErrorCodes.ConfirmationRequired;
        string? code = decision.ErrorCode;
        string? message = decision.ErrorMessage;

        decimal refundAmount = 0m;
        string refundStatus = "NotRequired";
        if (canCancel && decision.RefundAmount > 0m)
        {
            if (successfulPayment is not null)
            {
                refundAmount = decision.RefundAmount;
                refundStatus = nameof(RefundStatus.PendingOperatorConfirmation);
            }
            else if (await BookingCancellationPaymentVerifier.FindAnySuccessfulPaymentAsync(dbContext, booking, cancellationToken) is not null)
            {
                refundAmount = decision.RefundAmount;
                refundStatus = nameof(RefundStatus.Reconciliation);
            }
        }

        decimal? percent = null;
        if (!isTraveler && selected is null)
            percent = 100m;
        else if (TravelerCancellationPolicy.TryParse(booking.CancellationPolicySnapshot, out var policy))
            percent = policy!.RefundPercent(now, booking.TourSchedule.StartAtUtc);

        return Result.Success(new BookingCancellationPreviewResponse(booking.Id, booking.TourSchedule.Tour.Title,
            booking.TourSchedule.StartAtUtc, booking.Quantity, booking.TotalAmount, booking.Status.ToString(),
            booking.PaymentStatus.ToString(), canCancel, code, message,
            refundAmount, refundStatus)
        {
            Participants = participants,
            PartialCancellationAvailable = partialAvailable,
            PartialUnavailableReason = partialReason,
            Scope = selected is null ? "Full" : "Partial",
            RefundBaseAmount = refundBase,
            RefundPercent = percent,
        });
    }

    private static (bool Available, string? Reason) PartialAvailability(Booking booking, bool isTraveler)
    {
        if (!isTraveler)
            return (false, "Chỉ du khách chủ đơn mới có thể hủy bớt hành khách.");
        if (booking.Status != BookingStatus.Confirmed || booking.PaymentStatus != PaymentStatus.Paid)
            return (false, "Chỉ có thể hủy bớt người khi đơn đã thanh toán đủ.");
        if (booking.Tickets.Any(ticket => ticket.Status == TicketStatus.Used))
            return (false, "Đơn đã check-in nên không thể hủy bớt người.");
        if (booking.GetActiveParticipants().Count() < 2)
            return (false, "Đơn chỉ còn một hành khách.");
        return (true, null);
    }
}
