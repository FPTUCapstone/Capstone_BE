using System.Globalization;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Bookings.Reminders;

/// <summary>
/// TM-247: sends each Traveler one in-app reminder before a tour departs and one after it
/// ended asking for a review (BR-91/BR-92 decide who may review; this only nudges).
/// Idempotent by an existing <see cref="Notification"/> of the same type for the same booking, so
/// no schema is needed. Each booking runs in its own serializable transaction so one bad row never
/// blocks the others. Sends nothing unless <see cref="TripReminderOptions.Enabled"/>.
/// </summary>
public sealed class TripReminderProcessor(
    IApplicationDbContext dbContext,
    IDateTimeProvider clock,
    TripReminderOptions options)
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public async Task<TripReminderSweepResult> ProcessDueAsync(CancellationToken cancellationToken)
    {
        if (!options.Enabled)
            return new TripReminderSweepResult(0, 0, []);

        var failures = new List<TripReminderFailure>();
        int departure = await SweepAsync(DepartureCandidatesAsync, SendDepartureAsync, failures, cancellationToken);
        int review = await SweepAsync(ReviewCandidatesAsync, SendReviewAsync, failures, cancellationToken);
        return new TripReminderSweepResult(departure, review, failures);
    }

    private async Task<int> SweepAsync(
        Func<DateTimeOffset, CancellationToken, Task<List<long>>> loadCandidates,
        Func<long, CancellationToken, Task<int>> send,
        List<TripReminderFailure> failures,
        CancellationToken cancellationToken)
    {
        List<long> bookingIds = await loadCandidates(clock.UtcNow, cancellationToken);
        int sent = 0;
        foreach (long bookingId in bookingIds)
        {
            try
            {
                sent += await dbContext.ExecuteInSerializableTransactionAsync(
                    token => send(bookingId, token), cancellationToken);
            }
            catch (Exception exception)
            {
                dbContext.ClearTrackedEntities();
                failures.Add(new TripReminderFailure(bookingId, exception.GetType().Name));
            }
        }

        return sent;
    }

    private async Task<List<long>> DepartureCandidatesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset latestStart = now.Add(options.DepartureLead);
        return await dbContext.Bookings.AsNoTracking()
            .Where(booking => booking.Status == BookingStatus.Confirmed
                              && booking.TourSchedule.StartAtUtc > now
                              && booking.TourSchedule.StartAtUtc <= latestStart
                              && !dbContext.Notifications.Any(notification =>
                                  notification.Type == Notification.TripDepartureReminderType
                                  && notification.RelatedEntityType == Notification.BookingRelatedEntityType
                                  && notification.RelatedEntityId == booking.Id))
            .OrderBy(booking => booking.Id)
            .Select(booking => booking.Id)
            .Take(options.BatchSize)
            .ToListAsync(cancellationToken);
    }

    private async Task<List<long>> ReviewCandidatesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset latestEnd = now - options.ReviewDelay;
        DateTimeOffset earliestEnd = now - options.ReviewWindow;
        return await dbContext.Bookings.AsNoTracking()
            .Where(booking => booking.Status == BookingStatus.Completed
                              && booking.TourSchedule.EndAtUtc <= latestEnd
                              && booking.TourSchedule.EndAtUtc > earliestEnd
                              && !dbContext.TripReviews.Any(review => review.BookingId == booking.Id)
                              && !dbContext.Notifications.Any(notification =>
                                  notification.Type == Notification.TripReviewReminderType
                                  && notification.RelatedEntityType == Notification.BookingRelatedEntityType
                                  && notification.RelatedEntityId == booking.Id))
            .OrderBy(booking => booking.Id)
            .Select(booking => booking.Id)
            .Take(options.BatchSize)
            .ToListAsync(cancellationToken);
    }

    private async Task<int> SendDepartureAsync(long bookingId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        DateTimeOffset latestStart = now.Add(options.DepartureLead);
        Booking? booking = await dbContext.Bookings.AsNoTracking()
            .Include(candidate => candidate.TourSchedule)
            .ThenInclude(schedule => schedule.Tour)
            .SingleOrDefaultAsync(candidate => candidate.Id == bookingId
                                               && candidate.Status == BookingStatus.Confirmed
                                               && candidate.TourSchedule.StartAtUtc > now
                                               && candidate.TourSchedule.StartAtUtc <= latestStart,
                cancellationToken);
        if (booking is null || await AlreadySentAsync(Notification.TripDepartureReminderType, bookingId, cancellationToken))
            return 0;

        DateTimeOffset local = booking.TourSchedule.StartAtUtc.ToOffset(VietnamOffset);
        string when = $"{local.ToString("HH:mm", CultureInfo.InvariantCulture)} ngày {local.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} (giờ Việt Nam)";
        AddNotification(
            booking,
            Notification.TripDepartureReminderType,
            "Chuyến đi sắp khởi hành",
            $"Tour {booking.TourSchedule.Tour.Title} của đơn {booking.BookingCode} khởi hành lúc {when}. Mở vé QR trong mục Chuyến đi của tôi để check-in.",
            now);
        await dbContext.SaveChangesAsync(cancellationToken);
        return 1;
    }

    private async Task<int> SendReviewAsync(long bookingId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        DateTimeOffset latestEnd = now - options.ReviewDelay;
        DateTimeOffset earliestEnd = now - options.ReviewWindow;
        Booking? booking = await dbContext.Bookings.AsNoTracking()
            .Include(candidate => candidate.TourSchedule)
            .ThenInclude(schedule => schedule.Tour)
            .SingleOrDefaultAsync(candidate => candidate.Id == bookingId
                                               && candidate.Status == BookingStatus.Completed
                                               && candidate.TourSchedule.EndAtUtc <= latestEnd
                                               && candidate.TourSchedule.EndAtUtc > earliestEnd,
                cancellationToken);
        if (booking is null
            || await dbContext.TripReviews.AnyAsync(review => review.BookingId == bookingId, cancellationToken)
            || await AlreadySentAsync(Notification.TripReviewReminderType, bookingId, cancellationToken))
            return 0;

        AddNotification(
            booking,
            Notification.TripReviewReminderType,
            "Bạn thấy chuyến đi thế nào?",
            $"Chuyến {booking.TourSchedule.Tour.Title} đã kết thúc. Chia sẻ đánh giá để giúp du khách khác chọn tour phù hợp.",
            now);
        await dbContext.SaveChangesAsync(cancellationToken);
        return 1;
    }

    private Task<bool> AlreadySentAsync(string type, long bookingId, CancellationToken cancellationToken) =>
        dbContext.Notifications.AnyAsync(
            notification => notification.Type == type
                            && notification.RelatedEntityType == Notification.BookingRelatedEntityType
                            && notification.RelatedEntityId == bookingId,
            cancellationToken);

    private void AddNotification(Booking booking, string type, string title, string body, DateTimeOffset now) =>
        dbContext.Notifications.Add(new Notification
        {
            UserId = booking.TravelerUserId,
            Channel = NotificationChannel.InApp,
            Type = type,
            Title = title,
            Body = body,
            RelatedEntityType = Notification.BookingRelatedEntityType,
            RelatedEntityId = booking.Id,
            CreatedAtUtc = now,
        });
}

public sealed record TripReminderSweepResult(
    int DepartureRemindedCount,
    int ReviewRemindedCount,
    IReadOnlyList<TripReminderFailure> Failures);

public sealed record TripReminderFailure(long BookingId, string ExceptionType);