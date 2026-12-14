using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.List;
using TripMate.Application.Features.Trips.Common;
using TripMate.Application.Features.Trips.Get;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.Features.Trips.TripGroupTestKit;

namespace TripMate.Application.UnitTests.Features.Trips;

/// <summary>A group created on one day of a trip opens every day of it to its members, for reading only.</summary>
public sealed class TripGroupAccessTests
{
    [Fact]
    public async Task Member_CanOpenEveryDay()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness, days: 3);
        await CreateGroupAsync(harness.DbContext, days[1].ItineraryId);

        foreach (var day in days)
        {
            var access = await OpenAsync(harness.DbContext, day.ItineraryId, FriendId);

            access.IsSuccess.Should().BeTrue(access.ErrorMessage);
            access.Value.CanManage.Should().BeFalse();
        }
    }

    [Fact]
    public async Task Outsider_CannotOpenAnyDay()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        await CreateGroupAsync(harness.DbContext, days[0].ItineraryId);

        foreach (var day in days)
        {
            var access = await OpenAsync(harness.DbContext, day.ItineraryId, OutsiderId);

            access.ErrorCode.Should().Be(ItineraryErrorCodes.AccessDenied);
        }
    }

    [Fact]
    public async Task MemberOfASingleDayGroup_CannotOpenOtherItineraries()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        var grouped = await SeedSingleDayAsync(harness.DbContext, "Có nhóm");
        var other = await SeedSingleDayAsync(harness.DbContext, "Không nhóm");
        await CreateGroupAsync(harness.DbContext, grouped.Id);

        (await OpenAsync(harness.DbContext, grouped.Id, FriendId)).IsSuccess.Should().BeTrue();
        (await OpenAsync(harness.DbContext, other.Id, FriendId)).ErrorCode
            .Should().Be(ItineraryErrorCodes.AccessDenied);
        (await OpenAsync(harness.DbContext, days[0].ItineraryId, FriendId)).ErrorCode
            .Should().Be(ItineraryErrorCodes.AccessDenied);
        (await GetTripAsync(harness.DbContext, days[0].TripId, FriendId)).ErrorCode
            .Should().Be(TripErrorCodes.AccessDenied);
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("left")]
    [InlineData("closed")]
    public async Task RemovedOrLeftMember_AndClosedGroup_GiveNoAccess(string ending)
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        await CreateGroupAsync(harness.DbContext, days[0].ItineraryId);

        await EndMembershipAsync(harness.DbContext, ending);

        (await OpenAsync(harness.DbContext, days[1].ItineraryId, FriendId)).ErrorCode
            .Should().Be(ItineraryErrorCodes.AccessDenied);
        (await ListAsync(harness.DbContext, FriendId)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task List_Member_SeesAllDays()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness, days: 3);
        await CreateGroupAsync(harness.DbContext, days[1].ItineraryId);

        var page = await ListAsync(harness.DbContext, FriendId);

        page.Items.Select(item => item.ItineraryId)
            .Should().BeEquivalentTo(days.Select(day => day.ItineraryId));
        page.Items.Should().OnlyContain(item => !item.CanManage);
        (await ListAsync(harness.DbContext, OutsiderId)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task List_Member_GroupTrips_SeesOneRowWithTheWholeTrip()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness, days: 3);
        await CreateGroupAsync(harness.DbContext, days[1].ItineraryId);
        var ids = days.Select(day => day.ItineraryId).ToArray();
        var itineraries = await harness.DbContext.Itineraries
            .AsNoTracking()
            .Where(itinerary => ids.Contains(itinerary.Id))
            .ToListAsync();

        var page = await ListAsync(harness.DbContext, FriendId, groupTrips: true);

        var row = page.Items.Should().ContainSingle().Subject;
        page.TotalCount.Should().Be(1);
        row.TripId.Should().Be(days[0].TripId);
        row.DayCount.Should().Be(3);
        row.StopCount.Should().Be(days.Sum(day => day.VisitIds.Length));
        row.ValidFrom.Should().Be(itineraries.Min(itinerary => itinerary.ValidFromUtc));
        row.ValidTo.Should().Be(itineraries.Max(itinerary => itinerary.ValidToUtc));
    }

    [Fact]
    public async Task GetTrip_Member_Reads()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        await CreateGroupAsync(harness.DbContext, days[0].ItineraryId);

        var member = await GetTripAsync(harness.DbContext, days[0].TripId, FriendId);
        var owner = await GetTripAsync(harness.DbContext, days[0].TripId, OwnerId);

        member.IsSuccess.Should().BeTrue(member.ErrorMessage);
        member.Value.IsOwner.Should().BeFalse();
        member.Value.Days.Select(day => day.ItineraryId)
            .Should().Equal(days.Select(day => day.ItineraryId));
        owner.Value.IsOwner.Should().BeTrue();
    }

    [Theory]
    [InlineData("none", OutsiderId)]
    [InlineData("removed", FriendId)]
    [InlineData("left", FriendId)]
    [InlineData("closed", FriendId)]
    public async Task GetTrip_OutsiderOrRemovedMember_IsDenied(string ending, long userId)
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        await CreateGroupAsync(harness.DbContext, days[0].ItineraryId);

        await EndMembershipAsync(harness.DbContext, ending);

        var result = await GetTripAsync(harness.DbContext, days[0].TripId, userId);

        result.ErrorCode.Should().Be(TripErrorCodes.AccessDenied);
    }

    private static Task<Result<ItineraryAccess>> OpenAsync(TestDbContext dbContext, long itineraryId, long userId) =>
        TripDays.Access(dbContext).ResolveCurrentAsync(itineraryId, userId, false, CancellationToken.None);

    private static Task<Result<TripResponse>> GetTripAsync(TestDbContext dbContext, long tripId, long userId) =>
        new GetTripQueryHandler(dbContext).Handle(new GetTripQuery(tripId, userId), CancellationToken.None);

    private static async Task<ItinerarySummaryPage> ListAsync(
        TestDbContext dbContext,
        long userId,
        bool groupTrips = false)
    {
        var handler = new ListMyItinerariesQueryHandler(
            dbContext, new FakeDateTimeProvider { UtcNow = TripTestData.Now });
        var result = await handler.Handle(
            new ListMyItinerariesQuery(userId, 1, 20, GroupTrips: groupTrips), CancellationToken.None);
        return result.Value;
    }

    /// <summary>A generated single-day itinerary; a group opens those, not hand-made ones.</summary>
    private static async Task<Itinerary> SeedSingleDayAsync(TestDbContext dbContext, string title)
    {
        var worker = Guid.NewGuid();
        var request = SchedulingRequest.Create(
            OwnerId, Guid.NewGuid(), new string('c', 64), TripTestData.Now.AddDays(30), "Asia/Ho_Chi_Minh",
            16.05m, 108.22m, 16.05m, 108.22m, null, true, 720, TransportMode.Motorbike, 10m, null,
            "[]", RestPreference.Auto, TripTestData.Now);
        request.ClaimGeneration(worker, TripTestData.Now.AddMinutes(1), TripTestData.Now);
        request.CompleteGeneration(worker, TripTestData.Now.AddSeconds(5));
        dbContext.SchedulingRequests.Add(request);
        var itinerary = Itinerary.CreateCspGenerated(
            request, title, TripTestData.Now.AddDays(30), TripTestData.Now.AddDays(30).AddHours(8));
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();
        return itinerary;
    }

    /// <summary>"removed" and "left" end the friend's membership, "closed" empties and closes the group.</summary>
    private static async Task EndMembershipAsync(TestDbContext dbContext, string ending)
    {
        var group = await dbContext.TravelGroups.Include(item => item.GroupMembers).SingleAsync();
        var friend = group.GroupMembers.Single(member => member.UserId == FriendId);
        switch (ending)
        {
            case "removed":
                friend.Remove(TripTestData.Now);
                break;
            case "left":
                friend.Leave(TripTestData.Now);
                break;
            case "closed":
                foreach (var member in group.GroupMembers)
                {
                    member.Leave(TripTestData.Now);
                }

                group.Close(TripTestData.Now);
                break;
        }

        await dbContext.SaveChangesAsync();
    }
}
