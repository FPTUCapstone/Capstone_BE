using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Trips.Create;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Trips;

/// <summary>A trip made by the real create handler, described day by day for the tests that change one day.</summary>
internal static class TripDays
{
    public sealed record TripDay(int DayNo, long TripId, long ItineraryId, long RequestId, long[] VisitIds);

    public static async Task<TripDay[]> CreateAsync(
        CreateTripCommandHandlerTests.Harness harness,
        CreateTripCommand command)
    {
        var created = await harness.Handler().Handle(command, CancellationToken.None);
        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
        var days = new List<TripDay>(created.Value.Days.Count);
        foreach (var day in created.Value.Days)
        {
            var current = await CurrentAsync(harness.DbContext, day.SchedulingRequestId);
            days.Add(new TripDay(
                day.DayNo,
                created.Value.TripId,
                current.Id,
                day.SchedulingRequestId,
                VisitIds(current)));
        }

        return [.. days];
    }

    public static Task<Itinerary> CurrentAsync(TestDbContext dbContext, long requestId) =>
        dbContext.Itineraries
            .AsNoTracking()
            .Include(itinerary => itinerary.Items)
            .Where(itinerary => itinerary.SchedulingRequestId == requestId)
            .OrderByDescending(itinerary => itinerary.Version)
            .ThenByDescending(itinerary => itinerary.Id)
            .FirstAsync();

    public static long[] VisitIds(Itinerary itinerary) =>
        itinerary.Items
            .Where(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId.HasValue)
            .OrderBy(item => item.SequenceNo)
            .Select(item => item.PointOfInterestId!.Value)
            .ToArray();

    public static ItineraryAccessService Access(TestDbContext dbContext) => new(dbContext);

    public sealed class RecordingLock : IItineraryMutationLock
    {
        public List<long> DayLocks { get; } = [];

        public List<long> TripLocks { get; } = [];

        public Task AcquireAsync(long mutationResourceId, CancellationToken cancellationToken)
        {
            DayLocks.Add(mutationResourceId);
            return Task.CompletedTask;
        }

        public Task AcquireTripAsync(long tripId, CancellationToken cancellationToken)
        {
            TripLocks.Add(tripId);
            return Task.CompletedTask;
        }
    }
}