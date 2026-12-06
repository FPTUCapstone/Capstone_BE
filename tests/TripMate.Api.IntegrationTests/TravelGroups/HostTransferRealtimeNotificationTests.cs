using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.Realtime;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Notifications.GetInbox;
using TripMate.Application.Features.TravelGroups.GetInvitation;
using TripMate.Application.Features.TravelGroups.GetMembers;
using TripMate.Application.Features.TravelGroups.LeaveTravelGroup;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Api.IntegrationTests.TravelGroups;

/// <summary>
/// UC-21 F5-TC9: when the Group Host leaves a group with remaining members,
/// the earliest-joined active member is promoted to Host, receives a real-time
/// SignalR <c>NotificationsChanged</c> push on <c>/hubs/notifications</c>,
/// sees the unread <c>TravelGroupHostTransferred</c> inbox item, and immediately
/// gains Host actions (Invite and Remove) while the departed Host loses them.
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class HostTransferRealtimeNotificationTests
{
    private const char RecordSeparator = '\u001e';

    [Fact]
    public async Task HostLeavesGroup_PushesRealtimeNotificationToSuccessor_AndGrantsHostControls()
    {
        var deferredNotifier = new DeferredNotifier();
        await using var factory = new TripMateApiFactory(
            dbInterceptor: new InAppNotificationChangeInterceptor(deferredNotifier));
        deferredNotifier.Bind(factory.Services.GetRequiredService<IInAppNotificationNotifier>());

        var (groupId, hostAId, successorBId, memberCId) = await SeedAsync(factory);
        using var hostA = factory.CreateAuthenticatedClient(hostAId, UserRole.Traveler);
        using var successorB = factory.CreateAuthenticatedClient(successorBId, UserRole.Traveler);
        using var memberC = factory.CreateAuthenticatedClient(memberCId, UserRole.Traveler);

        // Open real SignalR WebSocket connections on /hubs/notifications for B (successor) and C (other member).
        using var socketB = await ConnectNotificationsHubAsync(factory, successorBId);
        using var socketC = await ConnectNotificationsHubAsync(factory, memberCId);

        // Before Host A leaves, B cannot invoke Host-only Invite action.
        using (var preInvite = WithIdempotency(HttpMethod.Post, $"/api/v1/travel-groups/{groupId}/invitation"))
        {
            (await successorB.SendAsync(preInvite)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        // Host A leaves the group.
        using var leaveRequest = WithIdempotency(HttpMethod.Post, $"/api/v1/travel-groups/{groupId}/leave");
        var leaveResponse = await hostA.SendAsync(leaveRequest);
        leaveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var leavePayload = await leaveResponse.Content.ReadFromJsonAsync<LeaveTravelGroupResponse>();
        leavePayload.Should().NotBeNull();
        leavePayload!.GroupClosed.Should().BeFalse();
        leavePayload.NewHostUserId.Should().Be(successorBId);
        leavePayload.MembershipStatus.Should().Be(nameof(GroupMemberStatus.Left));

        // 1. Successor B receives the real-time SignalR NotificationsChanged event over /hubs/notifications.
        var eventTarget = await ReceiveNextInvocationTargetAsync(socketB, TimeSpan.FromSeconds(5));
        eventTarget.Should().Be(NotificationsHub.ClientEvent);

        // Other member C must NOT receive a Host-transfer notification push.
        var unexpectedForC = await TryReceiveNextInvocationTargetAsync(socketC, TimeSpan.FromMilliseconds(350));
        unexpectedForC.Should().BeNull();

        // 2. Successor B fetches unread inbox and sees TravelGroupHostTransferred immediately.
        var inbox = await successorB.GetFromJsonAsync<GetNotificationInboxResponse>(
            "/api/v1/notifications?unreadOnly=true");
        inbox.Should().NotBeNull();
        var notice = inbox!.Items.Should().ContainSingle().Subject;
        notice.Type.Should().Be(Notification.TravelGroupHostTransferredType);
        notice.Title.Should().Be("Bạn đã trở thành Trưởng nhóm");
        notice.RelatedEntityType.Should().Be(Notification.TravelGroupRelatedEntityType);
        notice.RelatedEntityId.Should().Be(groupId);
        notice.IsRead.Should().BeFalse();

        // 3. Refreshing members reflects B as Host and A departed.
        var members = await successorB.GetFromJsonAsync<GetTravelGroupMembersResponse>(
            $"/api/v1/travel-groups/{groupId}/members");
        members.Should().NotBeNull();
        members!.MemberCount.Should().Be(2);
        members.Members.Single(m => m.MemberId == successorBId).IsHost.Should().BeTrue();
        members.Members.Single(m => m.MemberId == memberCId).IsHost.Should().BeFalse();
        members.Members.Should().NotContain(m => m.MemberId == hostAId);

        // 4. Successor B immediately gains Group Host actions (Invite + Remove), while A is rejected.
        using (var postInvite = WithIdempotency(HttpMethod.Post, $"/api/v1/travel-groups/{groupId}/invitation"))
        {
            var inviteResponse = await successorB.SendAsync(postInvite);
            inviteResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var invite = await inviteResponse.Content.ReadFromJsonAsync<GetGroupInvitationResponse>();
            invite.Should().NotBeNull();
            invite!.InviteCode.Should().NotBeNullOrWhiteSpace();
        }

        using (var removeC = WithIdempotency(HttpMethod.Delete, $"/api/v1/travel-groups/{groupId}/members/{memberCId}"))
        {
            (await successorB.SendAsync(removeC)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using (var formerHostInvite = WithIdempotency(HttpMethod.Post, $"/api/v1/travel-groups/{groupId}/invitation"))
        {
            (await hostA.SendAsync(formerHostInvite)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        await CloseQuietlyAsync(socketB);
        await CloseQuietlyAsync(socketC);
    }

    private static HttpRequestMessage WithIdempotency(HttpMethod method, string uri)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private static async Task<WebSocket> ConnectNotificationsHubAsync(
        TripMateApiFactory factory,
        long userId)
    {
        var wsClient = factory.Server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
        {
            request.Headers[TestAuthenticationHandler.UserIdHeader] =
                userId.ToString(CultureInfo.InvariantCulture);
            request.Headers[TestAuthenticationHandler.RoleHeader] = nameof(UserRole.Traveler);
        };

        var socket = await wsClient.ConnectAsync(
            new Uri($"ws://localhost{NotificationsHub.Route}"),
            CancellationToken.None);

        var handshake = Encoding.UTF8.GetBytes($"{{\"protocol\":\"json\",\"version\":1}}{RecordSeparator}");
        await socket.SendAsync(handshake, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);

        var response = await ReadFrameAsync(socket, TimeSpan.FromSeconds(5));
        response.Should().NotBeNull("SignalR JSON handshake must complete cleanly");
        return socket;
    }

    private static async Task<string> ReceiveNextInvocationTargetAsync(WebSocket socket, TimeSpan timeout)
    {
        var target = await TryReceiveNextInvocationTargetAsync(socket, timeout);
        target.Should().NotBeNull("expected a SignalR invocation frame before timeout");
        return target!;
    }

    private static async Task<string?> TryReceiveNextInvocationTargetAsync(WebSocket socket, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!cts.IsCancellationRequested)
        {
            var frame = await ReadFrameAsync(socket, cts.Token);
            if (frame is null)
            {
                return null;
            }

            foreach (var part in frame.Split(RecordSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                using var doc = JsonDocument.Parse(part);
                if (doc.RootElement.TryGetProperty("type", out var typeProp) && typeProp.GetInt32() == 1
                    && doc.RootElement.TryGetProperty("target", out var targetProp))
                {
                    return targetProp.GetString();
                }
            }
        }

        return null;
    }

    private static async Task<string?> ReadFrameAsync(WebSocket socket, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        return await ReadFrameAsync(socket, cts.Token);
    }

    private static async Task<string?> ReadFrameAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        using var stream = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                stream.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    return Encoding.UTF8.GetString(stream.ToArray());
                }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task CloseQuietlyAsync(WebSocket socket)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", cts.Token);
            }
            catch
            {
                // Ignore teardown races on in-memory TestServer sockets.
            }
        }
    }

    private static Task<(long GroupId, long HostAId, long SuccessorBId, long MemberCId)> SeedAsync(
        TripMateApiFactory factory) =>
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

            var hostA = Traveler("Host A");
            var successorB = Traveler("Successor B");
            var memberC = Traveler("Member C");
            db.Users.AddRange(hostA, successorB, memberC);
            await db.SaveChangesAsync();

            var group = TravelGroup.Create(1, hostA.Id, "Host Transfer Group", now);
            db.TravelGroups.Add(group);
            await db.SaveChangesAsync();

            db.GroupMembers.AddRange(
                GroupMember.CreateHost(group, hostA.Id, now),
                GroupMember.CreateMember(group, successorB.Id, now.AddMinutes(1)),
                GroupMember.CreateMember(group, memberC.Id, now.AddMinutes(2)));
            await db.SaveChangesAsync();

            return (group.Id, hostA.Id, successorB.Id, memberC.Id);
        });

    private sealed class DeferredNotifier : IInAppNotificationNotifier
    {
        private IInAppNotificationNotifier? _inner;

        public void Bind(IInAppNotificationNotifier inner) => _inner = inner;

        public Task NotifyInboxChangedAsync(long userId, CancellationToken cancellationToken) =>
            _inner?.NotifyInboxChangedAsync(userId, cancellationToken) ?? Task.CompletedTask;
    }
}