using System.Reflection;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Traveler.Bookings.Reminders;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Traveler.Bookings.Reminders;

// TM-247: in-app departure reminder (24h before) and review reminder (24h after the trip ends).
public sealed class TripReminderProcessorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 3, 0, 0, TimeSpan.Zero);

    private static TripReminderProcessor CreateProcessor(TestDbContext db, bool enabled = true, DateTimeOffset? now = null) =>
        new(db, new FakeDateTimeProvider { UtcNow = now ?? Now }, new TripReminderOptions { Enabled = enabled });

    private static async Task<Booking> SeedBookingAsync(
        TestDbContext db, BookingStatus status, DateTimeOffset startAtUtc, DateTimeOffset endAtUtc, long travelerId = 7)
    {
        long id = db.Tours.Count() + 1;
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        Set(tour, nameof(Tour.Id), id);
        Set(tour, nameof(Tour.OperatorUserId), 8L);
        Set(tour, nameof(Tour.Title), "Hạ Long 2N1Đ");
        Set(tour, nameof(Tour.Status), TourStatus.Approved);
        var schedule = (TourSchedule)Activator.CreateInstance(typeof(TourSchedule), nonPublic: true)!;
        Set(schedule, nameof(TourSchedule.Id), id);
        Set(schedule, nameof(TourSchedule.TourId), id);
        Set(schedule, nameof(TourSchedule.Tour), tour);
        Set(schedule, nameof(TourSchedule.StartAtUtc), startAtUtc);
        Set(schedule, nameof(TourSchedule.EndAtUtc), endAtUtc);
        Set(schedule, nameof(TourSchedule.TotalCapacity), 10);
        Set(schedule, nameof(TourSchedule.Status), TourScheduleStatus.Scheduled);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);

        var booking = Booking.Create(travelerId, id, 2, 1_000_000m, status, PaymentStatus.Paid);
        Set(booking, nameof(Booking.BookingCode), $"BK-20261210-{id:D5}");
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking;
    }

    private static async Task AddReviewAsync(TestDbContext db, long bookingId)
    {
        var review = (TripReview)Activator.CreateInstance(typeof(TripReview), nonPublic: true)!;
        Set(review, nameof(TripReview.BookingId), (long?)bookingId);
        Set(review, nameof(TripReview.TravelerUserId), 7L);
        db.TripReviews.Add(review);
        await db.SaveChangesAsync();
    }

    private static Task<List<Notification>> NotificationsAsync(TestDbContext db, string type) =>
        db.Notifications.AsNoTracking().Where(n => n.Type == type).ToListAsync();

    // ---- departure reminder ----

    [Fact]
    public async Task Departure_ConfirmedBookingWithin24Hours_GetsOneInAppReminder()
    {
        await using var db = TestDbContext.Create();
        var booking = await SeedBookingAsync(db, BookingStatus.Confirmed, Now.AddHours(20), Now.AddHours(44));

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.DepartureRemindedCount.Should().Be(1);
        var sent = (await NotificationsAsync(db, Notification.TripDepartureReminderType)).Should().ContainSingle().Subject;
        sent.UserId.Should().Be(7);
        sent.Channel.Should().Be(NotificationChannel.InApp);
        sent.RelatedEntityType.Should().Be(Notification.BookingRelatedEntityType);
        sent.RelatedEntityId.Should().Be(booking.Id);
        sent.Title.Should().Be("Chuyến đi sắp khởi hành");
        sent.Body.Should().Contain("Hạ Long 2N1Đ").And.Contain(booking.BookingCode);
        // Now + 20h = 2026-12-10 23:00 UTC = 06:00 ngày 11/12 giờ Việt Nam.
        sent.Body.Should().Contain("06:00").And.Contain("11/12/2026");
    }

    [Fact]
    public async Task Departure_RunningTwice_DoesNotSendADuplicate()
    {
        await using var db = TestDbContext.Create();
        await SeedBookingAsync(db, BookingStatus.Confirmed, Now.AddHours(20), Now.AddHours(44));
        var processor = CreateProcessor(db);

        await processor.ProcessDueAsync(CancellationToken.None);
        var second = await processor.ProcessDueAsync(CancellationToken.None);

        second.DepartureRemindedCount.Should().Be(0);
        (await NotificationsAsync(db, Notification.TripDepartureReminderType)).Should().HaveCount(1);
    }

    [Fact]
    public async Task Departure_MoreThan24HoursAway_IsNotRemindedYet()
    {
        await using var db = TestDbContext.Create();
        await SeedBookingAsync(db, BookingStatus.Confirmed, Now.AddHours(25), Now.AddHours(49));

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.DepartureRemindedCount.Should().Be(0);
        (await NotificationsAsync(db, Notification.TripDepartureReminderType)).Should().BeEmpty();
    }

    [Fact]
    public async Task Departure_AlreadyStarted_IsNotReminded()
    {
        await using var db = TestDbContext.Create();
        await SeedBookingAsync(db, BookingStatus.Confirmed, Now.AddMinutes(-5), Now.AddHours(20));

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.DepartureRemindedCount.Should().Be(0);
    }

    [Theory]
    [InlineData(BookingStatus.PendingPayment)]
    [InlineData(BookingStatus.DepositPaid)]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Expired)]
    [InlineData(BookingStatus.Interrupted)]
    public async Task Departure_OnlyConfirmedBookingsAreReminded(BookingStatus status)
    {
        await using var db = TestDbContext.Create();
        await SeedBookingAsync(db, status, Now.AddHours(20), Now.AddHours(44));

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.DepartureRemindedCount.Should().Be(0);
        (await NotificationsAsync(db, Notification.TripDepartureReminderType)).Should().BeEmpty();
    }

    // ---- review reminder ----

    [Fact]
    public async Task Review_CompletedTripEnded24HoursAgoWithoutReview_GetsOneInAppReminder()
    {
        await using var db = TestDbContext.Create();
        var booking = await SeedBookingAsync(db, BookingStatus.Completed, Now.AddDays(-3), Now.AddHours(-25));

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.ReviewRemindedCount.Should().Be(1);
        var sent = (await NotificationsAsync(db, Notification.TripReviewReminderType)).Should().ContainSingle().Subject;
        sent.UserId.Should().Be(7);
        sent.Channel.Should().Be(NotificationChannel.InApp);
        sent.RelatedEntityType.Should().Be(Notification.BookingRelatedEntityType);
        sent.RelatedEntityId.Should().Be(booking.Id);
        sent.Title.Should().Be("Bạn thấy chuyến đi thế nào?");
        sent.Body.Should().Contain("Hạ Long 2N1Đ");
    }

    [Fact]
    public async Task Review_RunningTwice_DoesNotSendADuplicate()
    {
        await using var db = TestDbContext.Create();
        await SeedBookingAsync(db, BookingStatus.Completed, Now.AddDays(-3), Now.AddHours(-25));
        var processor = CreateProcessor(db);

        await processor.ProcessDueAsync(CancellationToken.None);
        var second = await processor.ProcessDueAsync(CancellationToken.None);

        second.ReviewRemindedCount.Should().Be(0);
        (await NotificationsAsync(db, Notification.TripReviewReminderType)).Should().HaveCount(1);
    }

    [Fact]
    public async Task Review_TripEndedLessThan24HoursAgo_IsNotRemindedYet()
    {
        await using var db = TestDbContext.Create();
        await SeedBookingAsync(db, BookingStatus.Completed, Now.AddDays(-2), Now.AddHours(-23));

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.ReviewRemindedCount.Should().Be(0);
    }

    [Fact]
    public async Task Review_AlreadyReviewed_IsNotReminded()
    {
        await using var db = TestDbContext.Create();
        var booking = await SeedBookingAsync(db, BookingStatus.Completed, Now.AddDays(-3), Now.AddHours(-25));
        await AddReviewAsync(db, booking.Id);

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.ReviewRemindedCount.Should().Be(0);
        (await NotificationsAsync(db, Notification.TripReviewReminderType)).Should().BeEmpty();
    }

    [Fact]
    public async Task Review_MoreThan14DaysAfterTheTrip_IsNotReminded()
    {
        await using var db = TestDbContext.Create();
        await SeedBookingAsync(db, BookingStatus.Completed, Now.AddDays(-17), Now.AddDays(-15));

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.ReviewRemindedCount.Should().Be(0);
    }

    [Theory]
    [InlineData(BookingStatus.Confirmed)]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.DepositPaid)]
    public async Task Review_OnlyCompletedBookingsAreReminded(BookingStatus status)
    {
        await using var db = TestDbContext.Create();
        await SeedBookingAsync(db, status, Now.AddDays(-3), Now.AddHours(-25));

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.ReviewRemindedCount.Should().Be(0);
    }

    // ---- switches and isolation ----

    [Fact]
    public async Task Disabled_SendsNothing()
    {
        await using var db = TestDbContext.Create();
        await SeedBookingAsync(db, BookingStatus.Confirmed, Now.AddHours(20), Now.AddHours(44));
        await SeedBookingAsync(db, BookingStatus.Completed, Now.AddDays(-3), Now.AddHours(-25));

        var result = await CreateProcessor(db, enabled: false).ProcessDueAsync(CancellationToken.None);

        result.DepartureRemindedCount.Should().Be(0);
        result.ReviewRemindedCount.Should().Be(0);
        (await db.Notifications.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task EachTraveler_GetsTheirOwnReminder()
    {
        await using var db = TestDbContext.Create();
        await SeedBookingAsync(db, BookingStatus.Confirmed, Now.AddHours(10), Now.AddHours(30), travelerId: 7);
        await SeedBookingAsync(db, BookingStatus.Confirmed, Now.AddHours(12), Now.AddHours(30), travelerId: 9);

        var result = await CreateProcessor(db).ProcessDueAsync(CancellationToken.None);

        result.DepartureRemindedCount.Should().Be(2);
        (await NotificationsAsync(db, Notification.TripDepartureReminderType))
            .Select(n => n.UserId).Should().BeEquivalentTo([7L, 9L]);
    }

    [Fact]
    public async Task BatchSize_LimitsHowManyAreProcessedPerSweep()
    {
        await using var db = TestDbContext.Create();
        for (int i = 0; i < 3; i++)
            await SeedBookingAsync(db, BookingStatus.Confirmed, Now.AddHours(10 + i), Now.AddHours(30), travelerId: 10 + i);
        var processor = new TripReminderProcessor(
            db, new FakeDateTimeProvider { UtcNow = Now }, new TripReminderOptions { Enabled = true, BatchSize = 2 });

        var first = await processor.ProcessDueAsync(CancellationToken.None);
        var second = await processor.ProcessDueAsync(CancellationToken.None);

        first.DepartureRemindedCount.Should().Be(2);
        second.DepartureRemindedCount.Should().Be(1);
    }

    private static void Set<T>(object instance, string property, T value) => instance.GetType()
        .GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
        .SetValue(instance, value);
}