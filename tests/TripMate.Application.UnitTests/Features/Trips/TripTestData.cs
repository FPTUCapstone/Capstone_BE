using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Trips.Create;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Trips;

internal static class TripTestData
{
    /// <summary>A Monday; "now" of the tests is the day before.</summary>
    public static readonly DateOnly StartDate = new(2026, 12, 21);

    public static readonly DateTimeOffset Now = new(2026, 12, 20, 1, 0, 0, TimeSpan.Zero);

    public static CreateTripCommand Command(int days = 2) => new(
        TravelerUserId: 5,
        IdempotencyKey: Guid.NewGuid(),
        Title: null,
        StartDate: StartDate,
        Days: Enumerable.Range(0, days).Select(_ => new TripDayHours()).ToArray(),
        TimeZoneId: "Asia/Ho_Chi_Minh",
        StartLatitude: 16.05m,
        StartLongitude: 108.20m,
        StartLocationName: "Khách sạn đầu",
        ExplorationLatitude: 16.05m,
        ExplorationLongitude: 108.20m,
        SearchRadiusKm: 30m,
        EndPoiId: null,
        LodgingPoiId: null,
        TransportMode: TransportMode.Motorbike,
        BudgetVnd: null,
        MandatoryPoiIds: [],
        RestPreference: RestPreference.None);

    /// <param name="openDays">.NET weekday numbers (0 = Sunday); null means every day.</param>
    public static async Task<PointOfInterest> SeedPoiAsync(
        TestDbContext dbContext,
        string name,
        decimal latitude = 16.05m,
        decimal longitude = 108.21m,
        string category = "Culture",
        decimal? cost = 0m,
        int visitMinutes = 60,
        byte[]? openDays = null,
        string? address = null)
    {
        var poiCategory = await dbContext.PoiCategories.FirstOrDefaultAsync(item => item.Name == category)
            ?? PoiCategory.Create(category, null);
        var poi = PointOfInterest.Create(
            poiCategory,
            name,
            latitude,
            longitude,
            1,
            Now,
            address: address,
            averageVisitDurationMinutes: visitMinutes);
        poi.ConfigurePlanningMetadata(cost, "https://example.com/poi", Now);
        foreach (var day in openDays ?? [0, 1, 2, 3, 4, 5, 6])
        {
            poi.AddOpeningHour(PoiOpeningHour.Create(day, new TimeOnly(6, 0), new TimeOnly(23, 0), false));
        }

        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        return poi;
    }

    /// <summary>Every leg takes ten minutes; records how many points each routing call had.</summary>
    public sealed class RecordingRouting : IRouteDurationProvider
    {
        public List<int> PointCounts { get; } = [];

        public int Elements => PointCounts.Sum(count => count * count);

        public Exception? Failure { get; set; }

        public Action? OnCall { get; set; }

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            if (Failure is not null)
            {
                return Task.FromException<RouteDurationMatrix>(Failure);
            }

            PointCounts.Add(points.Count);
            OnCall?.Invoke();
            var minutes = new int[points.Count, points.Count];
            for (var row = 0; row < points.Count; row++)
            {
                for (var column = 0; column < points.Count; column++)
                {
                    minutes[row, column] = row == column ? 0 : 10;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(minutes));
        }
    }
}