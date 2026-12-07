using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Operator.CheckIn.Common;
using TripMate.Application.Features.Operator.CheckIn.Presence;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.TestUtilities.OperatorBookingTestFixtures;
using static TripMate.Application.UnitTests.TestUtilities.OperatorRevenueTestFixtures;

namespace TripMate.Application.UnitTests.Features.Operator.CheckIn.Presence;

/// <summary>
/// UC-43 Option C: marking/unmarking per-participant presence after the booking's single e-ticket
/// scan. Never issues a new QR code and never re-touches Ticket.Status (BR-85/D3 stay untouched).
/// </summary>
public sealed class MarkParticipantPresenceCommandHandlerTests
{
    private const long OperatorUserId = 100;
    private const long OtherOperatorUserId = 999;
    private const long BookerUserId = 200;

    private readonly TestDbContext dbContext = TestDbContext.Create();
    private readonly FakeCurrentUserService currentUserService = new()
    {
        UserId = OperatorUserId,
        Role = nameof(UserRole.TourOperator),
    };
    private readonly FakeDateTimeProvider clock = new() { UtcNow = new DateTimeOffset(2026, 10, 30, 1, 30, 0, TimeSpan.Zero) };
    private readonly MarkParticipantPresenceCommandHandler handler;

    public MarkParticipantPresenceCommandHandlerTests()
    {
        handler = new MarkParticipantPresenceCommandHandler(dbContext, currentUserService, clock);
    }

    private async Task SeedOperatorAsync(long operatorUserId)
    {
        dbContext.Users.Add(new User
        {
            Id = operatorUserId,
            Email = $"operator{operatorUserId}@test.local",
            FullName = "Tour Operator",
            Role = UserRole.TourOperator,
            Status = AccountStatus.Active,
        });
        dbContext.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = operatorUserId,
            CompanyName = "Company",
            TaxCode = $"TAX-{operatorUserId}",
            BusinessLicenseNo = $"LIC-{operatorUserId}",
            ApprovalStatus = OperatorApprovalStatus.Approved,
        });
        await dbContext.SaveChangesAsync();
    }

    /// <summary>Seeds a 3-pax booking owned by <see cref="OperatorUserId"/>, with its ticket already Used unless <paramref name="ticketStatus"/> says otherwise.</summary>
    private async Task<(Booking Booking, Ticket Ticket, BookingParticipant[] Participants)> SeedScannedBookingAsync(
        TicketStatus ticketStatus = TicketStatus.Used)
    {
        await SeedOperatorAsync(OperatorUserId);
        await SeedBookerAsync(dbContext, BookerUserId, "Traveler");
        await SeedTourWithScheduleAsync(dbContext, OperatorUserId, tourId: 1, scheduleId: 1);

        var booking = await SeedBookingAsync(dbContext, bookingId: 1, scheduleId: 1, bookerId: BookerUserId, quantity: 3);
        var ticket = await SeedTicketAsync(dbContext, ticketId: 1, bookingId: booking.Id, status: ticketStatus,
            checkedInAtUtc: ticketStatus == TicketStatus.Used ? clock.UtcNow : null);

        var participants = dbContext.BookingParticipants.Where(p => p.BookingId == booking.Id)
            .OrderBy(p => p.Id).ToArray();
        return (booking, ticket, participants);
    }

    [Fact]
    public async Task Handle_BeforeScan_ReturnsTicketNotScanned()
    {
        var (_, _, participants) = await SeedScannedBookingAsync(TicketStatus.Valid);

        var result = await handler.Handle(
            new MarkParticipantPresenceCommand(participants[0].Id, Present: true), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(CheckInErrorCodes.TicketNotScanned);
        (await dbContext.BookingParticipantCheckIns.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_AfterScan_MarksPresent_AndIsIdempotentOnRepeat()
    {
        var (_, _, participants) = await SeedScannedBookingAsync();

        var first = await handler.Handle(
            new MarkParticipantPresenceCommand(participants[0].Id, Present: true), CancellationToken.None);
        var second = await handler.Handle(
            new MarkParticipantPresenceCommand(participants[0].Id, Present: true), CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        first.Value.Single(p => p.BookingParticipantId == participants[0].Id).IsPresent.Should().BeTrue();
        (await dbContext.BookingParticipantCheckIns.CountAsync(c => c.BookingParticipantId == participants[0].Id))
            .Should().Be(1);
    }

    [Fact]
    public async Task Handle_Unmark_DeletesRow_AndIsNoOpOnRepeat()
    {
        var (_, _, participants) = await SeedScannedBookingAsync();
        await handler.Handle(new MarkParticipantPresenceCommand(participants[0].Id, Present: true), CancellationToken.None);

        var first = await handler.Handle(
            new MarkParticipantPresenceCommand(participants[0].Id, Present: false), CancellationToken.None);
        var second = await handler.Handle(
            new MarkParticipantPresenceCommand(participants[0].Id, Present: false), CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        first.Value.Single(p => p.BookingParticipantId == participants[0].Id).IsPresent.Should().BeFalse();
        (await dbContext.BookingParticipantCheckIns.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_CannotExceedRegisteredParticipantCount()
    {
        var (_, _, participants) = await SeedScannedBookingAsync();

        foreach (var participant in participants)
        {
            await handler.Handle(new MarkParticipantPresenceCommand(participant.Id, Present: true), CancellationToken.None);
        }

        (await dbContext.BookingParticipantCheckIns.CountAsync()).Should().Be(participants.Length);
        participants.Length.Should().Be(3);
    }

    [Fact]
    public async Task Handle_WrongOperator_ReturnsForbidden()
    {
        var (_, _, participants) = await SeedScannedBookingAsync();
        await SeedOperatorAsync(OtherOperatorUserId);
        currentUserService.UserId = OtherOperatorUserId;

        var result = await handler.Handle(
            new MarkParticipantPresenceCommand(participants[0].Id, Present: true), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(CheckInErrorCodes.ScheduleForbidden);
        (await dbContext.BookingParticipantCheckIns.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_ParticipantNotFound_ReturnsNotFound()
    {
        await SeedOperatorAsync(OperatorUserId);

        var result = await handler.Handle(
            new MarkParticipantPresenceCommand(BookingParticipantId: 999_999, Present: true), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(CheckInErrorCodes.ParticipantNotFound);
    }
}
