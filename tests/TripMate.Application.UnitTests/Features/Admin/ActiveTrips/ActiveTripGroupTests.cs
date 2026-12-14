using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Admin.ActiveTrips.GetDetails;
using TripMate.Application.Features.Admin.ActiveTrips.GetList;
using TripMate.Application.UnitTests.Features.Trips;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;

using static TripMate.Application.UnitTests.Features.Trips.TripGroupTestKit;

namespace TripMate.Application.UnitTests.Features.Admin.ActiveTrips;

/// <summary>The group of a multi-day trip shows on the trip in progress, whichever day is being navigated.</summary>
public sealed class ActiveTripGroupTests
{
    private const string GroupName = "Nhóm Đà Nẵng";

    private const string ClosedGroupName = "Nhóm cũ";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task List_SessionOnAnyTripDay_ShowsOnlyTheActiveGroup(int sessionDay)
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        await SeedClosedGroupAsync(harness.DbContext, days[0].ItineraryId);
        await CreateGroupAsync(harness.DbContext, days[0].ItineraryId);
        await NavigateAsync(harness.DbContext, days[sessionDay].ItineraryId);

        var result = await ListAsync(harness.DbContext);
        var byName = await ListAsync(harness.DbContext, "Đà Nẵng");
        var byClosedName = await ListAsync(harness.DbContext, ClosedGroupName);

        var item = result.Items.Should().ContainSingle().Subject;
        item.GroupOrTraveler.Should().Be(GroupName);
        item.Members.Should().Be(2);
        result.Summary.TravelersOnTrip.Should().Be(2);
        byName.Items.Should().ContainSingle();
        byClosedName.Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Details_SessionOnAnyTripDay_ShowsOnlyTheActiveGroup(int sessionDay)
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        await SeedClosedGroupAsync(harness.DbContext, days[0].ItineraryId);
        await CreateGroupAsync(harness.DbContext, days[0].ItineraryId);
        var session = await NavigateAsync(harness.DbContext, days[sessionDay].ItineraryId);

        var result = await new GetActiveTripDetailsQueryHandler(harness.DbContext, new Staff(), new Clock())
            .Handle(new GetActiveTripDetailsQuery(session.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.GroupOrTraveler.Should().Be(GroupName);
        result.Value.Members.Should().Be(2);
        result.Value.GroupPanel.Should().ContainSingle().Which.Members.Should().HaveCount(2);
    }

    [Fact]
    public async Task List_SingleDaySession_DoesNotPickUpATripGroup()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness);
        await CreateGroupAsync(harness.DbContext, days[0].ItineraryId);
        var single = Itinerary.CreateManual(OwnerId, "Một ngày", Itinerary.ActiveStatus, TripTestData.Now);
        harness.DbContext.Itineraries.Add(single);
        await harness.DbContext.SaveChangesAsync();
        await NavigateAsync(harness.DbContext, single.Id);

        var result = await ListAsync(harness.DbContext);

        var item = result.Items.Should().ContainSingle().Subject;
        item.GroupOrTraveler.Should().Be("Owner");
        item.Members.Should().Be(1);
        result.Summary.TravelersOnTrip.Should().Be(1);
    }

    private static async Task SeedClosedGroupAsync(TestDbContext dbContext, long itineraryId)
    {
        await CreateGroupAsync(dbContext, itineraryId);
        var group = await dbContext.TravelGroups.Include(item => item.GroupMembers).SingleAsync();
        group.Rename(ClosedGroupName);
        foreach (var member in group.GroupMembers)
        {
            member.Leave(TripTestData.Now);
        }

        group.Close(TripTestData.Now);
        await dbContext.SaveChangesAsync();
    }

    private static async Task<TripSession> NavigateAsync(TestDbContext dbContext, long itineraryId)
    {
        var session = TripSession.Start(
            itineraryId, itineraryId, OwnerId, Guid.NewGuid(),
            TripTestData.Now.AddHours(-1), TripTestData.Now.AddHours(2),
            [TripSessionItem.Snapshot(1, 1, 1, "Meeting point", 16m, 108m,
                TripTestData.Now, TripTestData.Now.AddHours(1), true)]);
        dbContext.TripSessions.Add(session);
        await dbContext.SaveChangesAsync();
        return session;
    }

    private static async Task<ActiveTripsResponseDto> ListAsync(TestDbContext dbContext, string? keyword = null)
    {
        var result = await new GetActiveTripsQueryHandler(dbContext, new Staff(), new Clock())
            .Handle(new GetActiveTripsQuery(keyword), CancellationToken.None);
        return result.Value;
    }

    private sealed record Staff : ICurrentUserService
    {
        public long? UserId => 1;

        public string? Role => "Staff";
    }

    private sealed class Clock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => TripTestData.Now;
    }
}