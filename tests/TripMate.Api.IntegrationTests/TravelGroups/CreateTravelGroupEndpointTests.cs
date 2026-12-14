using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.Controllers.V1.Requests;
using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.TravelGroups;

[Collection(nameof(TripMateApiFactory))]
public sealed class CreateTravelGroupEndpointTests
{
    [Fact]
    public async Task Create_WithoutIdempotencyKey_ReturnsBadRequest()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);

        var response = await client.PostAsJsonAsync(
            "/api/v1/travel-groups",
            new CreateTravelGroupRequest(1, "Missing Key Group"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Create_WithMalformedIdempotencyKey_ReturnsBadRequest()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);
        client.DefaultRequestHeaders.Add("Idempotency-Key", "not-a-guid");

        var response = await client.PostAsJsonAsync(
            "/api/v1/travel-groups",
            new CreateTravelGroupRequest(1, "Malformed Key Group"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Create_WithRepeatedKey_ReturnsSameGroupWithoutDuplicate()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Traveler);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var request = new CreateTravelGroupRequest(seed.ItineraryId, "Repeated Key Group", [seed.FriendId]);

        var firstResponse = await client.PostAsJsonAsync("/api/v1/travel-groups", request);
        var retryResponse = await client.PostAsJsonAsync("/api/v1/travel-groups", request);
        var first = await ReadGroupIdAsync(firstResponse);
        var retry = await ReadGroupIdAsync(retryResponse);

        firstResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        retryResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        retry.Should().Be(first);
        (await factory.WithDbContextAsync(context => context.TravelGroups.CountAsync()))
            .Should().Be(1);
        (await factory.WithDbContextAsync(context => context.GroupMembers.CountAsync()))
            .Should().Be(2);
    }

    [Fact]
    public async Task Create_WithoutInvitedFriends_ReturnsBadRequest()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Traveler);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.PostAsJsonAsync(
            "/api/v1/travel-groups",
            new CreateTravelGroupRequest(seed.ItineraryId, "Solo Group", []));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PutAndGetAvatar_ForTravelGroup_PersistsAndServesPng()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Traveler);
        using var outsider = factory.CreateAuthenticatedClient(seed.FriendId + 100, UserRole.Traveler);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var createResponse = await client.PostAsJsonAsync(
            "/api/v1/travel-groups",
            new CreateTravelGroupRequest(seed.ItineraryId, "Avatar Trip", [seed.FriendId]));
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var groupId = await ReadGroupIdAsync(createResponse);

        var pngBase64 = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D]);
        var putResponse = await client.PutAsJsonAsync($"/api/v1/travel-groups/{groupId}/avatar", new { base64 = pngBase64 });
        putResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        using var putJson = JsonDocument.Parse(await putResponse.Content.ReadAsStringAsync());
        var avatarUrl = putJson.RootElement.GetProperty("avatarUrl").GetString();
        avatarUrl.Should().StartWith($"/api/v1/travel-groups/{groupId}/avatar/");

        var getResponse = await client.GetAsync(avatarUrl);
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        getResponse.Content.Headers.ContentType?.MediaType.Should().Be("image/png");

        var outsiderGet = await outsider.GetAsync(avatarUrl);
        outsiderGet.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var deleteResponse = await client.DeleteAsync($"/api/v1/travel-groups/{groupId}/avatar");
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<(long UserId, long FriendId, long ItineraryId)> SeedAsync(
        TripMateApiFactory factory)
    {
        return await factory.WithDbContextAsync(async context =>
        {
            var now = DateTimeOffset.UtcNow;
            var user = new User
            {
                Email = "endpoint-group@example.com",
                FullName = "Endpoint Traveler",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            var friend = new User
            {
                Email = "endpoint-friend@example.com",
                FullName = "Endpoint Friend",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            context.Users.AddRange(user, friend);
            await context.SaveChangesAsync();

            var friendship = new Friendship(user.Id, friend.Id, now);
            friendship.Apply(friend.Id, Friendship.Accept);
            context.Friendships.Add(friendship);

            var itinerary = Itinerary.CreateManual(
                user.Id,
                "Endpoint Trip",
                "Active",
                now);
            context.Itineraries.Add(itinerary);
            await context.SaveChangesAsync();
            return (user.Id, friend.Id, itinerary.Id);
        });
    }

    private static async Task<long> ReadGroupIdAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("groupId").GetInt64();
    }
}