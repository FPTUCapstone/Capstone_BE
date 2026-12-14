using FluentAssertions;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Trips.Common;
using TripMate.Application.Features.Trips.Create;
using TripMate.Application.Features.Trips.Planning;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Trips;

public sealed class TripInputTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    private readonly FakeDateTimeProvider _clock = new() { UtcNow = TripTestData.Now };

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public void Validator_AllowsTwoToFourDays(int days, bool valid) =>
        Validate(TripTestData.Command(days)).Should().Be(valid);

    [Theory]
    [InlineData(8, 0, 8, 59, false)]
    [InlineData(8, 0, 9, 0, true)]
    [InlineData(6, 0, 22, 0, true)]
    [InlineData(6, 0, 22, 1, false)]
    [InlineData(20, 0, 8, 0, false)]
    public void Validator_ChecksEveryDayWindow(int fromHour, int fromMinute, int toHour, int toMinute, bool valid)
    {
        var day = new TripDayHours(new TimeOnly(fromHour, fromMinute), new TimeOnly(toHour, toMinute));

        Validate(TripTestData.Command() with { Days = [new TripDayHours(), day] }).Should().Be(valid);
    }

    [Theory]
    [InlineData(1, 0, false)] // 08:00 Vietnam: day 1 starting 07:59 has passed
    [InlineData(0, 58, true)] // 07:58 Vietnam: not yet
    public void Validator_RefusesADay1StartThatHasPassed(int utcHour, int utcMinute, bool valid)
    {
        _clock.UtcNow = new DateTimeOffset(2026, 12, 21, utcHour, utcMinute, 0, TimeSpan.Zero);
        var command = TripTestData.Command() with
        {
            Days = [new TripDayHours(new TimeOnly(7, 59), new TimeOnly(20, 0)), new TripDayHours()],
        };

        Validate(command).Should().Be(valid);
    }

    [Theory]
    [InlineData(12, true)]
    [InlineData(13, false)]
    public void Validator_AllowsSixChosenPlacesPerDay(int count, bool valid) =>
        Validate(TripTestData.Command() with { MandatoryPoiIds = Enumerable.Range(1, count).Select(id => (long)id).ToArray() })
            .Should().Be(valid);

    [Fact]
    public void Validator_RefusesDuplicatesAndALongTitle()
    {
        Validate(TripTestData.Command() with { MandatoryPoiIds = [3L, 3L] }).Should().BeFalse();
        Validate(TripTestData.Command() with { Title = new string('a', 201) }).Should().BeFalse();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Layout_FollowsTheStartAndEndTable(bool withLodging, bool withEndPoi)
    {
        var lodging = withLodging ? Poi(100, "Nơi ở", 16.10m) : null;
        var endPoi = withEndPoi ? Poi(200, "Sân bay", 16.20m) : null;

        var days = TripDayLayout.Build(TripTestData.Command(3), Vietnam, lodging, endPoi);

        days.Select(day => day.DayNo).Should().Equal(1, 2, 3);
        days.Select(day => day.Date).Should().Equal(
            TripTestData.StartDate, TripTestData.StartDate.AddDays(1), TripTestData.StartDate.AddDays(2));
        days[0].StartAtUtc.Should().Be(new DateTimeOffset(2026, 12, 21, 1, 0, 0, TimeSpan.Zero));
        days.Should().OnlyContain(day => day.AvailableMinutes == 720);
        var home = lodging?.Latitude ?? 16.05m;
        days.Select(day => day.Start.Latitude).Should().Equal(16.05m, home, home);
        days.Select(day => day.End.Latitude).Should().Equal(home, home, endPoi?.Latitude ?? 16.05m);
        days[0].StoredEndPoiId.Should().Be(lodging?.Id);
        days[1].StoredReturnToStart.Should().BeTrue();
        days[2].StoredEndPoiId.Should().Be(endPoi?.Id);
        days[2].StoredReturnToStart.Should().Be(endPoi is null);
    }

    [Fact]
    public async Task DayEnd_LastDayFromALodging_IsTheTripStart()
    {
        await using var dbContext = TestDbContext.Create();
        var requests = await SeedTripAsync(dbContext, lodgingPoiId: 100);

        var lastDay = await TripDayEnd.ResolveAsync(dbContext, requests[2], CancellationToken.None);
        var middleDay = await TripDayEnd.ResolveAsync(dbContext, requests[1], CancellationToken.None);

        lastDay.Point.Latitude.Should().Be(16.05m);
        lastDay.Name.Should().Be("Điểm xuất phát");
        middleDay.Point.Latitude.Should().Be(16.11m);
        var context = await ItineraryDetailContext.LoadAsync(dbContext, requests[2].Id, CancellationToken.None);
        context.TripReturn!.Latitude.Should().Be(16.05m);
        context.TripReturn.Name.Should().Be("Điểm xuất phát");
    }

    [Fact]
    public async Task DayEnd_APlace_KeepsItsAddress()
    {
        await using var dbContext = TestDbContext.Create();
        var poi = await TripTestData.SeedPoiAsync(dbContext, "Sân bay", address: "1 Duy Tân");
        var requests = await SeedTripAsync(dbContext, lodgingPoiId: null, lastDayEndPoiId: poi.Id);

        var end = await TripDayEnd.ResolveAsync(dbContext, requests[2], CancellationToken.None);

        end.Point.PoiId.Should().Be(poi.Id);
        end.Name.Should().Be("Sân bay");
        end.Address.Should().Be("1 Duy Tân");
    }

    private bool Validate(CreateTripCommand command) =>
        new CreateTripCommandValidator(_clock).Validate(command).IsValid;

    private static PointOfInterest Poi(long id, string name, decimal latitude)
    {
        var poi = PointOfInterest.Create(
            PoiCategory.Create("Culture", null), name, latitude, 108.25m, 1, TripTestData.Now);
        poi.Id = id;
        return poi;
    }

    private static async Task<SchedulingRequest[]> SeedTripAsync(
        TestDbContext dbContext,
        long? lodgingPoiId,
        long? lastDayEndPoiId = null)
    {
        var owner = Guid.NewGuid();
        var trip = Trip.Reserve(
            5, Guid.NewGuid(), new string('a', 64), null, TripTestData.StartDate, 3, "Asia/Ho_Chi_Minh",
            lodgingPoiId, null, [], owner, TripTestData.Now.AddMinutes(1), TripTestData.Now);
        dbContext.Trips.Add(trip);
        var requests = new SchedulingRequest[3];
        for (var day = 1; day <= 3; day++)
        {
            var endPoiId = day == 3 ? lastDayEndPoiId : null;
            var request = SchedulingRequest.Create(
                5, Guid.NewGuid(), new string('b', 64), TripTestData.Now.AddDays(day), "Asia/Ho_Chi_Minh",
                day == 1 ? 16.05m : 16.11m, 108.20m, 16.05m, 108.20m, endPoiId, endPoiId is null, 720,
                TransportMode.Motorbike, 10m, null, "[]", RestPreference.None, TripTestData.Now,
                day == 1 ? "Điểm xuất phát" : "Nơi ở");
            request.AssignToTripDay(trip, day);
            dbContext.SchedulingRequests.Add(request);
            requests[day - 1] = request;
        }

        await dbContext.SaveChangesAsync();
        return requests;
    }
}