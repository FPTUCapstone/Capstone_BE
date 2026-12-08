using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.ServiceProviderRequests;

public sealed class ProviderRequestMutationService(IApplicationDbContext db,
    IServiceProviderRequestLock mutationLock, IDateTimeProvider clock)
{
    public async Task<Result<ProviderRequestDetail>> ExecuteAsync(long actorId, long bookingId,
        Guid key, string operationType, string targetStatus, string? reason, decimal? actualAmount,
        string rowVersion, CancellationToken token)
    {
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            bookingId,
            operationType,
            targetStatus,
            reason,
            actualAmount = actualAmount?.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
            rowVersion = Convert.ToBase64String(Convert.FromBase64String(rowVersion))
        })));
        try
        {
            return await db.ExecuteInTransactionAsync(async transactionToken =>
            {
                // Execution-strategy retries must re-read state after a rollback or uncertain commit.
                db.ClearTrackedEntities();
                await mutationLock.AcquireOperationAsync(actorId, key, transactionToken);
                await mutationLock.AcquireBookingAsync(bookingId, transactionToken);

                if (!await ProviderRequestAccess.IsActiveUserAsync(db, actorId, transactionToken))
                    return Failure(ProviderRequestErrors.Forbidden, "An active Service Provider account is required.");

                var booking = await ProviderRequestAccess.Owned(db, actorId).Include(candidate => candidate.Service)
                    .SingleOrDefaultAsync(candidate => candidate.Id == bookingId, transactionToken);
                if (booking is null) return Failure(ProviderRequestErrors.NotFound, "The service booking request could not be found.");

                var previous = await db.ServiceProviderRequestOperations.AsNoTracking()
                    .SingleOrDefaultAsync(operation => operation.ActorUserId == actorId && operation.IdempotencyKey == key, transactionToken);
                if (previous is not null)
                {
                    if (previous.ServiceBookingId != bookingId || previous.OperationType != operationType || previous.RequestHash != hash)
                        return Failure(ProviderRequestErrors.IdempotencyMismatch, "The idempotency key was used for a different request.");
                    return Result.Success(JsonSerializer.Deserialize<ProviderRequestDetail>(previous.ResponseJson)!);
                }

                if (!booking.RowVersion.AsSpan().SequenceEqual(Convert.FromBase64String(rowVersion)))
                    return Failure(ProviderRequestErrors.VersionConflict, "The request changed. Reload its details.");

                var now = clock.UtcNow;
                var before = booking.Status;
                if (booking.TryExpire(now) || booking.TryDefaultComplete(now))
                {
                    ProviderRequestEvents.Record(db, booking, null, before, now);
                    await db.SaveChangesAsync(transactionToken);
                    return Failure(ProviderRequestErrors.InvalidState, "The request's response window has ended.");
                }
                var accepting = operationType == ServiceProviderRequestOperation.Decision
                    && targetStatus == ServiceBooking.Confirmed;
                if (booking.SubmitKey.HasValue && accepting)
                {
                    if (booking.StartAtUtc <= now)
                        return Failure(ProviderRequestErrors.InvalidState, "MSG71: This time has insufficient availability.");
                    // TM-231 P8: hotel rooms are not slots. TM-231 §12.2 B7: every other request re-checks
                    // Confirmed + AwaitingPayment on every day it occupies, locking days in ascending order.
                    if (booking.Service.ServiceCategory != CommercialService.CategoryHotel)
                    {
                        foreach (var day in CommercialServiceBookingHandler.OccupiedDays(
                                     booking.Service, booking.StartAtUtc, booking.EndAtUtc))
                        {
                            await mutationLock.AcquireAvailabilityAsync(booking.ServiceId, day, transactionToken);
                            var slot = await db.ServiceAvailability.AsNoTracking().SingleOrDefaultAsync(
                                item => item.ServiceId == booking.ServiceId && item.StartsAtUtc == day, transactionToken);
                            var held = await CommercialServiceBookingHandler.CountHeldAsync(
                                db, booking.ServiceId, day, transactionToken);
                            if (slot is null || booking.Quantity > slot.Quantity - held)
                                return Failure(ProviderRequestErrors.InvalidState, "MSG71: This time has insufficient availability.");
                        }
                    }

                    // TM-231 SB-05, §12.2 B8: a prepaid request needs a Ready channel and time to pay.
                    if (booking.RequiresOnlinePayment)
                    {
                        if (!await CommercialServiceBookingHandler.HasReadyChannelAsync(db, booking.Service, transactionToken))
                            return Failure(CommercialServiceErrorCodes.ChannelNotReady,
                                "Your payment channel is no longer ready. Reconnect it before accepting prepaid requests.");
                        if (!booking.HasPaymentWindow(now))
                            return Failure(CommercialServiceErrorCodes.PaymentWindowTooShort,
                                $"The traveler would have less than {ServiceBooking.MinimumPaymentWindow.TotalMinutes:0} minutes to pay.");
                    }
                }

                var changed = operationType == ServiceProviderRequestOperation.Decision
                    ? accepting ? booking.TryAccept(actorId, now) : booking.TryDecide(targetStatus, reason, actorId, now)
                    : booking.TryRecordOutcome(targetStatus, actualAmount, actorId, now);
                if (!changed) return Failure(ProviderRequestErrors.InvalidState, "The request is no longer eligible for this action.");

                ProviderRequestEvents.Record(db, booking, actorId, before, now);
                await db.SaveChangesAsync(transactionToken);
                var traveler = await db.Users.AsNoTracking().SingleAsync(user => user.Id == booking.TravelerUserId, transactionToken);
                var response = ProviderRequestDetail.From(booking, traveler);
                db.ServiceProviderRequestOperations.Add(ServiceProviderRequestOperation.Create(booking, actorId,
                    key, operationType, hash, JsonSerializer.Serialize(response), now));
                await db.SaveChangesAsync(transactionToken);
                return Result.Success(response);
            }, token);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ClearTrackedEntities();
            return Failure(ProviderRequestErrors.VersionConflict, "The request changed. Reload its details.");
        }
        catch
        {
            db.ClearTrackedEntities();
            throw;
        }
    }

    private static Result<ProviderRequestDetail> Failure(string code, string message) =>
        Result.Failure<ProviderRequestDetail>(code, message);
}

public static class ProviderRequestEvents
{
    public const string EntityType = "ServiceBooking";
    public const string ActionType = "ServiceBookingRequestTransition";
    public const string NotificationType = "ServiceBookingRequestUpdated";

    public static void Record(IApplicationDbContext db, ServiceBooking booking, long? actorId,
        string previousStatus, DateTimeOffset now)
    {
        db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(actorId, ActionType, EntityType, booking.Id,
            now, AuditOutcome.Success, reason: booking.RejectionReason,
            beforeData: JsonSerializer.Serialize(new { Status = previousStatus }),
            afterData: JsonSerializer.Serialize(new
            {
                booking.Status,
                booking.ActualAmount,
                booking.CommissionAmount,
                booking.IsAutoCompleted,
                // TM-231 SB-14: the payment snapshot; contact details never enter the audit trail.
                booking.PaymentPolicy,
                booking.AmountDueOnline,
                booking.PaymentDeadlineUtc
            })));
        var body = booking.Status switch
        {
            ServiceBooking.Confirmed => "Yêu cầu đặt dịch vụ của bạn đã được xác nhận.",
            ServiceBooking.Rejected => booking.RejectionReason!,
            ServiceBooking.Expired => "Yêu cầu đặt dịch vụ của bạn đã hết hạn vì đối tác không phản hồi trong 24 giờ.",
            ServiceBooking.Cancelled => "Bạn đã hủy yêu cầu đặt dịch vụ.",
            ServiceBooking.NoShow => "Dịch vụ bạn đặt được ghi nhận là khách không đến.",
            ServiceBooking.Completed => "Dịch vụ bạn đặt được ghi nhận là đã hoàn thành.",
            ServiceBooking.AwaitingPayment => AwaitingPaymentBody(booking),
            ServiceBooking.PaymentExpired =>
                "Yêu cầu đặt dịch vụ của bạn đã hết hạn vì chưa được thanh toán trước hạn. Bạn có thể gửi yêu cầu mới.",
            _ => "Yêu cầu đặt dịch vụ của bạn đã được cập nhật."
        };
        var title = booking.Status switch
        {
            ServiceBooking.Rejected => "Yêu cầu đặt dịch vụ bị từ chối",
            ServiceBooking.AwaitingPayment => "Yêu cầu đã được chấp nhận - chờ thanh toán",
            ServiceBooking.PaymentExpired => "Yêu cầu đã hết hạn thanh toán",
            _ => "Cập nhật đặt dịch vụ"
        };
        db.Notifications.Add(new Notification
        {
            UserId = booking.TravelerUserId,
            Channel = NotificationChannel.InApp,
            Type = NotificationType,
            Title = title,
            Body = body,
            RelatedEntityType = EntityType,
            RelatedEntityId = booking.Id,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = now
        });
    }

    /// <summary>Culture-independent Vietnamese amount (dot thousands) and deadline in Vietnam time.</summary>
    private static string AwaitingPaymentBody(ServiceBooking booking)
    {
        var action = booking.PaymentPolicy == CommercialService.PaymentPolicyDeposit ? "đặt cọc" : "thanh toán";
        var amount = booking.AmountDueOnline.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '.');
        var deadline = booking.PaymentDeadlineUtc?.ToOffset(ServiceBooking.VietnamOffset)
            .ToString("HH:mm dd/MM/yyyy", CultureInfo.InvariantCulture);
        return $"Đối tác đã chấp nhận yêu cầu. Vui lòng {action} {amount} VND trước {deadline} (giờ Việt Nam).";
    }
}