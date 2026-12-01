using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.Controllers.V1.Requests;
using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.Realtime;
using TripMate.Application.Features.TravelGroups.Common;
using TripMate.Application.Features.TravelGroups.HostManagement;
using TripMate.Application.Features.TravelGroups.LeaveTravelGroup;
using TripMate.Application.Features.TravelGroups.RemoveGroupMember;
using TripMate.Domain.Common;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.TravelGroups;

[Collection(nameof(TripMateApiFactory))]
public sealed class TravelGroupHostManagementEndpointTests
{
    [Fact]
    public async Task Rename_EnforcesAuthorizationValidationNoOpAuditAndRealtimeInvalidation()
    {
        var hub = new RecordingHub();
        await using var factory = new TripMateApiFactory(configureTestServices: services =>
            services.AddSingleton<IHubContext<GroupChatHub>>(hub));

        var seed = await SeedGroupsAsync(factory);

        using var host = factory.CreateAuthenticatedClient(seed.HostId, UserRole.Traveler);
        using var member = factory.CreateAuthenticatedClient(seed.MemberId, UserRole.Traveler);
        using var tourOperator = factory.CreateAuthenticatedClient(seed.OperatorId, UserRole.TourOperator);

        var route = $"/api/v1/travel-groups/{seed.ManualGroupId}/name";

        // Authorization & validation rejections.
        (await member.PutAsJsonAsync(route, new RenameTravelGroupRequest("Blocked")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await tourOperator.PutAsJsonAsync(route, new RenameTravelGroupRequest("Blocked")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await host.PutAsJsonAsync(route, new RenameTravelGroupRequest("   ")))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await host.PutAsJsonAsync(route, new RenameTravelGroupRequest(new string('x', TravelGroupConstants.MaxGroupNameLength + 1))))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await host.PutAsJsonAsync($"/api/v1/travel-groups/{seed.ClosedGroupId}/name", new RenameTravelGroupRequest("Closed")))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await host.PutAsJsonAsync("/api/v1/travel-groups/999999/name", new RenameTravelGroupRequest("Missing")))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Active Traveler host renames with surrounding whitespace -> 200 + audit + ConversationChanged.
        hub.Deliveries.Clear();
        var rename = await host.PutAsJsonAsync(route, new RenameTravelGroupRequest("  Da Nang Adventure  "));
        rename.StatusCode.Should().Be(HttpStatusCode.OK);
        var renamedBody = await rename.Content.ReadFromJsonAsync<RenameTravelGroupResponse>();
        renamedBody.Should().Be(new RenameTravelGroupResponse(seed.ManualGroupId, "Da Nang Adventure"));

        var auditCountAfterFirst = await factory.WithDbContextAsync(async db =>
            await db.AuditLogs.CountAsync(log =>
                log.ActionType == AuditActionTypes.TravelGroupRenamed
                && log.AffectedEntity == AuditEntityTypes.TravelGroup
                && log.AffectedEntityId == seed.ManualGroupId));
        auditCountAfterFirst.Should().Be(1);

        hub.Deliveries.Should().ContainSingle(d =>
            d.Method == "ConversationChanged"
            && d.GroupId == seed.ManualGroupId
            && d.Users.OrderBy(u => u).SequenceEqual(
                new[] { seed.HostId.ToString(), seed.MemberId.ToString(), seed.ThirdMemberId.ToString() }.OrderBy(u => u)));

        // Repeating the exact same name succeeds as a no-op without writing a duplicate audit row.
        var repeat = await host.PutAsJsonAsync(route, new RenameTravelGroupRequest("Da Nang Adventure"));
        repeat.StatusCode.Should().Be(HttpStatusCode.OK);
        (await repeat.Content.ReadFromJsonAsync<RenameTravelGroupResponse>()).Should().Be(renamedBody);

        var auditCountAfterRepeat = await factory.WithDbContextAsync(async db =>
            await db.AuditLogs.CountAsync(log =>
                log.ActionType == AuditActionTypes.TravelGroupRenamed
                && log.AffectedEntity == AuditEntityTypes.TravelGroup
                && log.AffectedEntityId == seed.ManualGroupId));
        auditCountAfterRepeat.Should().Be(1);
    }

    [Fact]
    public async Task Dissolve_ReturnsRestrictedConflictForManualAndBookedTourWithZeroMutation()
    {
        var hub = new RecordingHub();
        await using var factory = new TripMateApiFactory(configureTestServices: services =>
            services.AddSingleton<IHubContext<GroupChatHub>>(hub));

        var seed = await SeedGroupsAsync(factory);

        using var host = factory.CreateAuthenticatedClient(seed.HostId, UserRole.Traveler);
        using var member = factory.CreateAuthenticatedClient(seed.MemberId, UserRole.Traveler);
        using var tourOperator = factory.CreateAuthenticatedClient(seed.OperatorId, UserRole.TourOperator);

        (await member.PostAsync($"/api/v1/travel-groups/{seed.ManualGroupId}/dissolve", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await tourOperator.PostAsync($"/api/v1/travel-groups/{seed.ManualGroupId}/dissolve", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Non-BookedTour (Manual) returns 409 with dissolution_restricted and history-retention message.
        hub.Deliveries.Clear();
        var manualDissolve = await host.PostAsync($"/api/v1/travel-groups/{seed.ManualGroupId}/dissolve", null);
        manualDissolve.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var manualProblem = await manualDissolve.Content.ReadFromJsonAsync<JsonElement>();
        manualProblem.GetProperty("errorCode").GetString().Should().Be(TravelGroupErrorCodes.DissolutionRestricted);
        manualProblem.GetProperty("title").GetString().Should().Contain("preserving history");
        manualProblem.GetProperty("title").GetString().Should().Contain("ending all memberships");

        // BookedTour returns 409 with dissolution_restricted and BookedTour message.
        var bookedDissolve = await host.PostAsync($"/api/v1/travel-groups/{seed.BookedTourGroupId}/dissolve", null);
        bookedDissolve.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var bookedProblem = await bookedDissolve.Content.ReadFromJsonAsync<JsonElement>();
        bookedProblem.GetProperty("errorCode").GetString().Should().Be(TravelGroupErrorCodes.DissolutionRestricted);
        bookedProblem.GetProperty("title").GetString().Should().Contain("booked-tour");
        bookedProblem.GetProperty("title").GetString().Should().Contain("booking/itinerary access");

        // Zero DB mutation and zero realtime events.
        hub.Deliveries.Should().BeEmpty();
        await factory.WithDbContextAsync(async db =>
        {
            var manualGroup = await db.TravelGroups.Include(g => g.GroupMembers).SingleAsync(g => g.Id == seed.ManualGroupId);
            manualGroup.Status.Should().Be(TravelGroupStatus.Active);
            manualGroup.ClosedAtUtc.Should().BeNull();
            manualGroup.GroupMembers.Should().HaveCount(3);
            manualGroup.GroupMembers.Should().OnlyContain(m => m.Status == GroupMemberStatus.Active);

            var bookedGroup = await db.TravelGroups.Include(g => g.GroupMembers).SingleAsync(g => g.Id == seed.BookedTourGroupId);
            bookedGroup.Status.Should().Be(TravelGroupStatus.Active);
            bookedGroup.ClosedAtUtc.Should().BeNull();
            bookedGroup.GroupMembers.Should().OnlyContain(m => m.Status == GroupMemberStatus.Active);

            (await db.AuditLogs.CountAsync()).Should().Be(0);
            return true;
        });
    }

    [Fact]
    public async Task RemoveMemberAndLeave_EmitConversationAndMembershipChangedToSurvivorsAndDeparted()
    {
        var hub = new RecordingHub();
        await using var factory = new TripMateApiFactory(configureTestServices: services =>
            services.AddSingleton<IHubContext<GroupChatHub>>(hub));

        var seed = await SeedGroupsAsync(factory);

        using var host = factory.CreateAuthenticatedClient(seed.HostId, UserRole.Traveler);
        using var member = factory.CreateAuthenticatedClient(seed.MemberId, UserRole.Traveler);

        // UC-20 RemoveMember: emits ConversationChanged + MembershipChanged to surviving active members UNION removed target.
        hub.Deliveries.Clear();
        host.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        var removeResponse = await host.DeleteAsync($"/api/v1/travel-groups/{seed.ManualGroupId}/members/{seed.ThirdMemberId}");
        removeResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var removeBody = await removeResponse.Content.ReadFromJsonAsync<RemoveGroupMemberResponse>();
        removeBody.Should().NotBeNull();
        removeBody!.GroupId.Should().Be(seed.ManualGroupId);

        var expectedAfterRemove = new[]
        {
            seed.HostId.ToString(),
            seed.MemberId.ToString(),
            seed.ThirdMemberId.ToString(),
        }.OrderBy(id => id).ToArray();
        hub.Deliveries.Select(d => d.Method).Should().Equal("ConversationChanged", "MembershipChanged");
        hub.Deliveries.Should().OnlyContain(d =>
            d.GroupId == seed.ManualGroupId
            && d.Users.Length == expectedAfterRemove.Length
            && d.Users.OrderBy(id => id).SequenceEqual(expectedAfterRemove));

        // UC-21 Leave (member departs while host survives): emits ConversationChanged + MembershipChanged to host UNION departed member.
        hub.Deliveries.Clear();
        member.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        var leaveResponse = await member.PostAsync($"/api/v1/travel-groups/{seed.ManualGroupId}/leave", null);
        leaveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var leaveBody = await leaveResponse.Content.ReadFromJsonAsync<LeaveTravelGroupResponse>();
        leaveBody.Should().NotBeNull();
        leaveBody!.GroupClosed.Should().BeFalse();

        var expectedAfterLeave = new[]
        {
            seed.HostId.ToString(),
            seed.MemberId.ToString(),
        }.OrderBy(id => id).ToArray();
        hub.Deliveries.Select(d => d.Method).Should().Equal("ConversationChanged", "MembershipChanged");
        hub.Deliveries.Should().OnlyContain(d =>
            d.GroupId == seed.ManualGroupId
            && d.Users.Length == expectedAfterLeave.Length
            && d.Users.OrderBy(id => id).SequenceEqual(expectedAfterLeave));

        // UC-21 Leave when hub transport fails: HTTP 200 and DB commit must still succeed.
        hub.Fail = true;
        hub.Deliveries.Clear();
        using var hostFinalLeave = factory.CreateAuthenticatedClient(seed.HostId, UserRole.Traveler);
        hostFinalLeave.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        var finalLeaveResponse = await hostFinalLeave.PostAsync($"/api/v1/travel-groups/{seed.ManualGroupId}/leave", null);
        finalLeaveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var finalLeaveBody = await finalLeaveResponse.Content.ReadFromJsonAsync<LeaveTravelGroupResponse>();
        finalLeaveBody!.GroupClosed.Should().BeTrue();
    }

    private sealed record SeedResult(
        long HostId,
        long MemberId,
        long ThirdMemberId,
        long OperatorId,
        long ManualGroupId,
        long BookedTourGroupId,
        long ClosedGroupId);

    private static async Task<SeedResult> SeedGroupsAsync(TripMateApiFactory factory)
    {
        return await factory.WithDbContextAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var host = new User { Email = $"tg-host-{Guid.NewGuid():N}@example.com", FullName = "TG Host", Role = UserRole.Traveler, Status = AccountStatus.Active, CreatedAtUtc = now, UpdatedAtUtc = now };
            var member = new User { Email = $"tg-member-{Guid.NewGuid():N}@example.com", FullName = "TG Member", Role = UserRole.Traveler, Status = AccountStatus.Active, CreatedAtUtc = now, UpdatedAtUtc = now };
            var third = new User { Email = $"tg-third-{Guid.NewGuid():N}@example.com", FullName = "TG Third", Role = UserRole.Traveler, Status = AccountStatus.Active, CreatedAtUtc = now, UpdatedAtUtc = now };
            var tourOperator = new User { Email = $"tg-op-{Guid.NewGuid():N}@example.com", FullName = "TG Operator", Role = UserRole.TourOperator, Status = AccountStatus.Active, CreatedAtUtc = now, UpdatedAtUtc = now };
            db.Users.AddRange(host, member, third, tourOperator);
            await db.SaveChangesAsync();

            var manualItinerary = Itinerary.CreateManual(host.Id, "Manual Trip", Itinerary.ActiveStatus, now);
            var bookedItinerary = Itinerary.CreateBookedTour(host.Id, "Booked Tour Trip", sourceBookingId: 501, sourceTourId: 601, now);
            var closedItinerary = Itinerary.CreateManual(host.Id, "Closed Trip", Itinerary.ActiveStatus, now);
            db.Itineraries.AddRange(manualItinerary, bookedItinerary, closedItinerary);
            await db.SaveChangesAsync();

            var manualGroup = TravelGroup.Create(manualItinerary.Id, host.Id, "Manual Group", now);
            var bookedGroup = TravelGroup.Create(bookedItinerary.Id, host.Id, "Booked Group", now);
            var closedGroup = TravelGroup.Create(closedItinerary.Id, host.Id, "Closed Group", now);
            db.TravelGroups.AddRange(manualGroup, bookedGroup, closedGroup);

            db.GroupMembers.AddRange(
                GroupMember.CreateHost(manualGroup, host.Id, now),
                GroupMember.CreateMember(manualGroup, member.Id, now),
                GroupMember.CreateMember(manualGroup, third.Id, now),
                GroupMember.CreateHost(bookedGroup, host.Id, now),
                GroupMember.CreateMember(bookedGroup, member.Id, now));

            var closedHost = GroupMember.CreateHost(closedGroup, host.Id, now);
            closedHost.Leave(now);
            closedGroup.Close(now);
            db.GroupMembers.Add(closedHost);

            await db.SaveChangesAsync();
            return new SeedResult(
                host.Id,
                member.Id,
                third.Id,
                tourOperator.Id,
                manualGroup.Id,
                bookedGroup.Id,
                closedGroup.Id);
        });
    }

    private sealed record RecordedDelivery(string Method, string[] Users, long? GroupId);

    private sealed class RecordingHub : IHubContext<GroupChatHub>
    {
        public List<RecordedDelivery> Deliveries { get; } = [];
        public bool Fail { get; set; }
        public IHubClients Clients => new RecordingClients(this);
        public IGroupManager Groups => throw new NotSupportedException();

        private sealed class RecordingClients(RecordingHub owner) : IHubClients
        {
            public IClientProxy Users(IReadOnlyList<string> userIds) => new RecordingProxy(owner, userIds.ToArray());
            public IClientProxy All => throw new NotSupportedException();
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
            public IClientProxy Client(string connectionId) => throw new NotSupportedException();
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
            public IClientProxy Group(string groupName) => throw new NotSupportedException();
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
            public IClientProxy User(string userId) => throw new NotSupportedException();
        }

        private sealed class RecordingProxy(RecordingHub owner, string[] users) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                if (owner.Fail)
                {
                    return Task.FromException(new InvalidOperationException("Simulated SignalR failure."));
                }

                long? groupId = null;
                if (args.Length > 0 && args[0] is not null)
                {
                    using var document = JsonDocument.Parse(JsonSerializer.Serialize(args[0]));
                    if (document.RootElement.TryGetProperty("groupId", out var camel))
                    {
                        groupId = camel.GetInt64();
                    }
                    else if (document.RootElement.TryGetProperty("GroupId", out var pascal))
                    {
                        groupId = pascal.GetInt64();
                    }
                }

                owner.Deliveries.Add(new RecordedDelivery(method, users, groupId));
                return Task.CompletedTask;
            }
        }
    }
}