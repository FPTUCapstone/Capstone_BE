using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.TravelGroups.LeaveTravelGroup;
using TripMate.Application.Features.TravelGroups.RemoveGroupMember;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;

using static TripMate.Application.UnitTests.Features.Trips.TripGroupTestKit;

namespace TripMate.Application.UnitTests.Features.Trips;

/// <summary>Losing a trip group ends the navigation it gave access to, whichever day that is.</summary>
public sealed class TripGroupLeaveTests
{
    private static readonly FakeDateTimeProvider Clock = new() { UtcNow = TripTestData.Now };

    [Fact]
    public async Task Leave_WhileNavigatingAnotherTripDay_RevokesTheSession()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness, days: 3);
        var groupId = (await CreateGroupAsync(harness.DbContext, days[0].ItineraryId)).Value.GroupId;
        var session = await NavigateAsync(harness.DbContext, days[2].ItineraryId, FriendId);

        var result = await LeaveAsync(harness.DbContext, groupId, FriendId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        session.FsmState.Should().Be(TripSession.CompletedState);
        session.CompletionReason.Should().Be(TripSession.GroupAccessRevokedReason);
    }

    [Fact]
    public async Task Remove_WhileNavigatingAnotherTripDay_RevokesTheSession()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness, days: 3);
        var groupId = (await CreateGroupAsync(harness.DbContext, days[0].ItineraryId)).Value.GroupId;
        var session = await NavigateAsync(harness.DbContext, days[2].ItineraryId, FriendId);
        var handler = new RemoveGroupMemberCommandHandler(
            harness.DbContext,
            Clock,
            new NoOpLocks(),
            TripDays.Access(harness.DbContext),
            NullLogger<RemoveGroupMemberCommandHandler>.Instance);

        var result = await handler.Handle(
            new RemoveGroupMemberCommand(groupId, FriendId, OwnerId, Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        session.FsmState.Should().Be(TripSession.CompletedState);
        session.CompletionReason.Should().Be(TripSession.GroupAccessRevokedReason);
    }

    [Fact]
    public async Task Leave_WhileNavigatingOwnItinerary_KeepsTheSession()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        var groupId = (await CreateGroupAsync(harness.DbContext, days[0].ItineraryId)).Value.GroupId;
        var own = Itinerary.CreateManual(FriendId, "Của bạn", Itinerary.ActiveStatus, TripTestData.Now);
        harness.DbContext.Itineraries.Add(own);
        await harness.DbContext.SaveChangesAsync();
        var session = await NavigateAsync(harness.DbContext, own.Id, FriendId);

        var result = await LeaveAsync(harness.DbContext, groupId, FriendId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        session.FsmState.Should().Be(TripSession.NavigatingState);
        session.EndedAtUtc.Should().BeNull();
    }

    private static async Task<TripSession> NavigateAsync(TestDbContext dbContext, long itineraryId, long userId)
    {
        var session = TripSession.Start(
            itineraryId, itineraryId, userId, Guid.NewGuid(),
            TripTestData.Now.AddHours(-1), TripTestData.Now.AddHours(2),
            [TripSessionItem.Snapshot(1, 1, 1, "Meeting point", 16m, 108m,
                TripTestData.Now, TripTestData.Now.AddHours(1), true)]);
        dbContext.TripSessions.Add(session);
        await dbContext.SaveChangesAsync();
        return session;
    }

    private static Task<Application.Common.Models.Result<LeaveTravelGroupResponse>> LeaveAsync(
        TestDbContext dbContext,
        long groupId,
        long userId) =>
        new LeaveTravelGroupCommandHandler(
                dbContext,
                Clock,
                new NoOpLocks(),
                TripDays.Access(dbContext),
                NullLogger<LeaveTravelGroupCommandHandler>.Instance)
            .Handle(new LeaveTravelGroupCommand(groupId, userId, Guid.NewGuid()), CancellationToken.None);

    private sealed class NoOpLocks : IGroupLeaveLock, IGroupJoinLock
    {
        public Task AcquireOperationLockAsync(long travelerUserId, Guid idempotencyKey, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task AcquireCodeLockAsync(string normalizedInviteCode, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task AcquireGroupLockAsync(long groupId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
