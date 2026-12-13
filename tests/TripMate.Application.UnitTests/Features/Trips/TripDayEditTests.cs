using FluentAssertions;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.Regenerate;

namespace TripMate.Application.UnitTests.Features.Trips;

public sealed class TripDayEditTests
{
    [Fact]
    public async Task Resolve_ForADayOfATrip_ReturnsTheTrip()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await harness.SeedAsync(4);
        var days = await TripDays.CreateAsync(harness, TripTestData.Command());

        var first = await ItineraryMutationLockResource.ResolveAsync(harness.DbContext, days[0].ItineraryId, default);
        var second = await ItineraryMutationLockResource.ResolveAsync(harness.DbContext, days[1].ItineraryId, default);

        first.Value.TripId.Should().Be(days[0].TripId);
        second.Value.TripId.Should().Be(days[0].TripId);
    }

    [Fact]
    public async Task Regenerate_OfATripDay_TakesTheTripLock()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await harness.SeedAsync(4);
        var days = await TripDays.CreateAsync(harness, TripTestData.Command());
        var mutationLock = new TripDays.RecordingLock();

        await RegenerateAsync(harness, days[0].ItineraryId, mutationLock);

        mutationLock.TripLocks.Should().Equal(days[0].TripId);
        mutationLock.DayLocks.Should().BeEmpty();
    }

    private static Task<TripMate.Application.Common.Models.Result<ItineraryDetailResponse>> RegenerateAsync(
        CreateTripCommandHandlerTests.Harness harness,
        long itineraryId,
        IItineraryMutationLock? mutationLock = null) =>
        new RegenerateItineraryCommandHandler(
            harness.DbContext,
            TripDays.Access(harness.DbContext),
            new ItineraryVersionService(harness.DbContext, harness.Routing),
            mutationLock ?? new TripDays.RecordingLock(),
            harness.Clock).Handle(
                new RegenerateItineraryCommand(itineraryId, TripTestData.Command().TravelerUserId, Guid.NewGuid()),
                CancellationToken.None);
}