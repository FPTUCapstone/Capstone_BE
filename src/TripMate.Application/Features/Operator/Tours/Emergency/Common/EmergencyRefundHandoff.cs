using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Application.Features.Bookings.DirectRefunds.Create;
using TripMate.Application.Features.Bookings.Refunds;
using TripMate.Application.Features.TripAlerts.Common;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.Emergency.Common;

/// <summary>
/// Hands the paid bookings of a committed UC-70 decision (SRS UC-66) to the existing refund pipeline,
/// inside the decision's transaction. A cancellation before departure refunds 100% of each verified,
/// not yet refunded payment (BR-136); everything else that was paid goes to Administrator review.
/// It never calls a payment gateway and never changes payment or payout state.
/// </summary>
public static class EmergencyRefundHandoff
{
    public const string WeatherCancellationRefundReason =
        "Tour bị hủy trước giờ khởi hành do thời tiết nguy hiểm. Hoàn 100% số tiền đã thanh toán.";
    public const string OperatorCancellationRefundReason =
        "Tour bị đơn vị điều hành hủy trước giờ khởi hành. Hoàn 100% số tiền đã thanh toán.";

    private const string KeyScope = "TripMate.UC70.RefundHandoff";

    /// <summary>Same window the ordinary cancellation gives the Tour Operator to return its share.</summary>
    private const int ReturnDeadlineWorkingDays = 3;
    private const int NotificationBodyMaxLength = 1000; // dbo.Notifications.body

    /// <summary>
    /// The refund's cancellation-operation key: fixed by the UC-70 command and the booking, so a replay
    /// or a retried transaction always names the same operation and can never add a second refund.
    /// </summary>
    public static Guid DeriveIdempotencyKey(Guid commandId, long bookingId) =>
        new(Digest(commandId, bookingId).AsSpan(0, 16));

    public static async Task<EmergencyRefundHandoffResult> ApplyAsync(
        IApplicationDbContext dbContext,
        long operatorUserId,
        Guid commandId,
        TourSchedule schedule,
        IReadOnlyCollection<Booking> bookings,
        bool isPreStart,
        EmergencyTourReason reason,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken,
        IPiiProtector? piiProtector = null)
    {
        var submitted = new List<(Booking Booking, PaymentTransaction Payment, BookingCancellationOperation Operation)>();
        var review = new List<(Booking Booking, string Cause)>();

        foreach (Booking booking in bookings.OrderBy(candidate => candidate.Id))
        {
            if (booking.PaymentStatus == PaymentStatus.Unpaid)
                continue;
            if (!isPreStart)
            {
                review.Add((booking, "phần chưa thực hiện của tour"));
                continue;
            }

            bool alreadyRefunded = booking.PaymentStatus is not (PaymentStatus.Paid or PaymentStatus.DepositPaid)
                || await dbContext.Refunds.AnyAsync(refund => refund.BookingId == booking.Id, cancellationToken)
                || await dbContext.DirectRefundCases.AnyAsync(directCase => directCase.BookingId == booking.Id
                    && directCase.Status != DirectRefundCase.StatusDisputed, cancellationToken);
            if (alreadyRefunded)
            {
                review.Add((booking, "đã có yêu cầu hoàn tiền trước đó"));
                continue;
            }

            VerifiedBookingPayments verified = await BookingCancellationPaymentVerifier
                .GetVerifiedPaymentsAsync(dbContext, booking, cancellationToken);
            if (!verified.IsAmountMatched || verified.LatestPayment is null)
            {
                review.Add((booking, "chưa xác minh được giao dịch thanh toán"));
                continue;
            }

            decimal refundablePaidAmount = verified.VerifiedPaidAmount;
            var operation = BookingCancellationOperation.Create(booking.Id, operatorUserId,
                BookingCancellationActor.TourOperator, DeriveIdempotencyKey(commandId, booking.Id),
                Convert.ToHexString(Digest(commandId, booking.Id)).ToLowerInvariant(),
                refundablePaidAmount, nameof(RefundStatus.Pending), nowUtc);
            dbContext.BookingCancellationOperations.Add(operation);
            submitted.Add((booking, verified.LatestPayment, operation));
        }

        if (submitted.Count > 0)
        {
            // A refund names its operation by id, which exists only after this save.
            await dbContext.SaveChangesAsync(cancellationToken);
            string refundReason = reason == EmergencyTourReason.WeatherEmergency
                ? WeatherCancellationRefundReason
                : OperatorCancellationRefundReason;
            var rejectedDirectCases = new HashSet<long>();
            foreach (var (booking, payment, operation) in submitted)
            {
                if (booking.PaymentFlow == PaymentFlow.OperatorDirect)
                {
                    // OperatorDirect: TO handles refund directly via DirectRefundCase lifecycle.
                    var caseResult = await DirectRefundCaseCreator.CreateAsync(
                        dbContext, booking.Id, DirectRefundCase.SourceEmergencyEvent,
                        (long)Math.Round(operation.RefundAmount), (long)Math.Round(operation.RefundAmount),
                        nowUtc, null, cancellationToken, piiProtector);
                    if (!caseResult.IsSuccess)
                    {
                        // Administrator review owns it now; it is not a submitted refund.
                        review.Add((booking, "hoàn tiền trực tiếp vượt giới hạn — cần xem xét thủ công"));
                        rejectedDirectCases.Add(booking.Id);
                    }
                    continue;
                }

                // BR-139: TripMate refunds the Traveler in full, but whatever it had already
                // transferred to the Tour Operator for this booking has to come back, exactly as an
                // ordinary cancellation records it. Without this the advance is silently absorbed.
                decimal transferredToOperator = await dbContext.PayoutSettlements.AsNoTracking()
                    .Where(settlement => settlement.BookingId == booking.Id
                        && settlement.Status == PayoutSettlementStatus.Settled)
                    .SumAsync(settlement => (decimal?)settlement.PayoutAmount, cancellationToken) ?? 0m;
                decimal operatorReturnShare = RefundShareCalculator.CalculateOperatorReturnShare(
                    booking.TotalAmount, transferredToOperator, booking.TotalAmount);
                DateTimeOffset? returnDeadlineAtUtc = operatorReturnShare > 0m
                    ? WorkingDayCalculator.AddWorkingDays(nowUtc, ReturnDeadlineWorkingDays)
                    : null;

                dbContext.Refunds.Add(Refund.CreateAutomatically(booking.Id, payment.Id, operation.Id,
                    booking.TotalAmount, refundReason, RefundInitiator.TourOperator,
                    operatorReturnShare, returnDeadlineAtUtc, nowUtc));
            }

            submitted.RemoveAll(item => rejectedDirectCases.Contains(item.Booking.Id));
        }

        if (review.Count > 0)
        {
            await AdministratorInAppNotices.AddAsync(dbContext,
                Notification.EmergencyRefundReviewRequiredType,
                Notification.EmergencyRefundReviewTitle,
                ComposeReviewBody(schedule, isPreStart, reason, review),
                AuditEntityTypes.TourSchedule, schedule.Id, nowUtc, cancellationToken);
        }

        return new EmergencyRefundHandoffResult(
            [.. submitted.Select(item => new EmergencySubmittedRefund(item.Booking.Id, item.Booking.TotalAmount))],
            [.. review.Select(item => item.Booking.Id)]);
    }

    /// <summary>Recomputes, for a replay, how many refunds the committed decision submitted.</summary>
    public static async Task<int> CountSubmittedAsync(
        IApplicationDbContext dbContext,
        EmergencyTourCancellationOperation decision,
        CancellationToken cancellationToken)
    {
        List<long> bookingIds = await dbContext.Bookings.AsNoTracking()
            .Where(booking => booking.TourScheduleId == decision.TourScheduleId)
            .Select(booking => booking.Id)
            .ToListAsync(cancellationToken);
        int submitted = 0;
        foreach (long bookingId in bookingIds)
        {
            if (await HasSubmittedRefundAsync(dbContext, decision, bookingId, cancellationToken))
                submitted++;
        }

        return submitted;
    }

    /// <summary>
    /// Whether the committed decision submitted a refund for this booking: a platform Refund linked to the
    /// decision's cancellation operation, or, for an OperatorDirect booking, its emergency DirectRefundCase.
    /// </summary>
    public static async Task<bool> HasSubmittedRefundAsync(
        IApplicationDbContext dbContext,
        EmergencyTourCancellationOperation decision,
        long bookingId,
        CancellationToken cancellationToken)
    {
        Guid key = DeriveIdempotencyKey(decision.CommandId, bookingId);
        long? operationId = await dbContext.BookingCancellationOperations.AsNoTracking()
            .Where(operation => operation.BookingId == bookingId
                && operation.ActorUserId == decision.ActorUserId
                && operation.IdempotencyKey == key)
            .Select(operation => (long?)operation.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (operationId is null)
            return false;

        return await dbContext.Refunds.AsNoTracking()
                .AnyAsync(refund => refund.CancellationOperationId == operationId, cancellationToken)
            || await dbContext.DirectRefundCases.AsNoTracking()
                .AnyAsync(directCase => directCase.BookingId == bookingId
                    && directCase.SourceType == DirectRefundCase.SourceEmergencyEvent
                    && directCase.Status != DirectRefundCase.StatusDisputed, cancellationToken);
    }

    private static string ComposeReviewBody(
        TourSchedule schedule,
        bool isPreStart,
        EmergencyTourReason reason,
        IReadOnlyList<(Booking Booking, string Cause)> review)
    {
        string decision = isPreStart
            ? "đã bị hủy trước giờ khởi hành"
            : "đã dừng khẩn cấp khi tour đang diễn ra";
        var body = new StringBuilder(
            $"Lịch khởi hành #{schedule.Id} {decision} ({ReasonLabel(reason)}). "
            + $"{review.Count} booking đã thanh toán cần xem xét hoàn tiền: ");
        const int reserve = 40; // Room for the "và N booking khác" tail.
        for (int index = 0; index < review.Count; index++)
        {
            var (booking, cause) = review[index];
            string line = $"{(index == 0 ? string.Empty : "; ")}{Label(booking)} "
                + $"{FormatAmount(booking.TotalAmount)} ({cause})";
            if (body.Length + line.Length > NotificationBodyMaxLength - reserve)
            {
                body.Append($"; và {review.Count - index} booking khác");
                break;
            }

            body.Append(line);
        }

        return body.Append('.').ToString();
    }

    private static string Label(Booking booking) =>
        string.IsNullOrWhiteSpace(booking.BookingCode) ? $"#{booking.Id}" : booking.BookingCode;

    private static string FormatAmount(decimal amount) =>
        amount.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '.') + " đ";

    private static string ReasonLabel(EmergencyTourReason reason) => reason switch
    {
        EmergencyTourReason.WeatherEmergency => "thời tiết nguy hiểm",
        EmergencyTourReason.AuthorityDirective => "chỉ đạo của cơ quan chức năng",
        EmergencyTourReason.DestinationUnavailable => "điểm đến không hoạt động",
        EmergencyTourReason.TransportFailure => "sự cố phương tiện",
        EmergencyTourReason.SafetyIncident => "sự cố an toàn",
        EmergencyTourReason.NotEnoughParticipants => "không đủ số khách tối thiểu",
        _ => "lý do khác",
    };

    private static byte[] Digest(Guid commandId, long bookingId) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', KeyScope,
            commandId.ToString("D"), bookingId.ToString(CultureInfo.InvariantCulture))));
}

public sealed record EmergencySubmittedRefund(long BookingId, decimal Amount);

public sealed record EmergencyRefundHandoffResult(
    IReadOnlyList<EmergencySubmittedRefund> SubmittedRefunds,
    IReadOnlyList<long> AdminReviewBookingIds);