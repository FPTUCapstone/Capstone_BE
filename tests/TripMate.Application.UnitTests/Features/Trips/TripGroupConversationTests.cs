using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Features.TravelGroups.GetConversations;
using TripMate.Application.Features.TravelGroups.GetMembers;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;

using static TripMate.Application.UnitTests.Features.Trips.TripGroupTestKit;

namespace TripMate.Application.UnitTests.Features.Trips;

/// <summary>A client can tell that a group belongs to a whole trip and name it after that trip.</summary>
public sealed class TripGroupConversationTests
{
    private const string TripTitle = "Đà Nẵng ba ngày";

    [Fact]
    public async Task TripGroup_ReturnsTripIdAndTripTitle()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness, days: 3, title: TripTitle);
        var groupId = (await CreateGroupAsync(harness.DbContext, days[1].ItineraryId)).Value.GroupId;

        var conversation = await ConversationAsync(harness.DbContext);
        var members = await new GetTravelGroupMembersQueryHandler(
                harness.DbContext, NullLogger<GetTravelGroupMembersQueryHandler>.Instance)
            .Handle(new GetTravelGroupMembersQuery(groupId, FriendId), CancellationToken.None);

        conversation.TripId.Should().Be(days[0].TripId);
        conversation.ItineraryTitle.Should().Be(TripTitle);
        conversation.ItineraryId.Should().Be(days[1].ItineraryId);
        members.Value.TripId.Should().Be(days[0].TripId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task TripGroupWithoutTripTitle_KeepsTheItineraryTitle(string? tripTitle)
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await CreateTripAsync(harness, title: TripTitle);
        // Creation turns a blank title into null; a row written another way may still hold one.
        var trip = await harness.DbContext.Trips.SingleAsync();
        typeof(Trip).GetProperty(nameof(Trip.Title))!.SetValue(trip, tripTitle);
        await harness.DbContext.SaveChangesAsync();
        await CreateGroupAsync(harness.DbContext, days[0].ItineraryId);
        var dayTitle = (await TripDays.CurrentAsync(harness.DbContext, days[0].RequestId)).Title;

        var conversation = await ConversationAsync(harness.DbContext);

        conversation.ItineraryTitle.Should().Be(dayTitle);
        conversation.TripId.Should().Be(days[0].TripId);
    }

    [Fact]
    public async Task SingleDayGroup_HasNoTripId()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await SeedPeopleAsync(harness.DbContext);
        var itinerary = Itinerary.CreateManual(OwnerId, "Một ngày", "Active", TripTestData.Now);
        harness.DbContext.Itineraries.Add(itinerary);
        await harness.DbContext.SaveChangesAsync();
        await CreateGroupAsync(harness.DbContext, itinerary.Id);

        var conversation = await ConversationAsync(harness.DbContext);

        conversation.TripId.Should().BeNull();
        conversation.ItineraryTitle.Should().Be("Một ngày");
    }

    private static async Task<TravelGroupConversationResponse> ConversationAsync(TestDbContext dbContext)
    {
        var result = await new GetTravelGroupConversationsQueryHandler(dbContext)
            .Handle(new GetTravelGroupConversationsQuery(FriendId), CancellationToken.None);
        return result.Value.Items.Single();
    }
}