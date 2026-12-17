using System.Reflection;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Traveler.Bookings.Completion;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Traveler.Bookings.Completion;

// Tour Completion Service: ended departures and their Confirmed bookings become Completed.
public sealed class TourCompletionProcessorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 3, 0, 0, TimeSpan.Zero);

    private static TourCompletionProcessor CreateProcessor(
        TestDbContext db, bool enabled = true, TimeSpan? delay = null) =>
        new(db, new FakeDateTimeProvider { UtcNow = Now },
            new TourCompletionOptions { Enabled = enabled, CompletionDelay = delay ?? TimeSpan.Zero });

    private static async Task<TourSchedule> SeedScheduleAsync(
        TestDbContext db, DateTimeOffset endAtUtc, TourScheduleStatus status = TourScheduleStatus.Scheduled)
    {
        long id = db.TourSchedules.Count() + 1;
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        Set(tour, nameof(Tour.Id), id);
        Set(tour, nameof(Tour.OperatorUserId), 8L);
        Set(tour, nameof(Tour.Title), "Hội An về đêm");
        Set(tour, nameof(Tour.Status), TourStatus.Approved);
        var schedule = (TourSchedule)Activator.CreateInstance(typeof(TourSchedule), nonPublic: true)!;
        Set(schedule, nameof(TourSchedule.Id), id);
        Set(schedule, nameof(TourSchedule.TourId), id);
        Set(schedule, nameof(TourSchedule.Tour), tour);
        Set(schedule, nameof(TourSchedule.StartAtUtc), endAtUtc.AddHours(-8));
        Set(schedule, nameof(TourSchedule.EndAtUtc), endAtUtc);
        Set(schedule, nameof(TourSchedule.TotalCapacity), 10);
        Set(schedule, nameof(TourSchedule.Status), status);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();
        return schedule;
    }

    private static async Task<Booking> SeedBookingAsync(TestDbContext db, long scheduleId, BookingStatus status)
    {
        var booking = Booking.Create(7, scheduleId, 2, 1_000_000m, status,
            status is BookingStatus.PendingPayment or BookingStatus.Expired ? PaymentStatus.Unpaid : PaymentStatus.Paid);
        Set(booking, nameof(Booking.BookingCode), $"BK-20261218-{db.Bookings.Count() + 1:D5}");
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking;
    }

    private static async Task<BookingStatus> StatusOfAsync(TestDbContext db, long bookingId) =>
        (await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == bookingId)).Status;

    [Fact]
    public async Task EndedDeparture_ConfirmedBookingAndScheduleBecomeCompleted_WithAudit()
    {
        await using var db = TestDbContext.Create();
        var schedule = await SeedScheduleAsync(db, Now.AddMinutes(-1));
        var booking = await SeedBookingAsync(db, schedule.Id, BookingStatus.Confirmed);

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.SchedulesCompleted.Should().Be(1);
        result.BookingsCompleted.Should().Be(1);
        result.Failures.Should().BeEmpty();
        (await StatusOfAsync(db, booking.Id)).Should().Be(BookingStatus.Completed);
        (await db.TourSchedules.AsNoTracking().SingleAsync(s => s.Id == schedule.Id)).Status
            .Should().Be(TourScheduleStatus.Completed);
        var audit = (await db.AuditLogs.AsNoTracking().ToListAsync())
            .Should().ContainSingle(log => log.ActionType == AuditActionTypes.BookingCompleted).Subject;
        audit.AffectedEntityId.Should().Be(booking.Id);
    }

    [Fact]
    public async Task DepartureStillRunning_NothingChanges()
    {
        await using var db = TestDbContext.Create();
        var schedule = await SeedScheduleAsync(db, Now.AddMinutes(1));
        var booking = await SeedBookingAsync(db, schedule.Id, BookingStatus.Confirmed);

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.BookingsCompleted.Should().Be(0);
        (await StatusOfAsync(db, booking.Id)).Should().Be(BookingStatus.Confirmed);
    }

    [Fact]
    public async Task CompletionDelay_IsHonoured()
    {
        await using var db = TestDbContext.Create();
        var schedule = await SeedScheduleAsync(db, Now.AddMinutes(-30));
        var booking = await SeedBookingAsync(db, schedule.Id, BookingStatus.Confirmed);

        await CreateProcessor(db, delay: TimeSpan.FromHours(1)).ProcessDueAsync(CancellationToken.None);

        (await StatusOfAsync(db, booking.Id)).Should().Be(BookingStatus.Confirmed);
    }

    [Theory]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Expired)]
    [InlineData(BookingStatus.Interrupted)]
    [InlineData(BookingStatus.PendingPayment)]
    public async Task NonConfirmedBookings_AreNeverCompleted(BookingStatus status)
    {
        await using var db = TestDbContext.Create();
        var schedule = await SeedScheduleAsync(db, Now.AddDays(-1));
        var booking = await SeedBookingAsync(db, schedule.Id, status);

        await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        (await StatusOfAsync(db, booking.Id)).Should().Be(status);
    }

    [Theory]
    [InlineData(TourScheduleStatus.EmergencyStopped)]
    [InlineData(TourScheduleStatus.Cancelled)]
    public async Task StoppedOrCancelledDepartures_AreLeftAlone(TourScheduleStatus status)
    {
        await using var db = TestDbContext.Create();
        var schedule = await SeedScheduleAsync(db, Now.AddDays(-1), status);
        var booking = await SeedBookingAsync(db, schedule.Id, BookingStatus.Confirmed);

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.BookingsCompleted.Should().Be(0);
        (await StatusOfAsync(db, booking.Id)).Should().Be(BookingStatus.Confirmed);
        (await db.TourSchedules.AsNoTracking().SingleAsync(s => s.Id == schedule.Id)).Status.Should().Be(status);
    }

    [Fact]
    public async Task RunningTwice_IsIdempotent()
    {
        await using var db = TestDbContext.Create();
        var schedule = await SeedScheduleAsync(db, Now.AddHours(-2));
        await SeedBookingAsync(db, schedule.Id, BookingStatus.Confirmed);
        var processor = CreateProcessor(db);

        await processor.ProcessDueAsync(CancellationToken.None);
        var second = await processor.ProcessDueAsync(CancellationToken.None);

        second.SchedulesCompleted.Should().Be(0);
        second.BookingsCompleted.Should().Be(0);
        (await db.AuditLogs.AsNoTracking().CountAsync(log => log.ActionType == AuditActionTypes.BookingCompleted))
            .Should().Be(1);
    }

    [Fact]
    public async Task Disabled_DoesNothing()
    {
        await using var db = TestDbContext.Create();
        var schedule = await SeedScheduleAsync(db, Now.AddDays(-1));
        var booking = await SeedBookingAsync(db, schedule.Id, BookingStatus.Confirmed);

        await CreateProcessor(db, enabled: false).ProcessDueAsync(CancellationToken.None);

        (await StatusOfAsync(db, booking.Id)).Should().Be(BookingStatus.Confirmed);
    }

    [Fact]
    public void Booking_MarkCompleted_OnlyAfterEnd()
    {
        var booking = Booking.Create(7, 1, 1, 100m, BookingStatus.Confirmed, PaymentStatus.Paid);

        booking.MarkCompleted(Now.AddMinutes(1), Now).Should().BeFalse();
        booking.Status.Should().Be(BookingStatus.Confirmed);
        booking.MarkCompleted(Now, Now).Should().BeTrue();
        booking.Status.Should().Be(BookingStatus.Completed);
        booking.MarkCompleted(Now, Now).Should().BeFalse();
    }

    private static void Set(object target, string propertyName, object? value)
    {
        Type? type = target.GetType();
        while (type is not null)
        {
            PropertyInfo? property = type.GetProperty(propertyName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (property is not null)
            {
                property.SetValue(target, value);
                return;
            }

            type = type.BaseType;
        }

        throw new InvalidOperationException($"Property {propertyName} not found.");
    }
}
