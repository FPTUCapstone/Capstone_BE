using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Bookings.Completion;

/// <summary>
/// Tour Completion Service (Report 3: "Automated background service that sets a booking to
/// Completed after the tour ends. It does not hold or release funds; settlement is governed by
/// UC-71."). Completes ended departures and their Confirmed bookings. Cancelled, Expired,
/// Interrupted and emergency-stopped records are never touched. Each departure runs in its own
/// serializable transaction so one bad row never blocks the others, and re-running is a no-op.
/// </summary>
public sealed class TourCompletionProcessor(
    IApplicationDbContext dbContext,
    IDateTimeProvider clock,
    TourCompletionOptions options)
{
    public async Task<TourCompletionSweepResult> ProcessDueAsync(CancellationToken cancellationToken)
    {
        if (!options.Enabled)
            return new TourCompletionSweepResult(0, 0, []);

        var failures = new List<TourCompletionFailure>();
        int lowEnrolment = await RemindLowEnrolmentAsync(failures, cancellationToken);

        DateTimeOffset cutoff = clock.UtcNow - options.CompletionDelay;
        List<long> scheduleIds = await dbContext.TourSchedules.AsNoTracking()
            .Where(schedule => schedule.EndAtUtc <= cutoff
                && (schedule.Status == TourScheduleStatus.Scheduled
                    || dbContext.Bookings.Any(booking => booking.TourScheduleId == schedule.Id
                        && booking.Status == BookingStatus.Confirmed)))
            .Where(schedule => schedule.Status != TourScheduleStatus.EmergencyStopped
                && schedule.Status != TourScheduleStatus.Cancelled)
            .OrderBy(schedule => schedule.EndAtUtc)
            .ThenBy(schedule => schedule.Id)
            .Select(schedule => schedule.Id)
            .Take(options.BatchSize)
            .ToListAsync(cancellationToken);

        int schedulesCompleted = 0;
        int bookingsCompleted = 0;
        foreach (long scheduleId in scheduleIds)
        {
            try
            {
                (int schedules, int bookings) = await dbContext.ExecuteInSerializableTransactionAsync(
                    token => CompleteScheduleAsync(scheduleId, token), cancellationToken);
                schedulesCompleted += schedules;
                bookingsCompleted += bookings;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                dbContext.ClearTrackedEntities();
                failures.Add(new TourCompletionFailure(scheduleId, exception.GetType().Name));
            }
        }

        return new TourCompletionSweepResult(schedulesCompleted, bookingsCompleted, failures)
        {
            LowEnrolmentReminders = lowEnrolment,
        };
    }

    /// <summary>
    /// A departure still below its minimum participants shortly before the 72-hour booking cutoff
    /// (BR-154) is flagged once to its operator, so they decide in time whether to run it or to
    /// cancel it with a full refund (reason NotEnoughParticipants). TripMate never cancels a tour
    /// automatically (BR-136, UC-66).
    /// </summary>
    private async Task<int> RemindLowEnrolmentAsync(List<TourCompletionFailure> failures,
        CancellationToken cancellationToken)
    {
        if (options.LowEnrolmentLead <= TimeSpan.Zero)
            return 0;

        DateTimeOffset now = clock.UtcNow;
        DateTimeOffset latestStart = now + options.LowEnrolmentLead;
        var candidates = await dbContext.TourSchedules.AsNoTracking()
            .Where(schedule => schedule.Status == TourScheduleStatus.Scheduled
                && schedule.StartAtUtc > now
                && schedule.StartAtUtc <= latestStart
                && schedule.MinimumCapacity > 1
                && !dbContext.Notifications.Any(notification =>
                    notification.Type == Notification.DepartureBelowMinimumType
                    && notification.RelatedEntityType == Notification.TourScheduleRelatedEntityType
                    && notification.RelatedEntityId == schedule.Id))
            .Select(schedule => new
            {
                schedule.Id,
                schedule.MinimumCapacity,
                schedule.StartAtUtc,
                schedule.Tour.Title,
                schedule.Tour.OperatorUserId,
                Committed = dbContext.Bookings
                    .Where(booking => booking.TourScheduleId == schedule.Id
                        && (booking.Status == BookingStatus.Confirmed || booking.Status == BookingStatus.DepositPaid))
                    .Sum(booking => (int?)booking.Quantity) ?? 0,
            })
            .OrderBy(schedule => schedule.StartAtUtc)
            .Take(options.BatchSize)
            .ToListAsync(cancellationToken);

        int sent = 0;
        foreach (var schedule in candidates.Where(item => !TourSchedule.IsGuaranteed(item.Committed, item.MinimumCapacity)))
        {
            try
            {
                DateTimeOffset local = schedule.StartAtUtc.ToOffset(TimeSpan.FromHours(7));
                string body = $"Lịch khởi hành {local:HH:mm dd/MM/yyyy} của tour {schedule.Title} mới có "
                    + $"{schedule.Committed}/{schedule.MinimumCapacity} khách tối thiểu. Hệ thống ngừng nhận đặt chỗ "
                    + "72 giờ trước giờ khởi hành. Nếu không tổ chức được, hãy hủy lịch với lý do \"Không đủ khách\" "
                    + "để du khách được hoàn tiền 100% và có thời gian chọn ngày khác.";
                dbContext.Notifications.Add(new Notification
                {
                    UserId = schedule.OperatorUserId,
                    Channel = NotificationChannel.InApp,
                    Type = Notification.DepartureBelowMinimumType,
                    Title = "Lịch khởi hành chưa đủ khách tối thiểu",
                    Body = body.Length > 1000 ? body[..997] + "..." : body,
                    RelatedEntityType = Notification.TourScheduleRelatedEntityType,
                    RelatedEntityId = schedule.Id,
                    Status = NotificationStatus.Pending,
                    CreatedAtUtc = now,
                });
                await dbContext.SaveChangesAsync(cancellationToken);
                sent++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                dbContext.ClearTrackedEntities();
                failures.Add(new TourCompletionFailure(schedule.Id, exception.GetType().Name));
            }
        }

        return sent;
    }

    private async Task<(int Schedules, int Bookings)> CompleteScheduleAsync(
        long scheduleId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        DateTimeOffset cutoff = now - options.CompletionDelay;
        TourSchedule? schedule = await dbContext.TourSchedules
            .SingleOrDefaultAsync(candidate => candidate.Id == scheduleId, cancellationToken);
        if (schedule is null || schedule.EndAtUtc > cutoff
            || schedule.Status is TourScheduleStatus.EmergencyStopped or TourScheduleStatus.Cancelled)
            return (0, 0);

        int schedules = schedule.MarkCompleted(now) ? 1 : 0;
        List<Booking> bookings = await dbContext.Bookings
            .Where(booking => booking.TourScheduleId == scheduleId && booking.Status == BookingStatus.Confirmed)
            .ToListAsync(cancellationToken);

        int completed = 0;
        foreach (Booking booking in bookings)
        {
            if (!booking.MarkCompleted(schedule.EndAtUtc, now))
                continue;

            completed++;
            dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
                actorUserId: null,
                AuditActionTypes.BookingCompleted,
                AuditEntityTypes.Booking,
                booking.Id,
                now,
                AuditOutcome.Success,
                "Tour departure ended.",
                beforeData: JsonSerializer.Serialize(new { status = nameof(BookingStatus.Confirmed) }),
                afterData: JsonSerializer.Serialize(new
                {
                    status = nameof(BookingStatus.Completed),
                    scheduleId,
                    departureEndAtUtc = schedule.EndAtUtc,
                })));
        }

        if (schedules > 0 || completed > 0)
            await dbContext.SaveChangesAsync(cancellationToken);
        return (schedules, completed);
    }
}

/// <summary>Configuration for <see cref="TourCompletionProcessor"/>. Enabled by default (SRS).</summary>
public sealed class TourCompletionOptions
{
    public const string SectionName = "TourCompletion";

    public bool Enabled { get; init; } = true;

    public TimeSpan SweepInterval { get; init; } = TimeSpan.FromMinutes(15);

    public int BatchSize { get; init; } = 100;

    /// <summary>Grace after the departure end before it is closed (late returns, last check-ins).</summary>
    public TimeSpan CompletionDelay { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// How long before departure an operator is warned once that a departure is still below its
    /// minimum participants. Four days leaves a day before the 72-hour booking cutoff. Zero disables.
    /// </summary>
    public TimeSpan LowEnrolmentLead { get; init; } = TimeSpan.FromDays(4);
}

public sealed class TourCompletionOptionsValidator : IValidateOptions<TourCompletionOptions>
{
    public ValidateOptionsResult Validate(string? name, TourCompletionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        if (options.SweepInterval <= TimeSpan.Zero)
            failures.Add($"{nameof(options.SweepInterval)} must be greater than zero.");
        if (options.BatchSize <= 0)
            failures.Add($"{nameof(options.BatchSize)} must be greater than zero.");
        if (options.CompletionDelay < TimeSpan.Zero)
            failures.Add($"{nameof(options.CompletionDelay)} must not be negative.");
        if (options.LowEnrolmentLead < TimeSpan.Zero)
            failures.Add($"{nameof(options.LowEnrolmentLead)} must not be negative.");
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

public sealed record TourCompletionSweepResult(
    int SchedulesCompleted,
    int BookingsCompleted,
    IReadOnlyList<TourCompletionFailure> Failures)
{
    public int LowEnrolmentReminders { get; init; }
}

public sealed record TourCompletionFailure(long ScheduleId, string ExceptionType);
