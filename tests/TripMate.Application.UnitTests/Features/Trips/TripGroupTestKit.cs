using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.TravelGroups.CreateTravelGroup;
using TripMate.Application.UnitTests.Features.TravelGroups.CreateTravelGroup;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Trips;

/// <summary>A trip with its traveler, a friend and a stranger, for the travel group tests.</summary>
internal static class TripGroupTestKit
{
    /// <summary>The traveler of <see cref="TripTestData.Command"/>.</summary>
    public const long OwnerId = 5;

    public const long FriendId = 1_000;

    public const long OutsiderId = 2_000;

    public static async Task<TripDays.TripDay[]> CreateTripAsync(
        CreateTripCommandHandlerTests.Harness harness,
        int days = 2,
        string? title = null)
    {
        await harness.SeedAsync(days * 6);
        await SeedPeopleAsync(harness.DbContext);
        return await TripDays.CreateAsync(harness, TripTestData.Command(days) with { Title = title });
    }

    public static async Task SeedPeopleAsync(TestDbContext dbContext)
    {
        foreach (var (id, name) in new[] { (OwnerId, "Owner"), (FriendId, "Friend"), (OutsiderId, "Outsider") })
        {
            dbContext.Users.Add(new User
            {
                Id = id,
                Email = $"{name}@example.com",
                FullName = name,
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
            });
        }

        var friendship = new Friendship(OwnerId, FriendId, TripTestData.Now);
        friendship.Apply(FriendId, Friendship.Accept);
        dbContext.Friendships.Add(friendship);
        await dbContext.SaveChangesAsync();
    }

    public static Task<Result<CreateTravelGroupResponse>> CreateGroupAsync(
        TestDbContext dbContext,
        long itineraryId,
        Guid? key = null,
        ITravelGroupCreationLock? creationLock = null,
        long hostUserId = OwnerId) =>
        new CreateTravelGroupCommandHandler(
                dbContext,
                new FakeDateTimeProvider { UtcNow = TripTestData.Now },
                creationLock ?? new NoOpTravelGroupCreationLock())
            .Handle(
                new CreateTravelGroupCommand(
                    itineraryId, "Nhóm Đà Nẵng", hostUserId, key ?? Guid.NewGuid(), [FriendId]),
                CancellationToken.None);
}