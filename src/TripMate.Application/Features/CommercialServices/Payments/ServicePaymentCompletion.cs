using System.Globalization;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.CommercialServices.Payments;

/// <summary>A payment the caller has already verified with the gateway (signature, or a server-side status query).</summary>
public sealed record VerifiedServicePayment(
    long OrderCode,
    long AmountVnd,
    string PaymentLinkId,
    string GatewayReference,
    DateTimeOffset PaidAtUtc);

public enum ServicePaymentCompletionStatus
{
    Applied,
    /// <summary>C7: the same payment was already recorded; nothing changed and nobody is notified again.</summary>
    Replayed,
    UnknownOrder,
    /// <summary>C6: amount, payment link or reference do not match the attempt; nothing changed.</summary>
    Mismatch,
}

public sealed record ServicePaymentCompletionResult(
    ServicePaymentCompletionStatus Status,
    ServicePaymentOutcome? Outcome = null,
    long? ServiceBookingId = null);

/// <summary>
/// TM-231 plan C4: the one place that turns a verified payment into booking state, shared by the payOS webhook,
/// mock-complete and the status sync (spec C13, C15). Runs under the booking lock, like accept and the expiry job,
/// so a racing expiry or a second payment is serialized (C12).
/// </summary>
public sealed class ServicePaymentCompletion(
    IApplicationDbContext db,
    IServiceProviderRequestLock locks,
    IDateTimeProvider clock)
{
    public const string AuditAction = "ServicePaymentCompleted";
    public const string NotificationType = "ServiceBookingPaymentUpdated";

    public Task<ServicePaymentCompletionResult> CompleteAsync(VerifiedServicePayment payment, CancellationToken cancellationToken) =>
        db.ExecuteInTransactionAsync(async token =>
        {
            // Execution-strategy retries must re-read state after a rollback.
            db.ClearTrackedEntities();
            var bookingId = await db.ServicePaymentAttempts.AsNoTracking()
                .Where(attempt => attempt.OrderCode == payment.OrderCode)
                .Select(attempt => (long?)attempt.ServiceBookingId)
                .SingleOrDefaultAsync(token);
            if (bookingId is not long serviceBookingId) return new(ServicePaymentCompletionStatus.UnknownOrder);

            await locks.AcquireBookingAsync(serviceBookingId, token);
            var attempt = await db.ServicePaymentAttempts.SingleAsync(item => item.OrderCode == payment.OrderCode, token);
            if (attempt.Status == ServicePaymentAttempt.Creating
                || payment.AmountVnd != attempt.AmountVnd
                || payment.PaymentLinkId != attempt.PaymentLinkId)
                return Mismatch(serviceBookingId);

            // UX_ServicePaymentAttempts_Reference: a bank reference belongs to one order. Refuse a reused one cleanly
            // instead of failing the save (a replay of this same order carries its own reference and is not affected).
            if (await db.ServicePaymentAttempts.AsNoTracking().AnyAsync(item => item.Gateway == attempt.Gateway
                    && item.GatewayReference == payment.GatewayReference && item.OrderCode != payment.OrderCode, token))
                return Mismatch(serviceBookingId);

            var now = clock.UtcNow;
            bool recorded;
            try
            {
                recorded = attempt.Complete(payment.GatewayReference, now);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                return Mismatch(serviceBookingId);
            }
            if (!recorded) return new(ServicePaymentCompletionStatus.Replayed, null, serviceBookingId);

            var booking = await db.ServiceBookings.Include(item => item.Service)
                .SingleAsync(item => item.Id == serviceBookingId, token);
            var before = new { booking.Status, booking.PaymentStatus, booking.AmountPaid, booking.RefundAmount };
            var capacityFree = await CapacityFreeForReinstatementAsync(booking, payment.PaidAtUtc, token);
            var outcome = booking.ApplyVerifiedPayment(attempt.AmountVnd, payment.PaidAtUtc, capacityFree, now);

            db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(null, AuditAction, ProviderRequestEvents.EntityType, booking.Id,
                now, AuditOutcome.Success,
                beforeData: JsonSerializer.Serialize(before),
                afterData: JsonSerializer.Serialize(new
                {
                    booking.Status,
                    booking.PaymentStatus,
                    booking.AmountPaid,
                    booking.RefundAmount,
                    booking.RefundStatus,
                    attempt.OrderCode,
                    Outcome = outcome.ToString(),
                })));
            var providerUserId = await CommercialServiceBookingHandler.PaymentRecipientUserIdAsync(db, booking.Service, token);
            Notify(booking, outcome, attempt.AmountVnd, providerUserId, now);
            await db.SaveChangesAsync(token);
            return new(ServicePaymentCompletionStatus.Applied, outcome, serviceBookingId);
        }, cancellationToken);

    /// <summary>
    /// C9: only a booking whose expiry job already ran and that was paid in time can be reinstated, and only if every
    /// day it occupies still has room. Days are locked in ascending order, as in accept (B7). Hotels have no slots (P8).
    /// </summary>
    private async Task<bool> CapacityFreeForReinstatementAsync(ServiceBooking booking, DateTimeOffset paidAtUtc,
        CancellationToken token)
    {
        if (booking.Status != ServiceBooking.PaymentExpired || booking.PaymentStatus != ServiceBooking.PaymentStatusUnpaid
            || booking.PaymentDeadlineUtc is not DateTimeOffset deadline || paidAtUtc > deadline)
            return false;
        if (booking.Service.ServiceCategory == CommercialService.CategoryHotel) return true;
        if (booking.Service.ServiceCategory == CommercialService.CategoryVehicle)
            return await VehicleAvailability.CanHoldAsync(db, locks, booking, token);

        foreach (var day in CommercialServiceBookingHandler.OccupiedDays(booking.Service, booking.StartAtUtc, booking.EndAtUtc))
        {
            await locks.AcquireAvailabilityAsync(booking.ServiceId, day, token);
            var slot = await db.ServiceAvailability.AsNoTracking()
                .SingleOrDefaultAsync(item => item.ServiceId == booking.ServiceId && item.StartsAtUtc == day, token);
            var held = await CommercialServiceBookingHandler.CountHeldAsync(db, booking.ServiceId, day, token);
            if (slot is null || booking.Quantity > slot.Quantity - held) return false;
        }

        return true;
    }

    private void Notify(ServiceBooking booking, ServicePaymentOutcome outcome, long amountVnd, long? providerUserId,
        DateTimeOffset now)
    {
        var amount = Vnd(amountVnd);
        var code = $"SR-{booking.Id}";
        var (travelerTitle, travelerBody, providerBody) = outcome switch
        {
            ServicePaymentOutcome.Confirmed or ServicePaymentOutcome.Reinstated => (
                "Thanh toán thành công",
                $"Đã nhận {amount} VND. Đặt dịch vụ {code} của bạn đã được xác nhận.",
                $"Khách đã thanh toán {amount} VND cho yêu cầu {code}. Đặt dịch vụ đã được xác nhận."),
            ServicePaymentOutcome.DuplicateRefund => (
                "Thanh toán trùng",
                $"Bạn đã thanh toán thêm {amount} VND cho đặt dịch vụ {code}. Đối tác sẽ hoàn lại khoản trùng này.",
                $"Yêu cầu {code} nhận thêm một khoản {amount} VND trùng lặp. Vui lòng hoàn khoản này cho khách."),
            _ => (
                "Thanh toán sẽ được hoàn lại",
                $"Đã nhận {amount} VND nhưng đặt dịch vụ {code} không thể xác nhận (quá hạn, hết chỗ hoặc đã hủy). Đối tác sẽ hoàn tiền cho bạn.",
                $"Khách đã thanh toán {amount} VND cho yêu cầu {code}, nhưng yêu cầu không thể xác nhận. Vui lòng hoàn tiền cho khách."),
        };

        Add(booking.TravelerUserId, travelerTitle, travelerBody);
        if (providerUserId is long providerId) Add(providerId, "Cập nhật thanh toán dịch vụ", providerBody);

        void Add(long userId, string title, string body) => db.Notifications.Add(new Notification
        {
            UserId = userId,
            Channel = NotificationChannel.InApp,
            Type = NotificationType,
            Title = title,
            Body = body,
            RelatedEntityType = ProviderRequestEvents.EntityType,
            RelatedEntityId = booking.Id,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = now,
        });
    }

    private static ServicePaymentCompletionResult Mismatch(long serviceBookingId) =>
        new(ServicePaymentCompletionStatus.Mismatch, null, serviceBookingId);

    /// <summary>Culture-independent Vietnamese amount with dot thousands, as in the B8 notifications.</summary>
    private static string Vnd(long amount) =>
        amount.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '.');
}
