using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.PreTripCheck;
using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.Itineraries;

public sealed class GetItineraryPreTripCheckQueryHandlerTests
{
    private const long TravelerId = 7;

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    // Thursday 10/12/2026 09:00 local (UTC+7).
    private static readonly DateTimeOffset Morning = new(2026, 12, 10, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Handle_Owner_MapsTheEvaluationToTheDto()
    {
        await using var db = CreateDbContext();
        var itinerary = await SeedAsync(db, Itinerary.ActiveStatus, Morning);
        var risk = new PreTripStopRiskDto(11, 41, "Bãi biển Mỹ Khê", [PreTripRiskRules.Storm()]);
        var tip = new WeatherTipDto("weather_tip.uv", WeatherTipRules.InfoSeverity, "Mang kem chống nắng");
        var evaluator = new StubEvaluator(new PreTripCheckResult(itinerary.Id, "2026-12-10", true, [risk], [tip]));

        var result = await CreateHandler(db, itinerary, evaluator).Handle(Query(itinerary), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEquivalentTo(new ItineraryPreTripCheckDto(
            itinerary.Id,
            "2026-12-10",
            PreTripRiskRules.TimeZoneId,
            Now,
            true,
            [risk],
            [tip]));
        evaluator.Calls.Should().Equal(itinerary.Id);
    }

    [Fact]
    public async Task Handle_EvaluatesTheCurrentVersionResolvedByAccess()
    {
        await using var db = CreateDbContext();
        var current = await SeedAsync(db, Itinerary.ActiveStatus, Morning);
        var evaluator = new StubEvaluator(new PreTripCheckResult(current.Id, "2026-12-10", true, [], []));
        var handler = new GetItineraryPreTripCheckQueryHandler(
            db, new StubAccessService(current), evaluator, new FixedClock(Now));

        // The traveler opened an older version id; access resolves the chain's current version.
        var result = await handler.Handle(new GetItineraryPreTripCheckQuery(current.Id + 100, TravelerId), CancellationToken.None);

        result.Value.ItineraryId.Should().Be(current.Id);
        evaluator.Calls.Should().Equal(current.Id);
    }

    [Fact]
    public async Task Handle_AccessFailure_PassesThroughWithoutEvaluating()
    {
        await using var db = CreateDbContext();
        var itinerary = await SeedAsync(db, Itinerary.ActiveStatus, Morning);
        var evaluator = new StubEvaluator(null);
        var handler = new GetItineraryPreTripCheckQueryHandler(
            db, new StubAccessService(null, ItineraryErrorCodes.AccessDenied), evaluator, new FixedClock(Now));

        var result = await handler.Handle(new GetItineraryPreTripCheckQuery(itinerary.Id, 999), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ItineraryErrorCodes.AccessDenied);
        evaluator.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(Itinerary.CancelledStatus)]
    [InlineData(Itinerary.CompletedStatus)]
    [InlineData(Itinerary.DraftStatus)]
    public async Task Handle_NonActiveItinerary_ReturnsEmptyWithoutEvaluating(string status)
    {
        await using var db = CreateDbContext();
        var itinerary = await SeedAsync(db, status, Morning);
        var evaluator = new StubEvaluator(null);

        var result = await CreateHandler(db, itinerary, evaluator).Handle(Query(itinerary), CancellationToken.None);

        ShouldBeEmpty(result, itinerary.Id);
        evaluator.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_BookedTourItinerary_ReturnsEmptyWithoutEvaluating()
    {
        await using var db = CreateDbContext();
        var itinerary = await SeedAsync(db, Itinerary.ActiveStatus, Morning, bookedTour: true);
        var evaluator = new StubEvaluator(null);

        var result = await CreateHandler(db, itinerary, evaluator).Handle(Query(itinerary), CancellationToken.None);

        ShouldBeEmpty(result, itinerary.Id);
        evaluator.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_PastItinerary_ReturnsEmptyWithoutEvaluating()
    {
        await using var db = CreateDbContext();
        var itinerary = await SeedAsync(db, Itinerary.ActiveStatus, Now.AddDays(-2));
        var evaluator = new StubEvaluator(null);

        var result = await CreateHandler(db, itinerary, evaluator).Handle(Query(itinerary), CancellationToken.None);

        ShouldBeEmpty(result, itinerary.Id);
        evaluator.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ItineraryUnderWay_IsStillChecked()
    {
        await using var db = CreateDbContext();
        // The first stop ended an hour ago, the second one is still ahead.
        var itinerary = await SeedAsync(db, Itinerary.ActiveStatus, Now.AddHours(-2), Now.AddHours(1));
        var evaluator = new StubEvaluator(new PreTripCheckResult(itinerary.Id, "2026-12-09", false, [], []));

        var result = await CreateHandler(db, itinerary, evaluator).Handle(Query(itinerary), CancellationToken.None);

        result.Value.Date.Should().Be("2026-12-09");
        evaluator.Calls.Should().Equal(itinerary.Id);
    }

    [Fact]
    public async Task Handle_NoTimedVisitStop_ReturnsEmpty()
    {
        await using var db = CreateDbContext();
        var itinerary = await SeedAsync(db, Itinerary.ActiveStatus);
        var evaluator = new StubEvaluator(null);

        var result = await CreateHandler(db, itinerary, evaluator).Handle(Query(itinerary), CancellationToken.None);

        ShouldBeEmpty(result, itinerary.Id);
    }

    [Fact]
    public void Validator_RejectsNonPositiveIds()
    {
        var validator = new GetItineraryPreTripCheckQueryValidator();

        validator.Validate(new GetItineraryPreTripCheckQuery(0, TravelerId)).IsValid.Should().BeFalse();
        validator.Validate(new GetItineraryPreTripCheckQuery(1, 0)).IsValid.Should().BeFalse();
        validator.Validate(new GetItineraryPreTripCheckQuery(1, TravelerId)).IsValid.Should().BeTrue();
    }

    private static void ShouldBeEmpty(Result<ItineraryPreTripCheckDto> result, long itineraryId)
    {
        result.IsSuccess.Should().BeTrue();
        result.Value.ItineraryId.Should().Be(itineraryId);
        result.Value.Date.Should().BeNull();
        result.Value.TimeZoneId.Should().Be(PreTripRiskRules.TimeZoneId);
        result.Value.CheckedAtUtc.Should().Be(Now);
        result.Value.WeatherAvailable.Should().BeFalse();
        result.Value.Stops.Should().BeEmpty();
        result.Value.Tips.Should().BeEmpty();
    }

    private static TestDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<TestDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static GetItineraryPreTripCheckQuery Query(Itinerary itinerary) => new(itinerary.Id, TravelerId);

    private static GetItineraryPreTripCheckQueryHandler CreateHandler(
        TestDbContext db, Itinerary itinerary, StubEvaluator evaluator) =>
        new(db, new StubAccessService(itinerary), evaluator, new FixedClock(Now));

    private static async Task<Itinerary> SeedAsync(
        TestDbContext db, string status, params DateTimeOffset[] arrivals) =>
        await SeedAsync(db, status, arrivals, bookedTour: false);

    private static async Task<Itinerary> SeedAsync(
        TestDbContext db, string status, DateTimeOffset arrival, bool bookedTour) =>
        await SeedAsync(db, status, [arrival], bookedTour);

    private static async Task<Itinerary> SeedAsync(
        TestDbContext db, string status, DateTimeOffset[] arrivals, bool bookedTour)
    {
        var category = PoiCategory.Create("PreTrip", null);
        db.PoiCategories.Add(category);
        await db.SaveChangesAsync();

        // A booked tour itinerary is always created Active.
        var itinerary = bookedTour
            ? Itinerary.CreateBookedTour(TravelerId, "PreTrip", sourceBookingId: 1, sourceTourId: 1, Now)
            : Itinerary.CreateManual(TravelerId, "PreTrip", status, Now);

        var sequence = 1;
        foreach (var arrival in arrivals)
        {
            var poi = PointOfInterest.Create(category, $"POI {sequence}", 16.05m, 108.20m, TravelerId, Now);
            db.PointsOfInterest.Add(poi);
            await db.SaveChangesAsync();
            itinerary.AddItem(ItineraryItem.CreateVisit(sequence++, poi.Id, arrival, arrival.AddHours(1), false, 0m, null));
        }

        db.Itineraries.Add(itinerary);
        await db.SaveChangesAsync();
        return itinerary;
    }

    private sealed class StubEvaluator(PreTripCheckResult? result) : IPreTripCheckEvaluator
    {
        public List<long> Calls { get; } = [];

        public Task<PreTripCheckResult?> EvaluateAsync(long itineraryId, CancellationToken cancellationToken)
        {
            Calls.Add(itineraryId);
            return Task.FromResult(result);
        }
    }

    private sealed class StubAccessService(Itinerary? itinerary, string errorCode = ItineraryErrorCodes.NotFound)
        : IItineraryAccessService
    {
        public Task<Result<ItineraryAccess>> ResolveCurrentAsync(
            long itineraryId, long travelerUserId, bool trackCurrent, CancellationToken cancellationToken) =>
            Task.FromResult(itinerary is null
                ? Result.Failure<ItineraryAccess>(errorCode, "No access.")
                : Result.Success(new ItineraryAccess(ItineraryDetailAccessKind.Owner, itineraryId, 0, itinerary, true)));
    }

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => now;
    }
}