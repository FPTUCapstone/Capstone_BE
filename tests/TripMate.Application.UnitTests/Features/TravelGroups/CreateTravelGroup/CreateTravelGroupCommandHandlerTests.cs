using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.TravelGroups.Common;
using TripMate.Application.Features.TravelGroups.CreateTravelGroup;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using Xunit;

namespace TripMate.Application.UnitTests.Features.TravelGroups.CreateTravelGroup;

/**
 * [UC-17] Unit tests for CreateTravelGroupCommandHandler
 */
public class CreateTravelGroupCommandHandlerTests
{
    private readonly FakeDateTimeProvider _dateTimeProvider = new();
    private readonly NoOpTravelGroupCreationLock _creationLock = new();

    [Fact]
    public async Task Handle_WithNonExistentItinerary_ReturnsItineraryNotFound()
    {
        await using var dbContext = TestDbContext.Create();
        var handler = new CreateTravelGroupCommandHandler(dbContext, _dateTimeProvider, _creationLock);

        var command = new CreateTravelGroupCommand(999, "Da Nang Trip", 1, Guid.NewGuid(), [2]);
        var result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(TravelGroupErrorCodes.ItineraryNotFound);
    }

    [Fact]
    public async Task Handle_WhenItineraryBelongsToAnotherTraveler_ReturnsItineraryNotFound()
    {
        await using var dbContext = TestDbContext.Create();
        var itinerary = Itinerary.CreateManual(
            100,
            "Another Traveler Trip",
            "Active",
            _dateTimeProvider.UtcNow);
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();

        var handler = new CreateTravelGroupCommandHandler(dbContext, _dateTimeProvider, _creationLock);
        var command = new CreateTravelGroupCommand(itinerary.Id, "Shared Trip Group", 200, Guid.NewGuid(), [201]);

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(TravelGroupErrorCodes.ItineraryNotFound);
    }

    [Fact]
    public async Task Handle_WithValidRequest_CreatesGroupWithHostWithoutInvitation()
    {
        await using var dbContext = TestDbContext.Create();

        // Seed user and itinerary
        var user = new User
        {
            Email = "traveler@example.com",
            FullName = "Nguyen Van A",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active
        };
        var friend = new User
        {
            Email = "friend-a@example.com",
            FullName = "Nguyen Van B",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active
        };
        dbContext.Users.AddRange(user, friend);
        await dbContext.SaveChangesAsync();

        var friendship = new Friendship(user.Id, friend.Id, _dateTimeProvider.UtcNow);
        friendship.Apply(friend.Id, Friendship.Accept);
        dbContext.Friendships.Add(friendship);

        var itinerary = Itinerary.CreateManual(
            user.Id,
            "Da Nang Beach Day",
            "Active",
            _dateTimeProvider.UtcNow);
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();

        var handler = new CreateTravelGroupCommandHandler(dbContext, _dateTimeProvider, _creationLock);
        var command = new CreateTravelGroupCommand(itinerary.Id, "Da Nang Summer Trip", user.Id, Guid.NewGuid(), [friend.Id]);

        var result = await handler.Handle(command, CancellationToken.None);

        // Assert Result contract
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value.GroupName.Should().Be("Da Nang Summer Trip");
        result.Value.ItineraryId.Should().Be(itinerary.Id);
        result.Value.HostUserId.Should().Be(user.Id);
        result.Value.MemberCount.Should().Be(2);

        // Assert Database persistence
        var groupInDb = await dbContext.TravelGroups
            .Include(g => g.GroupMembers)
            .FirstOrDefaultAsync(g => g.Id == result.Value.GroupId);

        groupInDb.Should().NotBeNull();
        groupInDb!.Name.Should().Be("Da Nang Summer Trip");
        groupInDb.HostUserId.Should().Be(user.Id);

        // Assert Creator is initial Host member plus invited friend
        groupInDb.GroupMembers.Should().HaveCount(2);
        var hostMember = groupInDb.GroupMembers.Single(m => m.UserId == user.Id);
        hostMember.Status.Should().Be(GroupMemberStatus.Active);
        hostMember.LocationSharingEnabled.Should().BeFalse();
        groupInDb.GroupMembers.Single(m => m.UserId == friend.Id).Status.Should().Be(GroupMemberStatus.Active);

    }

    [Fact]
    public async Task Handle_WithRepeatedIdempotencyKey_ReturnsOriginalGroupWithoutDuplicate()
    {
        await using var dbContext = TestDbContext.Create();
        var user = new User
        {
            Email = "idempotent@example.com",
            FullName = "Nguyen Van C",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active
        };
        var friend = new User
        {
            Email = "idempotent-friend@example.com",
            FullName = "Nguyen Van C Friend",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active
        };
        dbContext.Users.AddRange(user, friend);
        await dbContext.SaveChangesAsync();

        var friendship = new Friendship(user.Id, friend.Id, _dateTimeProvider.UtcNow);
        friendship.Apply(friend.Id, Friendship.Accept);
        dbContext.Friendships.Add(friendship);

        var itinerary = Itinerary.CreateManual(
            user.Id,
            "Hue Trip",
            "Active",
            _dateTimeProvider.UtcNow);
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();

        var key = Guid.NewGuid();
        var handler = new CreateTravelGroupCommandHandler(dbContext, _dateTimeProvider, _creationLock);
        var firstResult = await handler.Handle(
            new CreateTravelGroupCommand(itinerary.Id, "Hue Group", user.Id, key, [friend.Id]),
            CancellationToken.None);
        var retryResult = await handler.Handle(
            new CreateTravelGroupCommand(itinerary.Id, "Hue Group", user.Id, key, [friend.Id]),
            CancellationToken.None);

        firstResult.IsSuccess.Should().BeTrue();
        retryResult.IsSuccess.Should().BeTrue();
        retryResult.Value.GroupId.Should().Be(firstResult.Value.GroupId);
        (await dbContext.TravelGroups.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_WhenIdempotencyKeyIsReusedWithDifferentPayload_ReturnsConflict()
    {
        await using var dbContext = TestDbContext.Create();
        var user = new User
        {
            Email = "idempotency-mismatch@example.com",
            FullName = "Nguyen Van D",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active
        };
        var friend = new User
        {
            Email = "idempotency-mismatch-friend@example.com",
            FullName = "Nguyen Van D Friend",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active
        };
        dbContext.Users.AddRange(user, friend);
        await dbContext.SaveChangesAsync();

        var friendship = new Friendship(user.Id, friend.Id, _dateTimeProvider.UtcNow);
        friendship.Apply(friend.Id, Friendship.Accept);
        dbContext.Friendships.Add(friendship);

        var itinerary = Itinerary.CreateManual(
            user.Id,
            "Da Nang Trip",
            "Active",
            _dateTimeProvider.UtcNow);
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();

        var key = Guid.NewGuid();
        var handler = new CreateTravelGroupCommandHandler(dbContext, _dateTimeProvider, _creationLock);
        await handler.Handle(
            new CreateTravelGroupCommand(itinerary.Id, "First Group", user.Id, key, [friend.Id]),
            CancellationToken.None);
        var mismatchResult = await handler.Handle(
            new CreateTravelGroupCommand(itinerary.Id, "Different Group", user.Id, key, [friend.Id]),
            CancellationToken.None);

        mismatchResult.IsFailure.Should().BeTrue();
        mismatchResult.ErrorCode.Should().Be(TravelGroupErrorCodes.IdempotencyKeyPayloadMismatch);
        (await dbContext.TravelGroups.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_WhenHostMembershipPersistenceFails_DoesNotRetainTravelGroup()
    {
        var databaseName = Guid.NewGuid().ToString();
        var seedOptions = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options;

        await using (var seedContext = new TestDbContext(seedOptions))
        {
            seedContext.Users.Add(new User
            {
                Id = 201,
                Email = "rollback-friend@example.com",
                FullName = "Rollback Friend",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active
            });
            var friendship = new Friendship(200, 201, _dateTimeProvider.UtcNow);
            friendship.Apply(201, Friendship.Accept);
            seedContext.Friendships.Add(friendship);
            seedContext.Itineraries.Add(Itinerary.CreateManual(
                200,
                "Da Nang Trip",
                "Active",
                _dateTimeProvider.UtcNow));
            await seedContext.SaveChangesAsync();
        }

        await using (var failingContext = new FailingSaveChangesTestDbContext(seedOptions))
        {
            var itinerary = await failingContext.Itineraries.SingleAsync();
            var handler = new CreateTravelGroupCommandHandler(failingContext, _dateTimeProvider, _creationLock);
            var command = new CreateTravelGroupCommand(itinerary.Id, "Da Nang Group", 200, Guid.NewGuid(), [201]);

            await FluentActions.Invoking(() => handler.Handle(command, CancellationToken.None))
                .Should().ThrowAsync<DbUpdateException>();

            failingContext.TransactionExecutionCount.Should().Be(1);
        }

        await using var verificationContext = new TestDbContext(seedOptions);
        (await verificationContext.TravelGroups.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_AcquiresTheTravelerKeyLockBeforeCreatingTheGroup()
    {
        await using var dbContext = TestDbContext.Create();
        var user = new User
        {
            Email = "locked-operation@example.com",
            FullName = "Locked Operation Traveler",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active
        };
        var friend = new User
        {
            Email = "locked-friend@example.com",
            FullName = "Locked Operation Friend",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active
        };
        dbContext.Users.AddRange(user, friend);
        await dbContext.SaveChangesAsync();

        var friendship = new Friendship(user.Id, friend.Id, _dateTimeProvider.UtcNow);
        friendship.Apply(friend.Id, Friendship.Accept);
        dbContext.Friendships.Add(friendship);

        var itinerary = Itinerary.CreateManual(
            user.Id,
            "Locked Operation Itinerary",
            "Active",
            _dateTimeProvider.UtcNow);
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();

        var key = Guid.NewGuid();
        var recordingLock = new RecordingTravelGroupCreationLock();
        var handler = new CreateTravelGroupCommandHandler(dbContext, _dateTimeProvider, recordingLock);

        var result = await handler.Handle(
            new CreateTravelGroupCommand(itinerary.Id, "Locked Operation Group", user.Id, key, [friend.Id]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        recordingLock.AcquiredKeys.Should().ContainSingle()
            .Which.Should().Be((user.Id, key));
    }
}

internal sealed class NoOpTravelGroupCreationLock : ITravelGroupCreationLock
{
    public Task AcquireAsync(long travelerUserId, Guid idempotencyKey, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task AcquireTripAsync(long tripId, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class RecordingTravelGroupCreationLock : ITravelGroupCreationLock
{
    public List<(long TravelerUserId, Guid IdempotencyKey)> AcquiredKeys { get; } = [];

    public List<long> AcquiredTrips { get; } = [];

    public Task AcquireTripAsync(long tripId, CancellationToken cancellationToken)
    {
        AcquiredTrips.Add(tripId);
        return Task.CompletedTask;
    }

    public Task AcquireAsync(long travelerUserId, Guid idempotencyKey, CancellationToken cancellationToken)
    {
        AcquiredKeys.Add((travelerUserId, idempotencyKey));
        return Task.CompletedTask;
    }
}

internal sealed class FailingSaveChangesTestDbContext(DbContextOptions<TestDbContext> options)
    : TestDbContext(options)
{
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        throw new DbUpdateException("Simulated GroupMember persistence failure.");
}