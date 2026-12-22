using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.Delete;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

/// <summary>DN-04: the owner deletes a draft, with every version of it; anything past the draft stage stays.</summary>
public sealed class DeleteDraftItineraryCommandHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Handle_TheOwner_DeletesEveryVersionOfTheDraftWithItsStops()
    {
        await using var dbContext = TestDbContext.Create();
        var (request, first, latest) = await AddDraftChainAsync(dbContext);
        dbContext.ItineraryVersionOperations.Add(ItineraryVersionOperation.Create(
            request.TravelerUserId, first.Id, ItineraryVersionOperationType.Adjust, Guid.NewGuid(),
            new string('b', 64), Now));
        await dbContext.SaveChangesAsync();

        // Any version id names the draft: the list shows the latest, an old link may hold the first.
        var result = await Handler(dbContext).Handle(
            new DeleteDraftItineraryCommand(first.Id, request.TravelerUserId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await dbContext.Itineraries.AsNoTracking().AnyAsync()).Should().BeFalse();
        (await dbContext.ItineraryItems.AsNoTracking().AnyAsync()).Should().BeFalse();
        (await dbContext.ItineraryVersionOperations.AsNoTracking().AnyAsync()).Should().BeFalse();
        latest.Id.Should().NotBe(first.Id);
    }

    [Fact]
    public async Task Handle_SomeoneElse_IsDeniedAndTheDraftStays()
    {
        await using var dbContext = TestDbContext.Create();
        var (request, _, latest) = await AddDraftChainAsync(dbContext);

        var result = await Handler(dbContext).Handle(
            new DeleteDraftItineraryCommand(latest.Id, request.TravelerUserId + 1), CancellationToken.None);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.AccessDenied);
        (await dbContext.Itineraries.AsNoTracking().CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Handle_AnAcceptedItinerary_IsRefusedAndStays()
    {
        await using var dbContext = TestDbContext.Create();
        var (request, _, latest) = await AddDraftChainAsync(dbContext);
        latest.Accept(Now);
        await dbContext.SaveChangesAsync();

        var result = await Handler(dbContext).Handle(
            new DeleteDraftItineraryCommand(latest.Id, request.TravelerUserId), CancellationToken.None);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.InvalidState);
        (await dbContext.Itineraries.AsNoTracking().CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Handle_ADraftOtherRecordsPointAt_IsRefusedAndStays()
    {
        await using var dbContext = TestDbContext.Create();
        var (request, first, _) = await AddDraftChainAsync(dbContext);
        dbContext.ItineraryPreTripChecks.Add(ItineraryPreTripCheck.Create(
            request.TravelerUserId, "chain", first.Id, new DateOnly(2026, 12, 23), ItineraryPreTripCheck.NoRiskOutcome, 0, Now, null));
        await dbContext.SaveChangesAsync();

        var result = await Handler(dbContext).Handle(
            new DeleteDraftItineraryCommand(first.Id, request.TravelerUserId), CancellationToken.None);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.InvalidState);
        (await dbContext.Itineraries.AsNoTracking().CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Handle_ADayOfAMultiDayTrip_IsRefusedAndStays()
    {
        await using var dbContext = TestDbContext.Create();
        var trip = Trip.Reserve(
            42, Guid.NewGuid(), new string('b', SchedulingRequest.RequestHashLength), "2 ngày",
            new DateOnly(2026, 12, 23), 2, "Asia/Ho_Chi_Minh", null, null, [], Guid.NewGuid(),
            Now.AddHours(1), Now.AddHours(-1));
        dbContext.Trips.Add(trip);
        await dbContext.SaveChangesAsync();
        var (request, first, _) = await AddDraftChainAsync(dbContext, trip);

        // Deleting one day would leave the trip with a hole in it.
        var result = await Handler(dbContext).Handle(
            new DeleteDraftItineraryCommand(first.Id, request.TravelerUserId), CancellationToken.None);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.InvalidState);
        (await dbContext.Itineraries.AsNoTracking().CountAsync()).Should().Be(2);
    }

    private static DeleteDraftItineraryCommandHandler Handler(TestDbContext dbContext) =>
        new(dbContext, new ItineraryAccessService(dbContext));

    private static async Task<(SchedulingRequest Request, Itinerary First, Itinerary Latest)> AddDraftChainAsync(
        TestDbContext dbContext,
        Trip? trip = null)
    {
        var request = SchedulingRequest.Create(
            42, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), Now.AddHours(1),
            "Asia/Ho_Chi_Minh", 16.0471m, 108.2068m, 16.0471m, 108.2068m, null, true, 300,
            TransportMode.Motorbike, 10m, 800_000m, "[]", RestPreference.None, Now.AddHours(-12));
        var ownerId = Guid.NewGuid();
        request.ClaimGeneration(ownerId, Now.AddHours(-11), Now.AddHours(-12));
        request.CompleteGeneration(ownerId, Now.AddHours(-12));
        if (trip is not null)
        {
            request.AssignToTripDay(trip, 1);
        }

        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();

        var first = Itinerary.CreateCspGenerated(request, "Draft trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(50), 1);
        first.AddItem(ItineraryItem.CreateVisit(1, 7, request.StartAtUtc, request.StartAtUtc.AddMinutes(50), false, null, null));
        var latest = Itinerary.CreateCspGenerated(request, "Draft trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(50), 2);
        latest.AddItem(ItineraryItem.CreateVisit(1, 7, request.StartAtUtc, request.StartAtUtc.AddMinutes(50), false, null, null));
        dbContext.Itineraries.AddRange(first, latest);
        await dbContext.SaveChangesAsync();
        return (request, first, latest);
    }
}