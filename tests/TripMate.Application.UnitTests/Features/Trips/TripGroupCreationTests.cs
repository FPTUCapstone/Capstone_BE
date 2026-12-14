using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.TravelGroups.Common;
using TripMate.Application.UnitTests.Features.TravelGroups.CreateTravelGroup;
using TripMate.Domain.Entities;

using static TripMate.Application.UnitTests.Features.Trips.TripGroupTestKit;

namespace TripMate.Application.UnitTests.Features.Trips;

public sealed class TripGroupCreationTests
{
    [Fact]
    public async Task Create_OnATripDay_StoresTheTripAndTakesItsLock()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        var creationLock = new RecordingTravelGroupCreationLock();

        var result = await CreateGroupAsync(harness.DbContext, days[1].ItineraryId, creationLock: creationLock);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.TripId.Should().Be(days[1].TripId);
        (await harness.DbContext.TravelGroups.SingleAsync()).TripId.Should().Be(days[1].TripId);
        creationLock.AcquiredTrips.Should().Equal(days[1].TripId);
    }

    [Fact]
    public async Task Create_OnASingleDay_HasNoTripAndAllowsASecondGroup()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await SeedPeopleAsync(harness.DbContext);
        var itinerary = Itinerary.CreateManual(OwnerId, "Một ngày", "Active", TripTestData.Now);
        harness.DbContext.Itineraries.Add(itinerary);
        await harness.DbContext.SaveChangesAsync();
        var creationLock = new RecordingTravelGroupCreationLock();

        var first = await CreateGroupAsync(harness.DbContext, itinerary.Id, creationLock: creationLock);
        var second = await CreateGroupAsync(harness.DbContext, itinerary.Id, creationLock: creationLock);

        first.Value.TripId.Should().BeNull();
        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        creationLock.AcquiredTrips.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_WhenTheTripAlreadyHasAnActiveGroup_ReturnsConflict()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        await CreateGroupAsync(harness.DbContext, days[0].ItineraryId);

        var result = await CreateGroupAsync(harness.DbContext, days[1].ItineraryId);

        result.ErrorCode.Should().Be(TravelGroupErrorCodes.TripAlreadyGrouped);
        (await harness.DbContext.TravelGroups.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Create_AfterTheTripGroupClosed_Succeeds()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        await CreateGroupAsync(harness.DbContext, days[0].ItineraryId);
        var group = await harness.DbContext.TravelGroups.Include(item => item.GroupMembers).SingleAsync();
        foreach (var member in group.GroupMembers)
        {
            member.Leave(TripTestData.Now);
        }

        group.Close(TripTestData.Now);
        await harness.DbContext.SaveChangesAsync();

        var result = await CreateGroupAsync(harness.DbContext, days[1].ItineraryId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task Create_ReplayedKeyOnATrip_ReturnsTheSameGroup()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        var key = Guid.NewGuid();
        var first = await CreateGroupAsync(harness.DbContext, days[0].ItineraryId, key);

        var replay = await CreateGroupAsync(harness.DbContext, days[0].ItineraryId, key);

        replay.IsSuccess.Should().BeTrue(replay.ErrorMessage);
        replay.Value.GroupId.Should().Be(first.Value.GroupId);
        replay.Value.TripId.Should().Be(days[0].TripId);
    }

    [Fact]
    public async Task Create_ByAnotherTraveler_TakesNoTripLock()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        var creationLock = new RecordingTravelGroupCreationLock();

        var result = await CreateGroupAsync(
            harness.DbContext, days[0].ItineraryId, creationLock: creationLock, hostUserId: OutsiderId);

        result.ErrorCode.Should().Be(TravelGroupErrorCodes.ItineraryNotFound);
        creationLock.AcquiredTrips.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void TravelGroup_RejectsANonPositiveTripId(long tripId)
    {
        var create = () => TravelGroup.Create(1, OwnerId, "Nhóm", TripTestData.Now, tripId);

        create.Should().Throw<ArgumentOutOfRangeException>();
    }
}