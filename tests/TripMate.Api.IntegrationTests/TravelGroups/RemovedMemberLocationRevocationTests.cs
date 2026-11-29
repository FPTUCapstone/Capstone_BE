using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.TravelGroups.LocationSharing;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.TravelGroups;

/// <summary>
/// UC-20 F4-TC9 / BR-51: a member removed by the Group Host immediately loses
/// the access to the shared location information, both as a viewer and as a
/// publisher, and their last position is no longer shown to the group.
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class RemovedMemberLocationRevocationTests
{
    [Fact]
    public async Task RemovedMember_LosesLiveLocationAccess_AndDisappearsFromGroupMap()
    {
        await using var factory = new TripMateApiFactory();
        var (groupId, hostId, memberId) = await SeedAsync(factory);
        using var host = factory.CreateAuthenticatedClient(hostId, UserRole.Traveler);
        using var member = factory.CreateAuthenticatedClient(memberId, UserRole.Traveler);
        var basePath = $"/api/v1/travel-groups/{groupId}";

        var hostSession = await EnableAndPublishAsync(host, basePath, 16.047079m, 108.206230m);
        var memberSession = await EnableAndPublishAsync(member, basePath, 16.054407m, 108.202167m);
        (await host.GetFromJsonAsync<GroupLocationsResponse>($"{basePath}/locations"))!
            .Locations.Select(location => location.UserId)
            .Should().BeEquivalentTo([hostId, memberId]);

        using var removal = new HttpRequestMessage(HttpMethod.Delete, $"{basePath}/members/{memberId}");
        removal.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await host.SendAsync(removal)).StatusCode.Should().Be(HttpStatusCode.OK);

        // The removed member can no longer read the group positions or settings.
        (await member.GetAsync($"{basePath}/locations")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await member.GetAsync($"{basePath}/location-sharing")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await member.GetFromJsonAsync<EnabledLocationSharingGroupsResponse>(
            "/api/v1/travel-groups/location-sharing/active"))!
            .GroupIds.Should().NotContain(groupId);

        // A position sent from the old sharing session is rejected.
        (await member.PutAsJsonAsync($"{basePath}/location", new
        {
            latitude = 16.06m,
            longitude = 108.21m,
            sessionVersion = memberSession,
        })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // The remaining members no longer see the removed member's last position.
        (await host.GetFromJsonAsync<GroupLocationsResponse>($"{basePath}/locations"))!
            .Locations.Should().ContainSingle()
            .Which.UserId.Should().Be(hostId);

        // The sharing opt-in is reset, so a later re-join starts not sharing.
        var membership = await factory.WithDbContextAsync(db => db.GroupMembers.AsNoTracking()
            .SingleAsync(candidate => candidate.GroupId == groupId && candidate.UserId == memberId));
        membership.Status.Should().Be(GroupMemberStatus.Removed);
        membership.LocationSharingEnabled.Should().BeFalse();
        membership.LocationSharingUpdatedAtUtc.Should().BeNull();
        hostSession.Should().NotBeNullOrEmpty();
    }

    private static async Task<string> EnableAndPublishAsync(
        HttpClient client,
        string basePath,
        decimal latitude,
        decimal longitude)
    {
        var enabled = await client.PutAsJsonAsync($"{basePath}/location-sharing", new { enabled = true });
        enabled.StatusCode.Should().Be(HttpStatusCode.OK);
        var session = (await enabled.Content.ReadFromJsonAsync<LocationSharingResponse>())!.SessionVersion!;
        (await client.PutAsJsonAsync($"{basePath}/location", new
        {
            latitude,
            longitude,
            sessionVersion = session,
        })).StatusCode.Should().Be(HttpStatusCode.OK);
        return session;
    }

    private static Task<(long GroupId, long HostId, long MemberId)> SeedAsync(TripMateApiFactory factory) =>
        factory.WithDbContextAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            User Traveler(string name) => new()
            {
                Email = $"{Guid.NewGuid():N}@example.com",
                FullName = name,
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            };
            var hostUser = Traveler("Host");
            var memberUser = Traveler("Member");
            db.Users.AddRange(hostUser, memberUser);
            await db.SaveChangesAsync();
            var group = TravelGroup.Create(1, hostUser.Id, "Location Group", now);
            db.TravelGroups.Add(group);
            await db.SaveChangesAsync();
            db.GroupMembers.AddRange(
                GroupMember.CreateHost(group, hostUser.Id, now),
                GroupMember.CreateMember(group, memberUser.Id, now));
            await db.SaveChangesAsync();
            return (group.Id, hostUser.Id, memberUser.Id);
        });
}