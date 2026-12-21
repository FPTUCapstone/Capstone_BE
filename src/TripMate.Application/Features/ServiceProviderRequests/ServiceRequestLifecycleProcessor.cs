using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.ServiceProviderRequests;

public sealed class ServiceRequestLifecycleProcessor(IApplicationDbContext db,
    IServiceProviderRequestLock mutationLock, IDateTimeProvider clock)
{
    public async Task<int> ProcessAsync(CancellationToken token)
    {
        var now = clock.UtcNow;
        var responseCutoff = now.AddHours(-24);
        // TM-253 (D4): a request also stops waiting half an hour before it starts (ServiceBooking.ResponseDeadlineUtc).
        var startCutoff = now + ServiceBooking.ResponseLeadBeforeStart;
        var today = DateOnly.FromDateTime(now.ToOffset(ServiceBooking.VietnamOffset).DateTime);
        // Three full Vietnam dates following the date the service ends must have elapsed (ServiceBooking.AutoCompleteAtUtc).
        var serviceCutoff = new DateTimeOffset(today.AddDays(-3).ToDateTime(TimeOnly.MinValue),
            ServiceBooking.VietnamOffset).ToUniversalTime();
        var candidates = await db.ServiceBookings.AsNoTracking()
            .Where(booking => booking.RequestSubmittedAtUtc != null
                && ((booking.Status == ServiceBooking.PendingConfirmation
                        && (booking.RequestSubmittedAtUtc <= responseCutoff || booking.StartAtUtc <= startCutoff))
                    || (booking.Status == ServiceBooking.Confirmed && booking.FulfilmentJson == null
                        && (booking.EndAtUtc ?? booking.StartAtUtc) < serviceCutoff)
                    // TM-231 plan C7: an accepted prepaid request that was not paid by its deadline.
                    || (booking.Status == ServiceBooking.AwaitingPayment && booking.PaymentDeadlineUtc <= now)))
            .OrderBy(booking => booking.Id).Select(booking => booking.Id).Take(100).ToListAsync(token);

        var processed = 0;
        foreach (var id in candidates)
        {
            try
            {
                var changed = await db.ExecuteInTransactionAsync(async transactionToken =>
                {
                    db.ClearTrackedEntities();
                    await mutationLock.AcquireBookingAsync(id, transactionToken);
                    var booking = await db.ServiceBookings.SingleOrDefaultAsync(candidate => candidate.Id == id, transactionToken);
                    if (booking is null) return false;
                    var before = booking.Status;
                    var transactionNow = clock.UtcNow;
                    if (booking.TryExpirePayment(transactionNow))
                        await ServicePaymentAttemptCloser.CloseOpenAsync(db, booking.Id, transactionNow, transactionToken);
                    else if (!booking.TryExpire(transactionNow) && !booking.TryDefaultComplete(transactionNow)) return false;
                    ProviderRequestEvents.Record(db, booking, null, before, transactionNow);
                    await db.SaveChangesAsync(transactionToken);
                    return true;
                }, token);
                if (changed) processed++;
            }
            catch (DbUpdateConcurrencyException)
            {
                // A concurrent writer committed first. Reconsider this row on the next pass.
                db.ClearTrackedEntities();
            }
            catch
            {
                db.ClearTrackedEntities();
                throw;
            }
        }
        return processed + await ExpireOffersAsync(token) + await FlagOverdueRecordsAsync(token);
    }

    /// <summary>
    /// A service record still open a day after the service ended gets one reminder to both parties; 48 hours later it
    /// goes to Staff. The flag lives in the record, so a rerun never notifies twice. Silence is never taken as payment.
    /// </summary>
    private async Task<int> FlagOverdueRecordsAsync(CancellationToken token)
    {
        var cutoff = clock.UtcNow - ServiceBooking.OverdueReminderAfter;
        var candidates = await db.ServiceBookings.AsNoTracking()
            .Where(booking => booking.Status == ServiceBooking.Confirmed && booking.FulfilmentJson != null
                && !booking.NeedsReview && (booking.EndAtUtc ?? booking.StartAtUtc) < cutoff)
            .OrderBy(booking => booking.Id).Select(booking => booking.Id).Take(500).ToListAsync(token);
        var processed = 0;
        foreach (var id in candidates)
        {
            try
            {
                var changed = await db.ExecuteInTransactionAsync(async transactionToken =>
                {
                    db.ClearTrackedEntities();
                    await mutationLock.AcquireBookingAsync(id, transactionToken);
                    var booking = await db.ServiceBookings.SingleOrDefaultAsync(candidate => candidate.Id == id, transactionToken);
                    var now = clock.UtcNow;
                    var flag = booking?.TryFlagOverdue(now);
                    if (flag is null) return false;
                    var code = $"SR-{booking!.Id}";
                    var (title, body) = flag == "remind"
                        ? ("Biên bản dịch vụ chưa hoàn tất", $"Đơn {code} đã qua thời gian sử dụng nhưng biên bản chưa hoàn tất. Vui lòng cập nhật trong 48 giờ, nếu không TripMate sẽ chuyển nhân viên xử lý.")
                        : ("Biên bản dịch vụ đã chuyển nhân viên", $"Đơn {code} chưa được hoàn tất sau thời hạn. Nhân viên TripMate sẽ liên hệ hai bên để xử lý.");
                    foreach (var party in new long?[] { booking.TravelerUserId, booking.RespondedByUserId }.Distinct())
                        if (party is long userId) ProviderRequestEvents.Notify(db, userId, title, body, booking.Id, now);
                    await db.SaveChangesAsync(transactionToken);
                    return true;
                }, token);
                if (changed) processed++;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ClearTrackedEntities();
            }
        }
        return processed;
    }

    /// <summary>
    /// TM-231 §12.5 E5: open offers past their 24-hour validity become Expired, idempotently. Each offer is handled under
    /// its inquiry's lock, the one accept and withdraw take, so a racing accept either wins or finds the offer expired.
    /// </summary>
    private async Task<int> ExpireOffersAsync(CancellationToken token)
    {
        var candidates = await db.ServiceOffers.AsNoTracking()
            .Where(offer => offer.Status == ServiceOffer.Open && offer.ExpiresAtUtc <= clock.UtcNow)
            .OrderBy(offer => offer.Id).Select(offer => new { offer.Id, offer.StayInquiryId }).Take(100).ToListAsync(token);

        var processed = 0;
        foreach (var candidate in candidates)
        {
            try
            {
                var changed = await db.ExecuteInTransactionAsync(async transactionToken =>
                {
                    db.ClearTrackedEntities();
                    await mutationLock.AcquireBookingAsync(candidate.StayInquiryId, transactionToken);
                    var offer = await db.ServiceOffers.SingleOrDefaultAsync(item => item.Id == candidate.Id, transactionToken);
                    var now = clock.UtcNow;
                    if (offer is null || !offer.TryExpire(now)) return false;
                    var travelerId = await db.StayInquiries.AsNoTracking().Where(item => item.Id == offer.StayInquiryId)
                        .Select(item => item.TravelerId).SingleAsync(transactionToken);
                    db.Notifications.Add(new Notification
                    {
                        UserId = travelerId,
                        Channel = NotificationChannel.InApp,
                        Type = "StayOfferExpired",
                        RelatedEntityType = "StayInquiry",
                        RelatedEntityId = offer.StayInquiryId,
                        Title = "Báo giá đã hết hạn",
                        Body = "Báo giá lưu trú đã hết hiệu lực sau 24 giờ. Bạn có thể liên hệ lại cơ sở để nhận báo giá mới.",
                        CreatedAtUtc = now,
                    });
                    await db.SaveChangesAsync(transactionToken);
                    return true;
                }, token);
                if (changed) processed++;
            }
            catch (DbUpdateConcurrencyException)
            {
                // An accept or withdraw committed first. The offer is no longer open, or is reconsidered next pass.
                db.ClearTrackedEntities();
            }
            catch
            {
                db.ClearTrackedEntities();
                throw;
            }
        }
        return processed;
    }
}