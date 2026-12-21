using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.ServiceProviderRequests;

public sealed class ProviderRequestMutationService(IApplicationDbContext db,
    IServiceProviderRequestLock mutationLock, IDateTimeProvider clock)
{
    public async Task<Result<ProviderRequestDetail>> ExecuteAsync(long actorId, long bookingId,
        Guid key, string operationType, string targetStatus, string? reason, decimal? actualAmount,
        string rowVersion, CancellationToken token, DateTimeOffset? suggestedStartAt = null)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            bookingId,
            operationType,
            targetStatus,
            reason,
            actualAmount = actualAmount?.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
            rowVersion = Convert.ToBase64String(Convert.FromBase64String(rowVersion))
        });
        // A suggestion extends the hashed request only when present, so operations stored before it existed still replay.
        if (suggestedStartAt is DateTimeOffset suggested)
            payload = [.. payload, .. System.Text.Encoding.UTF8.GetBytes(
                "|" + suggested.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))];
        var hash = Convert.ToHexString(SHA256.HashData(payload));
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
                // A refund confirmation must stay possible after the booking would have been auto-completed.
                if (operationType != ServiceProviderRequestOperation.Refund
                    && (booking.TryExpire(now) || booking.TryDefaultComplete(now)))
                {
                    ProviderRequestEvents.Record(db, booking, null, before, now);
                    await db.SaveChangesAsync(transactionToken);
                    return Failure(ProviderRequestErrors.InvalidState, "The request's response window has ended.");
                }
                var accepting = operationType == ServiceProviderRequestOperation.Decision
                    && targetStatus == ServiceBooking.Confirmed;
                if (accepting && (booking.SubmitKey.HasValue || booking.Service.ServiceCategory == CommercialService.CategoryVehicle))
                {
                    if (booking.StartAtUtc <= now)
                        return Failure(ProviderRequestErrors.InvalidState, "MSG71: This time has insufficient availability.");
                    // TM-231 §12.2 B7: Confirmed + AwaitingPayment are re-checked over the whole window; a hotel
                    // room type with a room count is checked night by night (H06).
                    if (await ServiceCapacity.CheckAnyAsync(db, mutationLock, booking.Service, booking.StartAtUtc,
                            booking.EndAtUtc, booking.Quantity, transactionToken) != ServiceCapacityResult.Fits)
                        return Failure(ProviderRequestErrors.InvalidState, "MSG71: This time has insufficient availability.");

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

                if (operationType == ServiceProviderRequestOperation.Refund)
                {
                    // D4: repeating the recorded reference is a no-op; anything else needs a Pending refund.
                    var replay = booking.RefundReference != null
                        && booking.RefundReference == reason?.Trim();
                    if (!replay)
                    {
                        if (!booking.TryConfirmRefund(reason, now))
                            return Failure(CommercialServiceErrorCodes.RefundNotPending,
                                "There is no pending refund to confirm, or the reference is invalid.");
                        ProviderRequestEvents.RecordRefundConfirmed(db, booking, actorId, now);
                    }
                }
                else
                {
                    if (operationType == ServiceProviderRequestOperation.Outcome
                        && targetStatus == ServiceBooking.Completed && actualAmount is null && !booking.RequiresOnlinePayment)
                        return Failure(ProviderRequestErrors.InvalidInput, "The outcome or actual amount is invalid.");

                    var changed = operationType switch
                    {
                        ServiceProviderRequestOperation.Decision => accepting
                            ? booking.TryAccept(actorId, now) : booking.TryDecide(targetStatus, reason, actorId, now),
                        ServiceProviderRequestOperation.Cancel => booking.TryCancelByProvider(reason, now),
                        _ => booking.TryRecordOutcome(targetStatus, actualAmount, actorId, now),
                    };
                    if (!changed) return Failure(ProviderRequestErrors.InvalidState, "The request is no longer eligible for this action.");
                    if (suggestedStartAt is DateTimeOffset suggestion)
                    {
                        // The suggested time must be bookable now for the same party and duration, or it is refused
                        // together with the rejection (nothing is saved).
                        var end = booking.EndAtUtc is DateTimeOffset requestedEnd ? suggestion.ToUniversalTime() + (requestedEnd - booking.StartAtUtc) : (DateTimeOffset?)null;
                        if (!booking.TrySuggest(suggestion, now)
                            || (booking.Service.ServiceCategory != CommercialService.CategoryHotel
                                && await ServiceCapacity.CheckAsync(db, mutationLock, booking.Service, suggestion.ToUniversalTime(), end,
                                    booking.Quantity, transactionToken) != ServiceCapacityResult.Fits)
                            || booking.Service.ServiceCategory == CommercialService.CategoryHotel)
                            return Failure(ProviderRequestErrors.InvalidInput, "MSG71: The suggested time is not available.");
                    }

                    if (operationType == ServiceProviderRequestOperation.Cancel)
                    {
                        // D3: the open payment link is closed; a payment arriving later ends in a refund (C10).
                        await ServicePaymentAttemptCloser.CloseOpenAsync(db, booking.Id, now, transactionToken);
                        ProviderRequestEvents.RecordCancellation(db, booking, actorId, before, actorId, now);
                    }
                    else
                    {
                        ProviderRequestEvents.Record(db, booking, actorId, before, now);
                    }
                }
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
    // TM-231 SB-14 (D2–D4): cancellation and refund steps have their own audit actions.
    public const string CancelActionType = "ServiceBookingCancelled";
    public const string RefundActionType = "ServiceBookingRefundConfirmed";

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
            ServiceBooking.Rejected when booking.SuggestedStartAtUtc is DateTimeOffset suggested =>
                $"{booking.RejectionReason} Đối tác đề xuất {VietnamTime(suggested)}. Mở yêu cầu để đồng ý trước {VietnamTime(booking.SuggestionValidUntilUtc!.Value)}.",
            ServiceBooking.Rejected => booking.RejectionReason!,
            ServiceBooking.Expired => "Yêu cầu đặt dịch vụ của bạn đã hết hạn vì đối tác không phản hồi trước hạn. Bạn có thể chọn giờ khác hoặc dịch vụ khác.",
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
            // The booking code is in the title, so a traveler with several bookings knows which one changed while the
            // body keeps the full rejection reason (up to its 1000 characters).
            Title = $"{title} · SR-{booking.Id}",
            Body = Fit(body),
            RelatedEntityType = EntityType,
            RelatedEntityId = booking.Id,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = now
        });
    }

    /// <summary>
    /// TM-231 §12.4 D1–D3: audit row plus a notice to the other party for a cancellation of an accepted or confirmed
    /// booking. A traveler cancel notifies the provider; a provider cancel notifies the traveler with the refund.
    /// </summary>
    public static void RecordCancellation(IApplicationDbContext db, ServiceBooking booking, long? actorId,
        string previousStatus, long? providerUserId, DateTimeOffset now)
    {
        db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(actorId, CancelActionType, EntityType, booking.Id,
            now, AuditOutcome.Success, reason: booking.CancellationReason,
            beforeData: JsonSerializer.Serialize(new { Status = previousStatus }),
            afterData: JsonSerializer.Serialize(new
            {
                booking.Status,
                booking.CancelledBy,
                booking.AmountPaid,
                booking.RefundStatus,
                booking.RefundAmount,
            })));

        var code = $"SR-{booking.Id}";
        var refund = booking.RefundAmount > booking.RefundSettled + booking.RefundReported
            ? $" Khoản hoàn {Vnd(booking.RefundAmount - booking.RefundSettled - booking.RefundReported)} VND sẽ do đối tác chuyển lại cho bạn."
            : string.Empty;
        if (booking.CancelledBy == ServiceBooking.CancelledByProvider)
        {
            Notify(db, booking.TravelerUserId, "Đối tác đã hủy đặt dịch vụ",
                $"Đối tác đã hủy đặt dịch vụ {code}. Lý do: {booking.CancellationReason}.{refund}", booking.Id, now);
        }
        else if (providerUserId is long providerId)
        {
            var providerRefund = booking.RefundAmount > booking.RefundSettled + booking.RefundReported
                ? $" Vui lòng hoàn {Vnd(booking.RefundAmount - booking.RefundSettled - booking.RefundReported)} VND cho khách rồi xác nhận mã giao dịch."
                : string.Empty;
            Notify(db, providerId, "Khách đã hủy đặt dịch vụ", $"Khách đã hủy đặt dịch vụ {code}.{providerRefund}",
                booking.Id, now);
        }
    }

    /// <summary>TM-231 §12.4 D4: audit row and a notice to the traveler that the provider returned the money.</summary>
    public static void RecordRefundConfirmed(IApplicationDbContext db, ServiceBooking booking, long actorId,
        DateTimeOffset now)
    {
        db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(actorId, RefundActionType, EntityType, booking.Id,
            now, AuditOutcome.Success,
            beforeData: JsonSerializer.Serialize(new { RefundStatus = ServiceBooking.RefundStatusPending }),
            afterData: JsonSerializer.Serialize(new
            {
                booking.RefundStatus,
                booking.RefundAmount,
                booking.RefundReference,
                booking.RefundReported,
                booking.RefundSettled,
            })));
        Notify(db, booking.TravelerUserId, "Kiểm tra khoản hoàn dịch vụ",
            $"Đối tác báo đã chuyển {Vnd(booking.RefundReported)} VND cho đặt dịch vụ SR-{booking.Id}. Mã giao dịch: {booking.RefundReference}. Hãy kiểm tra tài khoản trước khi xác nhận.",
            booking.Id, now);
    }

    /// <summary>dbo.Notifications.body is nvarchar(1000).</summary>
    public const int NotificationBodyMaxLength = 1000;

    internal static string Fit(string body) =>
        body.Length <= NotificationBodyMaxLength ? body : body[..(NotificationBodyMaxLength - 1)] + "…";

    internal static void Notify(IApplicationDbContext db, long userId, string title, string body, long bookingId,
        DateTimeOffset now) =>
        db.Notifications.Add(new Notification
        {
            UserId = userId,
            Channel = NotificationChannel.InApp,
            Type = NotificationType,
            Title = title,
            Body = Fit(body),
            RelatedEntityType = EntityType,
            RelatedEntityId = bookingId,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = now
        });

    internal static string VietnamTime(DateTimeOffset instant) =>
        instant.ToOffset(ServiceBooking.VietnamOffset).ToString("HH:mm dd/MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>Vietnamese amount with dot thousands, independent of the server culture.</summary>
    internal static string Vnd(decimal amount) =>
        amount.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '.');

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