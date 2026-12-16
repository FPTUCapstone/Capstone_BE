using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Trips;

[Collection(nameof(TripMateApiFactory))]
public sealed class TripsEndpointTests
{
    private sealed class Clock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Every leg takes ten minutes. SQL hosts would otherwise call Mapbox.</summary>
    private sealed class CountingRouting : IRouteDurationProvider
    {
        private int _calls;

        public int Calls => _calls;

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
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

    private static TripMateApiFactory Factory(
        bool enabled = true,
        string? connectionString = null,
        CountingRouting? routing = null) => new(
        sqlServerConnectionString: connectionString,
        dateTimeProviderFactory: _ => new Clock(),
        configureTestServices: services =>
        {
            services.RemoveAll<IRouteDurationProvider>();
            services.AddSingleton<IRouteDurationProvider>(routing ?? new CountingRouting());
        },
        configurationOverrides: new Dictionary<string, string?> { ["Trips:Enabled"] = enabled ? "true" : "false" });

    private static async Task SeedPlacesAsync(TripMateApiFactory factory, int count = 8)
    {
        await factory.WithDbContextAsync(async dbContext =>
        {
            AddPlaces(dbContext.PointsOfInterest, count, userId: 1);
            await dbContext.SaveChangesAsync();
            return true;
        });
    }

    private static void AddPlaces(DbSet<PointOfInterest> places, int count, long userId)
    {
        var now = new Clock().UtcNow;
        var category = PoiCategory.Create("Culture", null);
        for (var index = 0; index < count; index++)
        {
            var poi = PointOfInterest.Create(
                category, $"Trip place {index}", 16.0471m + (index * 0.001m), 108.2068m, userId, now,
                averageVisitDurationMinutes: 60);
            poi.ConfigurePlanningMetadata(0m, "https://example.com/trip", now);
            for (byte day = 0; day <= 6; day++)
            {
                poi.AddOpeningHour(PoiOpeningHour.Create(day, new TimeOnly(6, 0), new TimeOnly(23, 0), false));
            }

            places.Add(poi);
        }
    }

    private static object Body() => new
    {
        startDate = "2026-12-21",
        days = new object[] { new { }, new { startTime = "09:00", endTime = "18:00" } },
        timeZoneId = "Asia/Ho_Chi_Minh",
        startLatitude = 16.0544m,
        startLongitude = 108.2022m,
        explorationLatitude = 16.0471m,
        explorationLongitude = 108.2068m,
        searchRadiusKm = 10m,
        transportMode = "Motorbike",
        restPreference = "None",
    };

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, Guid? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/trips")
        {
            Content = JsonContent.Create(Body()),
        };
        if (key is { } value)
        {
            request.Headers.Add("Idempotency-Key", value.ToString());
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    [Fact]
    public async Task Post_WhenFlagOff_Returns404_AndSavesNothing()
    {
        using var factory = Factory(enabled: false);
        await SeedPlacesAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await PostAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await factory.WithDbContextAsync(db => db.Trips.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task Post_WhenFlagOn_Returns201WithDays_AndTheTripCanBeRead()
    {
        using var factory = Factory();
        await SeedPlacesAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await PostAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        using var created = await ReadAsync(response);
        var days = created.RootElement.GetProperty("days").EnumerateArray().ToArray();
        days.Should().HaveCount(2);
        // Default hours 08:00 to 20:00 local, then the hours that were sent.
        days[0].GetProperty("validFrom").GetDateTimeOffset().Should()
            .Be(new DateTimeOffset(2026, 12, 21, 1, 0, 0, TimeSpan.Zero));
        days[1].GetProperty("validFrom").GetDateTimeOffset().Should()
            .Be(new DateTimeOffset(2026, 12, 22, 2, 0, 0, TimeSpan.Zero));
        using var read = await client.GetAsync($"/api/v1/trips/{created.RootElement.GetProperty("tripId").GetInt64()}");
        read.StatusCode.Should().Be(HttpStatusCode.OK);

        using var detail = JsonDocument.Parse(await client.GetStringAsync(
            $"/api/v1/itineraries/{days[1].GetProperty("itineraryId").GetInt64()}"));
        detail.RootElement.GetProperty("dayNo").GetInt32().Should().Be(2);
        detail.RootElement.GetProperty("dayCount").GetInt32().Should().Be(2);
        using var list = JsonDocument.Parse(await client.GetStringAsync("/api/v1/itineraries?groupTrips=true"));
        list.RootElement.GetProperty("totalCount").GetInt32().Should().Be(1);
        list.RootElement.GetProperty("items")[0].GetProperty("tripId").GetInt64()
            .Should().Be(created.RootElement.GetProperty("tripId").GetInt64());
    }

    [Fact]
    public async Task Post_WithoutIdempotencyKey_Returns400()
    {
        using var factory = Factory();
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await PostAsync(client, null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Post_Unauthenticated_Returns401()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Get_FailedTrip_Returns404_AndTheFailureNamesTheDay()
    {
        using var factory = Factory();
        await SeedPlacesAsync(factory, count: 1);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await PostAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        using var problem = await ReadAsync(response);
        problem.RootElement.GetProperty("dayNo").GetInt32().Should().Be(2);
        var tripId = await factory.WithDbContextAsync(db => db.Trips.Select(trip => trip.Id).SingleAsync());
        using var read = await client.GetAsync($"/api/v1/trips/{tripId}");
        read.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task OpenApi_DescribesBothTripEndpoints()
    {
        using var factory = new TripMateApiFactory(environmentName: "Development");
        using var client = factory.CreateClient();

        var document = await client.GetStringAsync("/swagger/v1/swagger.json");

        using var json = JsonDocument.Parse(document);
        var paths = json.RootElement.GetProperty("paths");
        paths.GetProperty("/api/v1/trips").TryGetProperty("post", out _).Should().BeTrue();
        paths.GetProperty("/api/v1/trips/{tripId}").TryGetProperty("get", out _).Should().BeTrue();
    }

    private static async Task<long> SeedSqlAsync(SqlServerTestDatabase database, int places = 8)
    {
        await using var context = database.CreateDbContext();
        var now = new Clock().UtcNow;
        var user = new User
        {
            Email = $"trip-{Guid.NewGuid():N}@example.com",
            FullName = "Trip SQL Traveler",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        AddPlaces(context.PointsOfInterest, places, user.Id);
        await context.SaveChangesAsync();
        return user.Id;
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Create_TwoConcurrentRequestsSameKey_MakeOneTripAndOneSetOfDays()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var userId = await SeedSqlAsync(database);
        var routing = new CountingRouting();
        using var factory = Factory(connectionString: database.ConnectionString, routing: routing);
        using var client = factory.CreateAuthenticatedClient(userId, UserRole.Traveler);
        var key = Guid.NewGuid();

        var responses = await Task.WhenAll(PostAsync(client, key), PostAsync(client, key));

        responses.Select(response => response.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.Created);
        await using var reader = database.CreateDbContext();
        (await reader.Trips.CountAsync()).Should().Be(1);
        (await reader.SchedulingRequests.CountAsync()).Should().Be(2);
        (await reader.Itineraries.CountAsync()).Should().Be(2);
        routing.Calls.Should().Be(2);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Create_SaveFailsOnDay2_SavesNoDay()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var userId = await SeedSqlAsync(database);
        var key = Guid.NewGuid();
        var now = new Clock().UtcNow;
        await using (var context = database.CreateDbContext())
        {
            // Takes the operation key of day 2, so inserting day 2 breaks the unique index of the requests.
            context.SchedulingRequests.Add(SchedulingRequest.Create(
                userId,
                TripMate.Application.Features.Trips.Create.CreateTripCommandHandler.DayKey(key, 2),
                new string('c', 64), now.AddDays(1), "Asia/Ho_Chi_Minh", 16.05m, 108.2m, 16.05m, 108.2m,
                null, true, 480, TransportMode.Motorbike, 10m, null, "[]", RestPreference.None, now));
            await context.SaveChangesAsync();
        }

        var routing = new CountingRouting();
        using var factory = Factory(connectionString: database.ConnectionString, routing: routing);
        using var client = factory.CreateAuthenticatedClient(userId, UserRole.Traveler);

        using var response = await PostAsync(client, key);

        response.StatusCode.Should().NotBe(HttpStatusCode.Created);
        routing.Calls.Should().Be(2, "both days were planned before the save failed");
        await using var reader = database.CreateDbContext();
        (await reader.SchedulingRequests.CountAsync()).Should().Be(1);
        (await reader.Itineraries.CountAsync()).Should().Be(0);
        (await reader.Trips.SingleAsync()).Status.Should().Be(TripStatus.Processing);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Create_WithLodgingAndChosenPlaces_ReadsBackGroupsAndKeepsTheReturnAfterAnEdit()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var userId = await SeedSqlAsync(database);
        long lodgingId;
        long[] chosenIds;
        await using (var context = database.CreateDbContext())
        {
            var now = new Clock().UtcNow;
            var lodging = PointOfInterest.Create(
                PoiCategory.Create("Hotel", null), "Trip hotel", 16.0600m, 108.2100m, userId, now,
                averageVisitDurationMinutes: 60);
            lodging.ConfigurePlanningMetadata(0m, "https://example.com/trip", now);
            context.PointsOfInterest.Add(lodging);
            await context.SaveChangesAsync();
            lodgingId = lodging.Id;
            chosenIds = await context.PointsOfInterest
                .Where(poi => poi.Name == "Trip place 0" || poi.Name == "Trip place 7")
                .Select(poi => poi.Id)
                .ToArrayAsync();
        }

        using var factory = Factory(connectionString: database.ConnectionString);
        using var client = factory.CreateAuthenticatedClient(userId, UserRole.Traveler);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/trips")
        {
            Content = JsonContent.Create(new
            {
                title = "Da Nang",
                startDate = "2026-12-21",
                days = new object[] { new { }, new { } },
                timeZoneId = "Asia/Ho_Chi_Minh",
                startLatitude = 16.0544m,
                startLongitude = 108.2022m,
                startLocationName = "Station",
                explorationLatitude = 16.0471m,
                explorationLongitude = 108.2068m,
                searchRadiusKm = 10m,
                transportMode = "Motorbike",
                restPreference = "Auto",
                lodgingPoiId = lodgingId,
                budgetVnd = 1_000_000m,
                mandatoryPoiIds = chosenIds,
                lunchBreak = true,
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        using var created = await ReadAsync(response);
        var tripId = created.RootElement.GetProperty("tripId").GetInt64();
        created.RootElement.GetProperty("lodging").GetProperty("poiId").GetInt64().Should().Be(lodgingId);
        created.RootElement.GetProperty("unplacedPlaces").GetArrayLength().Should().Be(0);
        var days = created.RootElement.GetProperty("days").EnumerateArray().ToArray();
        var first = await DetailAsync(client, days[0].GetProperty("itineraryId").GetInt64());
        var last = await DetailAsync(client, days[1].GetProperty("itineraryId").GetInt64());
        Latitude(first, "startLocation").Should().Be(16.0544m);
        Latitude(first, "endLocation").Should().Be(16.0600m);
        Latitude(last, "startLocation").Should().Be(16.0600m);
        Latitude(last, "endLocation").Should().Be(16.0544m);

        using var grouped = JsonDocument.Parse(await client.GetStringAsync("/api/v1/itineraries?groupTrips=true"));
        grouped.RootElement.GetProperty("totalCount").GetInt32().Should().Be(1);
        using var flat = JsonDocument.Parse(await client.GetStringAsync("/api/v1/itineraries"));
        flat.RootElement.GetProperty("totalCount").GetInt32().Should().Be(2);

        var stops = last.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("poiId").ValueKind == JsonValueKind.Number)
            .Select(item => item.GetProperty("poiId").GetInt64())
            .Reverse()
            .ToArray();
        using var adjust = new HttpRequestMessage(
            HttpMethod.Put, $"/api/v1/itineraries/{days[1].GetProperty("itineraryId").GetInt64()}/items")
        {
            Content = JsonContent.Create(new { orderedVisitPoiIds = stops }),
        };
        adjust.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        using var adjusted = await client.SendAsync(adjust);

        adjusted.StatusCode.Should().Be(HttpStatusCode.OK, await adjusted.Content.ReadAsStringAsync());
        using var version = await ReadAsync(adjusted);
        Latitude(version.RootElement, "endLocation").Should().Be(16.0544m);
        version.RootElement.GetProperty("dayNo").GetInt32().Should().Be(2);
        version.RootElement.GetProperty("tripId").GetInt64().Should().Be(tripId);
        using var reread = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/trips/{tripId}"));
        reread.RootElement.GetProperty("days")[1].GetProperty("itineraryId").GetInt64()
            .Should().Be(version.RootElement.GetProperty("itineraryId").GetInt64());

        var newestId = version.RootElement.GetProperty("itineraryId").GetInt64();
        using var accepted = await client.PostAsync($"/api/v1/itineraries/{newestId}/accept", null);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        var afterAccept = await DetailAsync(client, newestId);
        Latitude(afterAccept, "endLocation").Should().Be(16.0544m);
        afterAccept.GetProperty("tripId").GetInt64().Should().Be(tripId);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Regenerate_OnTheLastDayFromALodging_KeepsTheReturnToTheTripStart()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        // One category, so a day takes one suggestion: without chosen places there is always another one to offer.
        var userId = await SeedSqlAsync(database, places: 32);
        long lodgingId;
        await using (var context = database.CreateDbContext())
        {
            var now = new Clock().UtcNow;
            var lodging = PointOfInterest.Create(
                PoiCategory.Create("Hotel", null), "Trip hotel", 16.0600m, 108.2100m, userId, now,
                averageVisitDurationMinutes: 60);
            lodging.ConfigurePlanningMetadata(0m, "https://example.com/trip", now);
            context.PointsOfInterest.Add(lodging);
            await context.SaveChangesAsync();
            lodgingId = lodging.Id;
        }

        using var factory = Factory(connectionString: database.ConnectionString);
        using var client = factory.CreateAuthenticatedClient(userId, UserRole.Traveler);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/trips")
        {
            Content = JsonContent.Create(new
            {
                startDate = "2026-12-21",
                days = new object[] { new { }, new { } },
                timeZoneId = "Asia/Ho_Chi_Minh",
                startLatitude = 16.0544m,
                startLongitude = 108.2022m,
                explorationLatitude = 16.0471m,
                explorationLongitude = 108.2068m,
                searchRadiusKm = 10m,
                transportMode = "Motorbike",
                restPreference = "None",
                lodgingPoiId = lodgingId,
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        using var created = await ReadAsync(response);
        var lastDayId = created.RootElement.GetProperty("days")[1].GetProperty("itineraryId").GetInt64();
        using var regenerate = new HttpRequestMessage(
            HttpMethod.Post, $"/api/v1/itineraries/{lastDayId}/regenerate");
        regenerate.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        using var regenerated = await client.SendAsync(regenerate);

        regenerated.StatusCode.Should().Be(HttpStatusCode.OK, await regenerated.Content.ReadAsStringAsync());
        using var version = await ReadAsync(regenerated);
        Latitude(version.RootElement, "startLocation").Should().Be(16.0600m);
        Latitude(version.RootElement, "endLocation").Should().Be(16.0544m);
        version.RootElement.GetProperty("tripId").GetInt64()
            .Should().Be(created.RootElement.GetProperty("tripId").GetInt64());
        version.RootElement.GetProperty("dayNo").GetInt32().Should().Be(2);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Adjust_TwoDaysAddingTheSamePlaceAtOnce_OnlyOneSucceeds()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var userId = await SeedSqlAsync(database);
        using var factory = Factory(connectionString: database.ConnectionString);
        using var client = factory.CreateAuthenticatedClient(userId, UserRole.Traveler);
        var days = await CreateDaysAsync(client);
        await using var reader = database.CreateDbContext();
        var used = days.SelectMany(day => day.PoiIds).ToHashSet();
        var free = (await reader.PointsOfInterest.Select(poi => poi.Id).ToListAsync())
            .First(id => !used.Contains(id));

        var responses = await Task.WhenAll(
            days.Select(day => AdjustAsync(client, day.ItineraryId, [.. day.PoiIds, free])));

        responses.Select(response => response.StatusCode).Should()
            .BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity]);
        using var rejected = await ReadAsync(
            responses.Single(response => response.StatusCode == HttpStatusCode.UnprocessableEntity));
        rejected.RootElement.GetProperty("errorCode").GetString().Should().Be("trip.place_used_on_another_day");
        rejected.RootElement.GetProperty("poiId").GetInt64().Should().Be(free);
        rejected.RootElement.GetProperty("dayNo").GetInt32().Should().BeOneOf(1, 2);
        var versions = await reader.Itineraries.AsNoTracking().Include(item => item.Items).ToListAsync();
        versions
            .GroupBy(version => version.SchedulingRequestId)
            .SelectMany(day => day.OrderByDescending(version => version.Version).First().Items)
            .Count(item => item.PointOfInterestId == free)
            .Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Accept_FromTwoDaysAtOnce_ActivatesEveryDayWithoutDeadlock()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var userId = await SeedSqlAsync(database);
        using var factory = Factory(connectionString: database.ConnectionString);
        using var client = factory.CreateAuthenticatedClient(userId, UserRole.Traveler);
        var days = await CreateDaysAsync(client);

        var responses = await Task.WhenAll(
            days.Select(day => client.PostAsync($"/api/v1/itineraries/{day.ItineraryId}/accept", null)));

        responses.Select(response => response.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK);
        await using var reader = database.CreateDbContext();
        (await reader.Itineraries.Select(item => item.Status).ToListAsync())
            .Should().HaveCount(2).And.AllBe(Itinerary.ActiveStatus);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Group_OnOneDayOfATrip_LetsMembersReadEveryDay_UntilTheyLeave()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var ownerId = await SeedSqlAsync(database);
        var (friendId, outsiderId) = await SeedFriendAndOutsiderAsync(database, ownerId);
        using var factory = Factory(connectionString: database.ConnectionString);
        using var owner = factory.CreateAuthenticatedClient(ownerId, UserRole.Traveler);
        using var member = factory.CreateAuthenticatedClient(friendId, UserRole.Traveler);
        using var outsider = factory.CreateAuthenticatedClient(outsiderId, UserRole.Traveler);
        var days = await CreateDaysAsync(owner);
        var tripId = (await DetailAsync(owner, days[0].ItineraryId)).GetProperty("tripId").GetInt64();

        using var created = await CreateGroupAsync(owner, days[0].ItineraryId, friendId);
        using var second = await CreateGroupAsync(owner, days[1].ItineraryId, friendId);

        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        using var group = await ReadAsync(created);
        group.RootElement.GetProperty("tripId").GetInt64().Should().Be(tripId);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var conflict = await ReadAsync(second);
        conflict.RootElement.GetProperty("errorCode").GetString().Should().Be("travel_group.trip_already_grouped");

        foreach (var day in days)
        {
            var detail = await DetailAsync(member, day.ItineraryId);
            detail.GetProperty("canManage").GetBoolean().Should().BeFalse();
            using var denied = await outsider.GetAsync($"/api/v1/itineraries/{day.ItineraryId}");
            denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        using var trip = JsonDocument.Parse(await member.GetStringAsync($"/api/v1/trips/{tripId}"));
        trip.RootElement.GetProperty("isOwner").GetBoolean().Should().BeFalse();
        trip.RootElement.GetProperty("days").GetArrayLength().Should().Be(2);
        using var outsiderTrip = await outsider.GetAsync($"/api/v1/trips/{tripId}");
        outsiderTrip.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var list = JsonDocument.Parse(await member.GetStringAsync("/api/v1/itineraries?groupTrips=true"));
        list.RootElement.GetProperty("totalCount").GetInt32().Should().Be(1);
        using var edit = await AdjustAsync(member, days[1].ItineraryId, days[1].PoiIds);
        edit.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var accept = await member.PostAsync($"/api/v1/itineraries/{days[1].ItineraryId}/accept", null);
        accept.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var leave = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/travel-groups/{group.RootElement.GetProperty("groupId").GetInt64()}/leave");
        leave.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var left = await member.SendAsync(leave);

        left.StatusCode.Should().Be(HttpStatusCode.OK, await left.Content.ReadAsStringAsync());
        using var afterDay = await member.GetAsync($"/api/v1/itineraries/{days[1].ItineraryId}");
        afterDay.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var afterTrip = await member.GetAsync($"/api/v1/trips/{tripId}");
        afterTrip.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static async Task<(long FriendId, long OutsiderId)> SeedFriendAndOutsiderAsync(
        SqlServerTestDatabase database,
        long ownerId)
    {
        await using var context = database.CreateDbContext();
        var now = new Clock().UtcNow;
        var users = new[] { "friend", "outsider" }
            .Select(name => new User
            {
                Email = $"{name}-{Guid.NewGuid():N}@example.com",
                FullName = name,
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            })
            .ToArray();
        context.Users.AddRange(users);
        await context.SaveChangesAsync();
        var friendship = new Friendship(ownerId, users[0].Id, now);
        friendship.Apply(users[0].Id, Friendship.Accept);
        context.Friendships.Add(friendship);
        await context.SaveChangesAsync();
        return (users[0].Id, users[1].Id);
    }

    private static async Task<HttpResponseMessage> CreateGroupAsync(HttpClient client, long itineraryId, long friendId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/travel-groups")
        {
            Content = JsonContent.Create(new { itineraryId, groupName = "Nhóm chuyến", memberUserIds = new[] { friendId } }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    /// <summary>Creates the two-day trip and returns each day with the places it visits.</summary>
    private static async Task<(long ItineraryId, long[] PoiIds)[]> CreateDaysAsync(HttpClient client)
    {
        using var response = await PostAsync(client, Guid.NewGuid());
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        using var created = await ReadAsync(response);
        var days = new List<(long, long[])>();
        foreach (var day in created.RootElement.GetProperty("days").EnumerateArray())
        {
            var itineraryId = day.GetProperty("itineraryId").GetInt64();
            var detail = await DetailAsync(client, itineraryId);
            days.Add((itineraryId, detail.GetProperty("items").EnumerateArray()
                .Where(item => item.GetProperty("poiId").ValueKind == JsonValueKind.Number)
                .Select(item => item.GetProperty("poiId").GetInt64())
                .ToArray()));
        }

        return [.. days];
    }

    private static async Task<HttpResponseMessage> AdjustAsync(HttpClient client, long itineraryId, long[] poiIds)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/itineraries/{itineraryId}/items")
        {
            Content = JsonContent.Create(new { orderedVisitPoiIds = poiIds }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> DetailAsync(HttpClient client, long itineraryId)
    {
        using var document = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/itineraries/{itineraryId}"));
        return document.RootElement.Clone();
    }

    private static decimal Latitude(JsonElement detail, string place) =>
        detail.GetProperty(place).GetProperty("latitude").GetDecimal();
}