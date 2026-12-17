using System.Reflection;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Traveler.Bookings.Completion;
using TripMate.Application.Features.Traveler.Bookings.Participants;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Traveler.Bookings.Participants;

public sealed class BookingParticipantsTests
{
    private static readonly DateTimeOffset Departure = new(2026, 12, 30, 1, 0, 0, TimeSpan.Zero);

    private static async Task<Booking> SeedAsync(TestDbContext db, BookingStatus status = BookingStatus.Confirmed,
        int minimumCapacity = 1, int quantity = 2)
    {
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        Set(tour, nameof(Tour.Id), 21L);
        Set(tour, nameof(Tour.OperatorUserId), 8L);
        Set(tour, nameof(Tour.Title), "Cù Lao Chàm");
        Set(tour, nameof(Tour.Status), TourStatus.Approved);
        var schedule = (TourSchedule)Activator.CreateInstance(typeof(TourSchedule), nonPublic: true)!;
        Set(schedule, nameof(TourSchedule.Id), 31L);
        Set(schedule, nameof(TourSchedule.TourId), 21L);
        Set(schedule, nameof(TourSchedule.Tour), tour);
        Set(schedule, nameof(TourSchedule.StartAtUtc), Departure);
        Set(schedule, nameof(TourSchedule.EndAtUtc), Departure.AddHours(10));
        Set(schedule, nameof(TourSchedule.TotalCapacity), 20);
        Set(schedule, nameof(TourSchedule.MinimumCapacity), minimumCapacity);
        Set(schedule, nameof(TourSchedule.Status), TourScheduleStatus.Scheduled);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        var participants = Enumerable.Range(1, quantity).Select(index =>
            BookingParticipant.Create($"Khach {index}", ParticipantType.Adult, "0900000000", null, null, null, null))
            .ToArray();
        var booking = Booking.Create($"BK-20261201-0000{quantity}", 7, 31, null, 500_000m, 0m, 500_000m * quantity,
            participants, Departure.AddDays(-10), Departure.AddDays(-9));
        if (status == BookingStatus.Confirmed)
            booking.MarkPaid(Departure.AddDays(-10));
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking;
    }

    private static UpdateBookingParticipantCommandHandler UpdateHandler(TestDbContext db, DateTimeOffset now) =>
        new(db, new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = now }, new ReversingProtector());

    [Fact]
    public async Task Traveler_FixesNameAndDocument_BeforeCutoff_AuditsWithoutPlaintextAndNotifiesOperator()
    {
        await using var db = TestDbContext.Create();
        var booking = await SeedAsync(db);
        long participantId = booking.Participants.First().Id;

        var result = await UpdateHandler(db, Departure.AddDays(-3)).Handle(new UpdateBookingParticipantCommand(
            booking.Id, participantId, "Nguyễn Văn An", "0911222333", "an@example.com",
            BookingIdDocumentType.CCCD, "079123456789", "VNM"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        db.ClearTrackedEntities();
        var stored = await db.BookingParticipants.SingleAsync(p => p.Id == participantId);
        stored.FullName.Should().Be("Nguyễn Văn An");
        stored.IdDocumentNumber.Should().Be("987654321970", "the document number is stored protected");
        var audit = await db.AuditLogs.SingleAsync();
        audit.ActionType.Should().Be(AuditActionTypes.BookingParticipantUpdated);
        audit.AfterData.Should().NotContain("079123456789");
        (await db.Notifications.SingleAsync()).UserId.Should().Be(8);
    }

    [Fact]
    public async Task Edit_IsClosedWithin24HoursOfDeparture()
    {
        await using var db = TestDbContext.Create();
        var booking = await SeedAsync(db);

        var result = await UpdateHandler(db, Departure.AddHours(-23)).Handle(new UpdateBookingParticipantCommand(
            booking.Id, booking.Participants.First().Id, "Tên mới", null, null, null, null, null),
            CancellationToken.None);

        result.ErrorCode.Should().Be(BookingParticipantErrorCodes.EditClosed);
    }

    [Fact]
    public async Task Edit_OfAnotherTravelersBooking_IsNotFound()
    {
        await using var db = TestDbContext.Create();
        var booking = await SeedAsync(db);
        var handler = new UpdateBookingParticipantCommandHandler(db,
            new FakeCurrentUserService { UserId = 99, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Departure.AddDays(-3) }, new ReversingProtector());

        var result = await handler.Handle(new UpdateBookingParticipantCommand(
            booking.Id, booking.Participants.First().Id, "X", null, null, null, null, null), CancellationToken.None);

        result.ErrorCode.Should().Be(BookingParticipantErrorCodes.NotFound);
    }

    [Fact]
    public async Task List_MasksTheDocumentNumber()
    {
        await using var db = TestDbContext.Create();
        var booking = await SeedAsync(db);
        await UpdateHandler(db, Departure.AddDays(-3)).Handle(new UpdateBookingParticipantCommand(
            booking.Id, booking.Participants.First().Id, "An", null, null, BookingIdDocumentType.CCCD,
            "079123456789", null), CancellationToken.None);
        var handler = new GetMyBookingParticipantsQueryHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Departure.AddDays(-3) }, new ReversingProtector());

        var result = await handler.Handle(new GetMyBookingParticipantsQuery(booking.Id), CancellationToken.None);

        result.Value.CanEdit.Should().BeTrue();
        result.Value.Participants.First().IdDocumentNumberMasked.Should().Be("••••••••6789");
    }

    [Fact]
    public async Task LowEnrolment_OperatorIsWarnedOnce_FourDaysBeforeDeparture()
    {
        await using var db = TestDbContext.Create();
        await SeedAsync(db, minimumCapacity: 6, quantity: 2);
        var processor = new TourCompletionProcessor(db, new FakeDateTimeProvider { UtcNow = Departure.AddDays(-3.5) },
            new TourCompletionOptions());

        var first = await processor.ProcessDueAsync(CancellationToken.None);
        var second = await processor.ProcessDueAsync(CancellationToken.None);

        first.LowEnrolmentReminders.Should().Be(1);
        second.LowEnrolmentReminders.Should().Be(0);
        var notice = await db.Notifications.SingleAsync();
        notice.UserId.Should().Be(8);
        notice.Type.Should().Be(Notification.DepartureBelowMinimumType);
        notice.Body.Should().Contain("2/6");
    }

    [Fact]
    public async Task LowEnrolment_GuaranteedDeparture_IsNotFlagged()
    {
        await using var db = TestDbContext.Create();
        await SeedAsync(db, minimumCapacity: 2, quantity: 2);
        var processor = new TourCompletionProcessor(db, new FakeDateTimeProvider { UtcNow = Departure.AddDays(-3.5) },
            new TourCompletionOptions());

        var result = await processor.ProcessDueAsync(CancellationToken.None);

        result.LowEnrolmentReminders.Should().Be(0);
    }

    private sealed class ReversingProtector : IPiiProtector
    {
        public string Protect(string plaintext) => new(plaintext.Reverse().ToArray());

        public string Unprotect(string protectedValue) => new(protectedValue.Reverse().ToArray());
    }

    private static void Set<T>(object instance, string property, T value) => instance.GetType()
        .GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
        .SetValue(instance, value);
}
