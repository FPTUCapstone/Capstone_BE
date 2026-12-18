using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.GetDetail;
using TripMate.Application.Features.Itineraries.List;
using TripMate.Application.Features.Trips.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;

using Harness = TripMate.Application.UnitTests.Features.Trips.CreateTripCommandHandlerTests.Harness;

namespace TripMate.Application.UnitTests.Features.Trips;

public sealed class TripItineraryListTests
{
    private static async Task<TripResponse> CreateAsync(Harness harness, int days = 3, string? title = null)
    {
        await harness.SeedAsync(12);
        var result = await harness.Handler().Handle(
            TripTestData.Command(days) with { Title = title }, CancellationToken.None);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        return result.Value;
    }

    private static async Task<ItinerarySummaryPage> ListAsync(
        Harness harness,
        DateTimeOffset now,
        bool groupTrips = true,
        int page = 1,
        int pageSize = 20)
    {
        var result = await new ListMyItinerariesQueryHandler(
                harness.DbContext, new FakeDateTimeProvider { UtcNow = now })
            .Handle(new ListMyItinerariesQuery(5, page, pageSize, null, groupTrips), CancellationToken.None);
        return result.Value;
    }

    [Fact]
    public async Task List_WithoutGroupTrips_ReturnsEveryDayWithItsTripFields()
    {
        await using var harness = new Harness();
        var trip = await CreateAsync(harness);

        var page = await ListAsync(harness, TripTestData.Now, groupTrips: false);

        page.TotalCount.Should().Be(3);
        page.Items.Should().OnlyContain(item => item.TripId == trip.TripId && item.DayCount == 3);
        page.Items.Select(item => item.DayNo).Should().BeEquivalentTo(new int?[] { 1, 2, 3 });
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(9, 3)]
    public async Task List_GroupTrips_ReturnsOneRowForTheDayOfToday(int daysAfterNow, int expectedDay)
    {
        await using var harness = new Harness();
        var trip = await CreateAsync(harness);

        var page = await ListAsync(harness, TripTestData.Now.AddDays(daysAfterNow));

        page.TotalCount.Should().Be(1);
        var row = page.Items.Single();
        row.DayNo.Should().Be(expectedDay);
        row.TripId.Should().Be(trip.TripId);
        row.Status.Should().Be(Itinerary.DraftStatus);
        row.ValidFrom.Should().Be(trip.Days[0].ValidFrom);
        row.ValidTo.Should().Be(trip.Days[2].ValidTo);
        row.StopCount.Should().Be(trip.Days.Sum(day => day.StopCount));
    }

    [Theory]
    [InlineData("Cancelled,Cancelled,Cancelled", "Cancelled")]
    [InlineData("Cancelled,Draft,Cancelled", "Draft")]
    [InlineData("Draft,Active,Cancelled", "Active")]
    public async Task List_GroupTrips_AggregatesTheStatusOfEveryDay(string statuses, string expected)
    {
        await using var harness = new Harness();
        var trip = await CreateAsync(harness);
        var values = statuses.Split(',');
        for (var index = 0; index < values.Length; index++)
        {
            var itinerary = await harness.DbContext.Itineraries
                .SingleAsync(item => item.Id == trip.Days[index].ItineraryId);
            harness.DbContext.Entry(itinerary).Property(nameof(Itinerary.Status)).CurrentValue = values[index];
        }

        await harness.DbContext.SaveChangesAsync();

        var page = await ListAsync(harness, TripTestData.Now);

        page.Items.Single().Status.Should().Be(expected);
    }

    [Fact]
    public async Task List_GroupTrips_PrefersTripTitle()
    {
        await using var harness = new Harness();
        await CreateAsync(harness, title: "Đà Nẵng 3 ngày");

        var page = await ListAsync(harness, TripTestData.Now);

        page.Items.Single().Title.Should().Be("Đà Nẵng 3 ngày");
    }

    // Pickers list every day and add "Ngày x/y" themselves; the day's own title does not say which trip it is.
    [Fact]
    public async Task List_WithoutGroupTrips_NamesEveryDayAfterItsTrip()
    {
        await using var harness = new Harness();
        await CreateAsync(harness, title: "Đà Nẵng 3 ngày");

        var page = await ListAsync(harness, TripTestData.Now, groupTrips: false);

        page.Items.Should().HaveCount(3).And.OnlyContain(item => item.Title == "Đà Nẵng 3 ngày");
    }

    [Fact]
    public async Task List_GroupTrips_PagesAcrossTripsAndSingleDays()
    {
        await using var harness = new Harness();
        await CreateAsync(harness);
        harness.DbContext.Itineraries.Add(
            Itinerary.CreateManual(5, "Lịch tự tạo", Itinerary.DraftStatus, TripTestData.Now));
        await harness.DbContext.SaveChangesAsync();

        var first = await ListAsync(harness, TripTestData.Now, pageSize: 1);
        var second = await ListAsync(harness, TripTestData.Now, page: 2, pageSize: 1);

        first.TotalCount.Should().Be(2);
        first.Items.Concat(second.Items).Select(item => item.TripId.HasValue)
            .Should().BeEquivalentTo([true, false]);
    }

    [Fact]
    public async Task Detail_TripDay_HasTripFields()
    {
        await using var harness = new Harness();
        var trip = await CreateAsync(harness);
        var context = await ItineraryDetailContext.LoadAsync(
            harness.DbContext,
            trip.Days[1].SchedulingRequestId,
            CancellationToken.None);
        var itinerary = await harness.DbContext.Itineraries
            .Include(item => item.Items)
            .SingleAsync(item => item.Id == trip.Days[1].ItineraryId);

        var response = GetItineraryDetailQueryHandler.ToResponse(
            itinerary, true, context.Request, context.EndPoi, tripReturn: context.TripReturn);

        response.TripId.Should().Be(trip.TripId);
        response.DayNo.Should().Be(2);
        response.DayCount.Should().Be(3);
    }

    private static async Task AddSessionAsync(Harness harness, long itineraryId, bool finished)
    {
        var item = await harness.DbContext.ItineraryItems.FirstAsync(row => row.ItineraryId == itineraryId);
        var session = TripSession.Start(
            itineraryId,
            itineraryId,
            5,
            Guid.NewGuid(),
            TripTestData.Now,
            TripTestData.Now.AddDays(30),
            [TripSessionItem.Snapshot(
                item.Id, 1, 1, "Place", 16.05m, 108.2m, TripTestData.Now, TripTestData.Now.AddHours(1), false)]);
        harness.DbContext.TripSessions.Add(session);
        if (finished)
        {
            var entry = harness.DbContext.Entry(session);
            entry.Property(nameof(TripSession.EndedAtUtc)).CurrentValue = (DateTimeOffset?)TripTestData.Now;
            entry.Property(nameof(TripSession.CompletionReason)).CurrentValue = TripSession.RouteFinishedReason;
        }

        await harness.DbContext.SaveChangesAsync();
    }

    [Fact]
    public async Task List_GroupTrips_FinishedTrip_IsCompleted()
    {
        await using var harness = new Harness();
        var trip = await CreateAsync(harness, days: 2);
        foreach (var day in trip.Days)
        {
            var itinerary = await harness.DbContext.Itineraries.SingleAsync(item => item.Id == day.ItineraryId);
            itinerary.Accept(TripTestData.Now);
            await harness.DbContext.SaveChangesAsync();
            await AddSessionAsync(harness, day.ItineraryId, finished: true);
        }

        var page = await ListAsync(harness, TripTestData.Now.AddDays(9));

        page.Items.Single().Status.Should().Be(Itinerary.CompletedStatus);
    }

    [Fact]
    public async Task List_GroupTrips_ShowsTheDayBeingNavigated()
    {
        await using var harness = new Harness();
        var trip = await CreateAsync(harness);
        await AddSessionAsync(harness, trip.Days[2].ItineraryId, finished: false);

        var page = await ListAsync(harness, TripTestData.Now);

        page.Items.Single().DayNo.Should().Be(3);
        page.Items.Single().OpenNavigationSessionId.Should().NotBeNull();
    }

    [Fact]
    public async Task List_GroupTrips_MemberSeesOnlyTheirDay()
    {
        await using var harness = new Harness();
        var trip = await CreateAsync(harness);
        var group = TravelGroup.Create(trip.Days[1].ItineraryId, 5, "Day two", TripTestData.Now);
        group.AddMember(GroupMember.CreateHost(group, 5, TripTestData.Now));
        group.AddMember(GroupMember.CreateMember(group, 77, TripTestData.Now));
        harness.DbContext.TravelGroups.Add(group);
        await harness.DbContext.SaveChangesAsync();

        var result = await new ListMyItinerariesQueryHandler(
                harness.DbContext, new FakeDateTimeProvider { UtcNow = TripTestData.Now })
            .Handle(new ListMyItinerariesQuery(77, 1, 20, null, GroupTrips: true), CancellationToken.None);

        result.Value.TotalCount.Should().Be(1);
        var row = result.Value.Items.Single();
        row.DayNo.Should().Be(2);
        row.StopCount.Should().Be(trip.Days[1].StopCount);
    }
}