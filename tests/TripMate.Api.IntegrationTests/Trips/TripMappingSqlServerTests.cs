using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Trips;

[Collection(nameof(TripMateApiFactory))]
public sealed class TripMappingSqlServerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 1, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Trip_WithTwoDayRequests_RoundTrips()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await database.ExecuteScalarAsync<long>($"""
            INSERT dbo.Users(role, email, full_name)
            VALUES ('Traveler', N'trip-{Guid.NewGuid():N}@example.com', N'Trip Traveler');
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);
        var owner = Guid.NewGuid();
        var key = Guid.NewGuid();

        await using (var context = database.CreateDbContext())
        {
            var trip = Trip.Reserve(
                travelerId, key, new string('a', 64), "Đà Nẵng", new DateOnly(2026, 12, 21), 2,
                "Asia/Ho_Chi_Minh", null, 900_000m, [7L, 9L], owner, Now.AddMinutes(1), Now);
            context.Trips.Add(trip);
            await context.SaveChangesAsync();

            for (var dayNo = 1; dayNo <= 2; dayNo++)
            {
                var request = SchedulingRequest.Create(
                    travelerId, Guid.NewGuid(), new string('b', 64), Now.AddDays(dayNo), "Asia/Ho_Chi_Minh",
                    16.05m, 108.22m, 16.05m, 108.22m, null, true, 720, TransportMode.Motorbike, 10m, null,
                    "[]", RestPreference.Auto, Now);
                request.AssignToTripDay(trip, dayNo);
                request.ClaimGeneration(owner, Now.AddMinutes(1), Now);
                request.CompleteGeneration(owner, Now.AddSeconds(5));
                context.SchedulingRequests.Add(request);
            }

            trip.Complete(owner, Now.AddSeconds(10));
            await context.SaveChangesAsync();
        }

        await using var reader = database.CreateDbContext();
        var saved = await reader.Trips.AsNoTracking().SingleAsync(trip => trip.IdempotencyKey == key);
        var days = await reader.SchedulingRequests.AsNoTracking()
            .Where(request => request.TripId == saved.Id)
            .OrderBy(request => request.DayNo)
            .ToListAsync();

        saved.TravelerUserId.Should().Be(travelerId);
        saved.Title.Should().Be("Đà Nẵng");
        saved.StartDate.Should().Be(new DateOnly(2026, 12, 21));
        saved.DayCount.Should().Be(2);
        saved.TimeZoneId.Should().Be("Asia/Ho_Chi_Minh");
        saved.LodgingPoiId.Should().BeNull();
        saved.BudgetVnd.Should().Be(900_000m);
        saved.MandatoryPoiIdsJson.Should().Be("[7,9]");
        saved.RequestHash.Should().Be(new string('a', 64));
        saved.Status.Should().Be(TripStatus.Completed);
        saved.GenerationOwnerId.Should().BeNull();
        saved.GenerationLeaseExpiresAtUtc.Should().BeNull();
        saved.GenerationAttempt.Should().Be(1);
        saved.CreatedAtUtc.Should().Be(Now);
        saved.CompletedAtUtc.Should().Be(Now.AddSeconds(10));
        days.Select(day => day.DayNo).Should().Equal(1, 2);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Trip_WhileProcessing_SatisfiesTheReservationConstraint()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await database.ExecuteScalarAsync<long>($"""
            INSERT dbo.Users(role, email, full_name)
            VALUES ('Traveler', N'trip-{Guid.NewGuid():N}@example.com', N'Trip Traveler');
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);
        var owner = Guid.NewGuid();
        await using var context = database.CreateDbContext();
        var trip = Trip.Reserve(
            travelerId, Guid.NewGuid(), new string('a', 64), null, new DateOnly(2026, 12, 21), 4,
            "Asia/Ho_Chi_Minh", null, null, [], owner, Now.AddMinutes(1), Now);
        context.Trips.Add(trip);
        await context.SaveChangesAsync();

        trip.Abandon(owner, Now.AddSeconds(5));
        await context.SaveChangesAsync();
        trip.Claim(Guid.NewGuid(), Now.AddMinutes(2), Now.AddSeconds(5));
        var save = () => context.SaveChangesAsync();

        await save.Should().NotThrowAsync();
    }
}