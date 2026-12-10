using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Navigation;

/// <summary>UC-70 spec section 4: the offline sync endpoints over HTTP.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class OfflineSyncEndpointTests
{
    private const string BatchId = "6f1c2a38-0d5e-4a39-9b44-1b2f6a9e0c11";
    private const string OtherBatchId = "a7d2b6c1-2f1e-4f3a-8f10-3c5d8b9e1a22";

    [Fact]
    public async Task Submit_AppliesAMixedBatchAndReturnsPerRecordResults()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, 7);
        using var client = factory.CreateAuthenticatedClient(7, UserRole.Traveler);
        var session = await StartSessionAsync(client, seed.ItineraryId);

        using var response = await SyncAsync(client, session.SessionId, BatchId,
            Gps("g1", session.StartedAtUtc),
            Reach("r1", session.StartedAtUtc, seed.ItemIds[0]),
            Record("n1", "CheckIn", session.StartedAtUtc));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await ReadAsync(response);
        var root = json.RootElement;
        root.GetProperty("batchId").GetString().Should().Be(BatchId);
        root.GetProperty("status").GetString().Should().Be("Completed");
        var summary = root.GetProperty("summary");
        (summary.GetProperty("total").GetInt32(), summary.GetProperty("applied").GetInt32(),
            summary.GetProperty("replayed").GetInt32(), summary.GetProperty("conflicts").GetInt32(),
            summary.GetProperty("rejected").GetInt32()).Should().Be((3, 2, 0, 0, 1));
        var results = root.GetProperty("results");
        results.EnumerateArray().Select(r => r.GetProperty("index").GetInt32()).Should().Equal(0, 1, 2);
        results[2].GetProperty("outcome").GetString().Should().Be("Rejected");
        results[2].GetProperty("reasonCode").GetString().Should().Be("unsupported_record_type");
        root.GetProperty("session").GetProperty("state").GetString().Should().Be(TripSession.ExploringState);
        await factory.WithDbContextAsync(async db =>
        {
            (await db.TripLocationLogs.CountAsync(log => log.IsOfflineCaptured)).Should().Be(1);
            (await db.OfflineSyncItems.CountAsync()).Should().Be(3);
            return true;
        });
    }

    [Fact]
    public async Task Submit_TheSameBatchTwice_ReplaysEverything()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, 7);
        using var client = factory.CreateAuthenticatedClient(7, UserRole.Traveler);
        var session = await StartSessionAsync(client, seed.ItineraryId);
        var records = new[]
        {
            Gps("g1", session.StartedAtUtc),
            Reach("r1", session.StartedAtUtc, seed.ItemIds[0]),
        };

        (await SyncAsync(client, session.SessionId, BatchId, records)).Dispose();
        using var again = await SyncAsync(client, session.SessionId, BatchId, records);

        again.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await ReadAsync(again);
        json.RootElement.GetProperty("results").EnumerateArray()
            .Should().OnlyContain(r => r.GetProperty("outcome").GetString() == "Replayed");
        await factory.WithDbContextAsync(async db =>
        {
            (await db.OfflineSyncItems.CountAsync()).Should().Be(2);
            (await db.TripLocationLogs.CountAsync()).Should().Be(1);
            return true;
        });
    }

    [Fact]
    public async Task Submit_ABadLocalVersion_RejectsThatRecordButTheRequestIsStill200()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, 7);
        using var client = factory.CreateAuthenticatedClient(7, UserRole.Traveler);
        var session = await StartSessionAsync(client, seed.ItineraryId);

        using var response = await SyncAsync(client, session.SessionId, BatchId,
            Reach("bad", session.StartedAtUtc, seed.ItemIds[0], localVersion: 0),
            Gps("ok", session.StartedAtUtc));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await ReadAsync(response);
        json.RootElement.GetProperty("results")[0].GetProperty("reasonCode").GetString().Should().Be("incomplete_record");
        json.RootElement.GetProperty("results")[1].GetProperty("outcome").GetString().Should().Be("Applied");
    }

    [Fact]
    public async Task Submit_MoreRecordsThanTheLimit_Returns400WithTheDocumentedErrorCode()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, 7);
        using var client = factory.CreateAuthenticatedClient(7, UserRole.Traveler);
        var session = await StartSessionAsync(client, seed.ItineraryId);
        var records = Enumerable.Range(0, 501).Select(i => Gps($"g{i}", session.StartedAtUtc)).ToArray();

        await ExpectErrorAsync(
            await SyncAsync(client, session.SessionId, BatchId, records),
            HttpStatusCode.BadRequest,
            "offline_sync.batch_too_large");
    }

    [Fact]
    public async Task Submit_EmptyRecordsOrBadBatchId_Returns400()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, 7);
        using var client = factory.CreateAuthenticatedClient(7, UserRole.Traveler);
        var session = await StartSessionAsync(client, seed.ItineraryId);

        using var empty = await SyncAsync(client, session.SessionId, BatchId);
        using var emptyGuid = await SyncAsync(client, session.SessionId, Guid.Empty.ToString(), Gps("g1", session.StartedAtUtc));
        using var notAGuid = await client.PostAsJsonAsync(
            $"/api/v1/navigation-sessions/{session.SessionId}/offline-sync",
            new { batchId = "not-a-guid", deviceId = "d", records = new[] { Gps("g1", session.StartedAtUtc) } });

        empty.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        emptyGuid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        notAGuid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Submit_WithoutAToken_Returns401()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        using var response = await SyncAsync(client, 1, BatchId, Gps("g1", DateTimeOffset.UtcNow));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Submit_AnotherTravelersSession_Returns403_AndAnUnknownSession_Returns404()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, 7);
        using var owner = factory.CreateAuthenticatedClient(7, UserRole.Traveler);
        var session = await StartSessionAsync(owner, seed.ItineraryId);
        using var stranger = factory.CreateAuthenticatedClient(8, UserRole.Traveler);

        await ExpectErrorAsync(
            await SyncAsync(stranger, session.SessionId, BatchId, Gps("g1", session.StartedAtUtc)),
            HttpStatusCode.Forbidden, "navigation.access_denied");
        await ExpectErrorAsync(
            await SyncAsync(owner, 999_999, BatchId, Gps("g1", session.StartedAtUtc)),
            HttpStatusCode.NotFound, "navigation.session_not_found");
    }

    [Fact]
    public async Task Submit_ABatchIdUsedByAnotherTraveler_Returns409()
    {
        await using var factory = new TripMateApiFactory();
        var first = await SeedAsync(factory, 7);
        var second = await SeedAsync(factory, 8, createUsers: false);
        using var firstClient = factory.CreateAuthenticatedClient(7, UserRole.Traveler);
        using var secondClient = factory.CreateAuthenticatedClient(8, UserRole.Traveler);
        var firstSession = await StartSessionAsync(firstClient, first.ItineraryId);
        var secondSession = await StartSessionAsync(secondClient, second.ItineraryId);
        (await SyncAsync(firstClient, firstSession.SessionId, BatchId, Gps("g1", firstSession.StartedAtUtc))).Dispose();

        await ExpectErrorAsync(
            await SyncAsync(secondClient, secondSession.SessionId, BatchId, Gps("g2", secondSession.StartedAtUtc)),
            HttpStatusCode.Conflict, "offline_sync.batch_id_conflict");
    }

    [Fact]
    public async Task Conflicts_ListThenAcknowledgeWith204_IsIdempotentAndHidesAcknowledgedByDefault()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, 7);
        using var client = factory.CreateAuthenticatedClient(7, UserRole.Traveler);
        var session = await StartSessionAsync(client, seed.ItineraryId);
        var basePath = $"/api/v1/navigation-sessions/{session.SessionId}";
        (await client.PutAsync($"{basePath}/reached-items/{seed.ItemIds[0]}", content: null)).Dispose();
        using var sync = await SyncAsync(client, session.SessionId, BatchId,
            Skip("s1", session.StartedAtUtc, seed.ItemIds[0]));
        using var syncJson = await ReadAsync(sync);
        var conflict = syncJson.RootElement.GetProperty("results")[0];
        conflict.GetProperty("outcome").GetString().Should().Be("Conflict");
        var conflictId = conflict.GetProperty("conflict").GetProperty("conflictId").GetInt64();

        using var list = await client.GetAsync($"{basePath}/offline-sync/conflicts");
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        using var listJson = await ReadAsync(list);
        var entry = listJson.RootElement.EnumerateArray().Single();
        entry.GetProperty("conflictId").GetInt64().Should().Be(conflictId);
        entry.GetProperty("field").GetString().Should().Be("ItemStatus");
        entry.GetProperty("localValue").GetString().Should().Be("Skipped");
        entry.GetProperty("serverValue").GetString().Should().Be("Reached");

        using var ack = await client.PutAsync($"{basePath}/offline-sync/conflicts/{conflictId}/acknowledgement", content: null);
        using var ackAgain = await client.PutAsync($"{basePath}/offline-sync/conflicts/{conflictId}/acknowledgement", content: null);
        ack.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ack.Content.ReadAsStringAsync()).Should().BeEmpty();
        ackAgain.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var hidden = await client.GetAsync($"{basePath}/offline-sync/conflicts");
        using var hiddenJson = await ReadAsync(hidden);
        hiddenJson.RootElement.GetArrayLength().Should().Be(0);
        using var all = await client.GetAsync($"{basePath}/offline-sync/conflicts?includeAcknowledged=true");
        using var allJson = await ReadAsync(all);
        allJson.RootElement.GetArrayLength().Should().Be(1);
        allJson.RootElement[0].GetProperty("acknowledgedAtUtc").ValueKind.Should().NotBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Acknowledge_AnUnknownConflict_Returns404_AndAnotherTraveler_Returns403()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, 7);
        using var client = factory.CreateAuthenticatedClient(7, UserRole.Traveler);
        var session = await StartSessionAsync(client, seed.ItineraryId);
        var basePath = $"/api/v1/navigation-sessions/{session.SessionId}";
        using var stranger = factory.CreateAuthenticatedClient(8, UserRole.Traveler);

        await ExpectErrorAsync(
            await client.PutAsync($"{basePath}/offline-sync/conflicts/424242/acknowledgement", content: null),
            HttpStatusCode.NotFound, "offline_sync.conflict_not_found");
        await ExpectErrorAsync(
            await stranger.PutAsync($"{basePath}/offline-sync/conflicts/424242/acknowledgement", content: null),
            HttpStatusCode.Forbidden, "navigation.access_denied");
        await ExpectErrorAsync(
            await stranger.GetAsync($"{basePath}/offline-sync/conflicts"),
            HttpStatusCode.Forbidden, "navigation.access_denied");
    }

    // ---- helpers ------------------------------------------------------------------------------

    private sealed record StartedSession(long SessionId, DateTimeOffset StartedAtUtc);

    private static async Task<StartedSession> StartSessionAsync(HttpClient client, long itineraryId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/itineraries/{itineraryId}/navigation-sessions");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using var json = await ReadAsync(response);
        return new StartedSession(
            json.RootElement.GetProperty("sessionId").GetInt64(),
            json.RootElement.GetProperty("startedAtUtc").GetDateTimeOffset());
    }

    private static Task<HttpResponseMessage> SyncAsync(
        HttpClient client, long sessionId, string batchId, params object[] records) =>
        client.PostAsJsonAsync(
            $"/api/v1/navigation-sessions/{sessionId}/offline-sync",
            new { batchId, deviceId = "android-3f9c", records });

    private static object Gps(string id, DateTimeOffset at) =>
        new { clientRecordId = id, type = "GpsPoint", capturedAtUtc = at, localVersion = 1, latitude = 16.0544m, longitude = 108.2022m };

    private static object Reach(string id, DateTimeOffset at, long itemId, int localVersion = 1) =>
        new { clientRecordId = id, type = "ItemReached", capturedAtUtc = at, localVersion, itemId };

    private static object Skip(string id, DateTimeOffset at, long itemId) =>
        new { clientRecordId = id, type = "ItemSkipped", capturedAtUtc = at, localVersion = 1, itemId };

    private static object Record(string id, string type, DateTimeOffset at) =>
        new { clientRecordId = id, type, capturedAtUtc = at, localVersion = 1 };

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    private static async Task ExpectErrorAsync(HttpResponseMessage response, HttpStatusCode statusCode, string errorCode)
    {
        using (response)
        {
            response.StatusCode.Should().Be(statusCode);
            using var json = await ReadAsync(response);
            json.RootElement.GetProperty("errorCode").GetString().Should().Be(errorCode);
        }
    }

    private static async Task<(long ItineraryId, long[] ItemIds)> SeedAsync(
        TripMateApiFactory factory, long travelerId, bool createUsers = true) =>
        await factory.WithDbContextAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            if (createUsers)
            {
                db.Users.Add(Traveler(7, now));
                db.Users.Add(Traveler(8, now));
            }

            var category = PoiCategory.Create("Attraction " + travelerId, null);
            db.PoiCategories.Add(category);
            await db.SaveChangesAsync();
            var pois = new[] { "Marble Mountains", "Dragon Bridge", "My Khe Beach" }
                .Select((name, index) => PointOfInterest.Create(
                    category, name, 16.0m + (index * 0.01m), 108.2m + (index * 0.01m), travelerId, now))
                .ToArray();
            db.PointsOfInterest.AddRange(pois);
            await db.SaveChangesAsync();
            var itinerary = Itinerary.CreateManual(travelerId, "Offline sync", Itinerary.ActiveStatus, now);
            for (var index = 0; index < pois.Length; index++)
            {
                itinerary.AddItem(ItineraryItem.CreateVisit(
                    index + 1, pois[index].Id, now.AddHours(index + 1), now.AddHours(index + 2), index == 0, 0m, "Planned"));
            }

            db.Itineraries.Add(itinerary);
            await db.SaveChangesAsync();
            return (itinerary.Id, itinerary.Items.OrderBy(item => item.SequenceNo).Select(item => item.Id).ToArray());
        });

    private static User Traveler(long id, DateTimeOffset now) => new()
    {
        Id = id,
        Email = $"offline-sync-endpoint-{id}@example.com",
        FullName = "Offline Sync Endpoint",
        Role = UserRole.Traveler,
        Status = AccountStatus.Active,
        CreatedAtUtc = now,
        UpdatedAtUtc = now,
    };
}