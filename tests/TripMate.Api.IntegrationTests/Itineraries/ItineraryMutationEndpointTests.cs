using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Itineraries;

[Collection(nameof(TripMateApiFactory))]
public sealed class ItineraryMutationEndpointTests
{
    [Fact]
    public async Task Accept_AcquiresTheSharedItineraryMutationLock()
    {
        var mutationLock = new RecordingItineraryMutationLock();
        await using var factory = new TripMateApiFactory(
            configureTestServices: services =>
            {
                services.RemoveAll<IItineraryMutationLock>();
                services.AddSingleton<IItineraryMutationLock>(mutationLock);
            });
        var itineraryId = await SeedManualItineraryAsync(factory, Itinerary.DraftStatus);
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);

        var response = await client.PostAsync(
            $"/api/v1/itineraries/{itineraryId}/accept",
            content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        mutationLock.AcquiredResources.Should().Equal(itineraryId);
    }

    [Fact]
    public async Task Accept_OwnerDraftTransitionsToActive()
    {
        await using var factory = new TripMateApiFactory();
        var itineraryId = await SeedManualItineraryAsync(factory, Itinerary.DraftStatus);
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);

        var response = await client.PostAsync(
            $"/api/v1/itineraries/{itineraryId}/accept",
            content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await factory.WithDbContextAsync(context =>
            context.Itineraries.SingleAsync(item => item.Id == itineraryId)))
            .Status.Should().Be(Itinerary.ActiveStatus);
    }

    [Fact]
    public async Task Accept_GroupMemberIsReadOnly()
    {
        await using var factory = new TripMateApiFactory();
        var itineraryId = await SeedGroupMembershipAsync(factory);
        using var client = factory.CreateAuthenticatedClient(2, UserRole.Traveler);

        var response = await client.PostAsync(
            $"/api/v1/itineraries/{itineraryId}/accept",
            content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task RegenerateWithoutOrWithMalformedKeyReturnsBadRequest()
    {
        await using var factory = new TripMateApiFactory();
        var itineraryId = await SeedManualItineraryAsync(factory, Itinerary.ActiveStatus);
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);

        var missing = await client.PostAsync(
            $"/api/v1/itineraries/{itineraryId}/regenerate",
            content: null);
        client.DefaultRequestHeaders.Add("Idempotency-Key", "not-a-guid");
        var malformed = await client.PostAsync(
            $"/api/v1/itineraries/{itineraryId}/regenerate",
            content: null);

        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        malformed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AdjustItemsWithoutVisitIdsReturnsBadRequestInsteadOfServerError()
    {
        await using var factory = new TripMateApiFactory();
        var itineraryId = await SeedManualItineraryAsync(factory, Itinerary.ActiveStatus);
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);

        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var missing = await client.PutAsJsonAsync(
            $"/api/v1/itineraries/{itineraryId}/items",
            new { });

        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var nullValue = await client.PutAsJsonAsync(
            $"/api/v1/itineraries/{itineraryId}/items",
            new { orderedVisitPoiIds = (long[]?)null });

        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        nullValue.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AdjustRequiringCurrentVersion_RejectsStaleStopsWithoutChangingTheTrip()
    {
        await using var factory = new TripMateApiFactory();
        var staleId = await factory.WithDbContextAsync(async context =>
        {
            await SeedUsersAsync(context);
            var now = DateTimeOffset.UtcNow;
            var start = now.AddDays(7);
            var request = SchedulingRequest.Create(
                1, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), start, "Asia/Ho_Chi_Minh",
                16.0471m, 108.2068m, 16.0471m, 108.2068m, null, true, 480, TransportMode.Motorbike,
                10m, 800_000m, "[]", RestPreference.None, now);
            context.SchedulingRequests.Add(request);
            await context.SaveChangesAsync();
            var stale = Itinerary.CreateCspGenerated(request, "Original", start, start.AddHours(4));
            var current = Itinerary.CreateCspGenerated(request, "Concurrent edit", start, start.AddHours(4), version: 2);
            context.Itineraries.AddRange(stale, current);
            await context.SaveChangesAsync();
            return stale.Id;
        });
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.PutAsJsonAsync($"/api/v1/itineraries/{staleId}/items",
            new { stops = new[] { new { poiId = 1 } }, requireCurrentVersion = true });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("The itinerary has changed");
        (await factory.WithDbContextAsync(context => context.Itineraries.CountAsync())).Should().Be(2);
        (await factory.WithDbContextAsync(context => context.ItineraryVersionOperations.CountAsync())).Should().Be(0);
    }

    [Theory]
    [InlineData(Itinerary.CompletedStatus)]
    [InlineData(Itinerary.CancelledStatus)]
    public async Task AdjustItems_OnAFinishedItinerary_ReturnsConflictInsteadOfMutatingIt(string finishedStatus)
    {
        // TM-58 finding P1-TM58-1: IsInProgressAsync alone only catches a trip currently being
        // navigated — a trip that already finished (RouteFinished -> Completed) or was cancelled
        // is no longer "in progress" but must still be immutable.
        await using var factory = new TripMateApiFactory();
        var itineraryId = await factory.WithDbContextAsync(async context =>
        {
            await SeedUsersAsync(context);
            var now = DateTimeOffset.UtcNow;
            var start = now.AddDays(-7);
            var request = SchedulingRequest.Create(
                1, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), start, "Asia/Ho_Chi_Minh",
                16.0471m, 108.2068m, 16.0471m, 108.2068m, null, true, 480, TransportMode.Motorbike,
                10m, 800_000m, "[]", RestPreference.None, now);
            context.SchedulingRequests.Add(request);
            await context.SaveChangesAsync();
            var itinerary = Itinerary.CreateCspGenerated(request, "Finished trip", start, start.AddHours(4));
            typeof(Itinerary).GetProperty(nameof(Itinerary.Status))!.SetValue(itinerary, finishedStatus);
            context.Itineraries.Add(itinerary);
            await context.SaveChangesAsync();
            return itinerary.Id;
        });
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.PutAsJsonAsync($"/api/v1/itineraries/{itineraryId}/items",
            new { stops = new[] { new { poiId = 1 } } });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Contain("already finished");
        (await factory.WithDbContextAsync(context =>
            context.Itineraries.SingleAsync(item => item.Id == itineraryId)))
            .Status.Should().Be(finishedStatus);
    }

    [Fact]
    public async Task AdjustItems_WhenRouteFinishedSessionExists_ReturnsUnprocessableAndDetailReportsCompleted()
    {
        // TM-58 finding P1-TM58-1: real finished trips keep Itinerary.Status == "Active" in SQL
        // and record completion on TripSessions (CompletionReason == RouteFinishedReason).
        await using var factory = new TripMateApiFactory();
        var itineraryId = await factory.WithDbContextAsync(async context =>
        {
            await SeedUsersAsync(context);
            var now = DateTimeOffset.UtcNow;
            var start = now.AddDays(-2);
            var request = SchedulingRequest.Create(
                1, Guid.NewGuid(), new string('b', SchedulingRequest.RequestHashLength), start, "Asia/Ho_Chi_Minh",
                16.0471m, 108.2068m, 16.0471m, 108.2068m, null, true, 480, TransportMode.Motorbike,
                10m, 800_000m, "[]", RestPreference.None, now);
            context.SchedulingRequests.Add(request);
            await context.SaveChangesAsync();
            var itinerary = Itinerary.CreateCspGenerated(request, "Route-finished trip", start, start.AddHours(4));
            context.Itineraries.Add(itinerary);
            await context.SaveChangesAsync();

            var session = TripSession.Start(
                itinerary.Id,
                itinerary.Id,
                1,
                Guid.NewGuid(),
                start,
                start.AddHours(6),
                [TripSessionItem.Snapshot(1, 1, 1, "Stop 1", 16.0471m, 108.2068m, start, start.AddHours(1), true)]);
            session.ReachItem(1, start.AddMinutes(30));
            context.TripSessions.Add(session);
            await context.SaveChangesAsync();
            return itinerary.Id;
        });

        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);

        var detailResponse = await client.GetAsync($"/api/v1/itineraries/{itineraryId}");
        detailResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await detailResponse.Content.ReadAsStringAsync()).Should().Contain("\"status\":\"Completed\"");

        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var adjustResponse = await client.PutAsJsonAsync($"/api/v1/itineraries/{itineraryId}/items",
            new { stops = new[] { new { poiId = 1 } } });

        adjustResponse.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await adjustResponse.Content.ReadAsStringAsync()).Should().Contain("already finished");
    }

    private static async Task<long> SeedManualItineraryAsync(
        TripMateApiFactory factory,
        string status)
    {
        return await factory.WithDbContextAsync(async context =>
        {
            await SeedUsersAsync(context);
            var now = DateTimeOffset.UtcNow;
            var itinerary = Itinerary.CreateManual(1, "Mutation Trip", status, now);
            context.Itineraries.Add(itinerary);
            await context.SaveChangesAsync();
            return itinerary.Id;
        });
    }

    private static async Task<long> SeedGroupMembershipAsync(TripMateApiFactory factory)
    {
        return await factory.WithDbContextAsync(async context =>
        {
            await SeedUsersAsync(context);
            var now = DateTimeOffset.UtcNow;
            var itinerary = Itinerary.CreateManual(1, "Shared Trip", Itinerary.DraftStatus, now);
            context.Itineraries.Add(itinerary);
            await context.SaveChangesAsync();

            var group = TravelGroup.Create(itinerary.Id, 1, "Shared Group", now);
            group.AddMember(GroupMember.CreateHost(group, 1, now));
            group.AddMember(GroupMember.CreateMember(group, 2, now));
            context.TravelGroups.Add(group);
            await context.SaveChangesAsync();
            return itinerary.Id;
        });
    }

    private static async Task SeedUsersAsync(TestApiDbContext context)
    {
        var now = DateTimeOffset.UtcNow;
        context.Users.AddRange(
            new User
            {
                Id = 1,
                Email = $"owner-{Guid.NewGuid():N}@example.com",
                FullName = "Owner",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            },
            new User
            {
                Id = 2,
                Email = $"member-{Guid.NewGuid():N}@example.com",
                FullName = "Member",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            });
        await context.SaveChangesAsync();
    }

    private sealed class RecordingItineraryMutationLock : IItineraryMutationLock
    {
        public List<long> AcquiredResources { get; } = [];

        public Task AcquireAsync(long itineraryId, CancellationToken cancellationToken)
        {
            AcquiredResources.Add(itineraryId);
            return Task.CompletedTask;
        }

        public Task AcquireTripAsync(long tripId, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}