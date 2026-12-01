using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.Realtime;
using TripMate.Application.Features.ChatGroups;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.ChatGroups;

[Collection(nameof(TripMateApiFactory))]
public sealed class ChatGroupHostManagementEndpointTests
{
    private const string Root = "/api/v1/chat-groups";

    [Fact]
    public async Task HostManagement_EnforcesAuthTrimmingAbsentKickSuppressionAndClosedLifecycle()
    {
        var hub = new RecordingHub();
        await using var factory = new TripMateApiFactory(configureTestServices: services =>
            services.AddSingleton<IHubContext<GroupChatHub>>(hub));

        await factory.WithDbContextAsync(async db =>
        {
            db.Users.AddRange(
                new User { Id = 401, FullName = "Host 401", Email = "cg-401@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active },
                new User { Id = 402, FullName = "Member 402", Email = "cg-402@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active },
                new User { Id = 403, FullName = "Member 403", Email = "cg-403@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active },
                new User { Id = 404, FullName = "Member 404", Email = "cg-404@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active },
                new User { Id = 405, FullName = "Outsider 405", Email = "cg-405@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active });
            await db.SaveChangesAsync();
            return true;
        });

        using var host = factory.CreateAuthenticatedClient(401, UserRole.Traveler);
        using var member = factory.CreateAuthenticatedClient(402, UserRole.Traveler);
        using var leaver = factory.CreateAuthenticatedClient(404, UserRole.Traveler);
        using var outsider = factory.CreateAuthenticatedClient(405, UserRole.Traveler);

        var created = await (await host.PostAsJsonAsync(Root, new
        {
            name = "Host Mgmt Group",
            memberUserIds = new[] { 402L, 403L, 404L },
            clientRequestId = Guid.NewGuid(),
        })).Content.ReadFromJsonAsync<ChatGroupConversationDto>();
        created.Should().NotBeNull();
        var groupId = created!.GroupId;

        var initialMessage = await (await host.PostAsJsonAsync($"{Root}/{groupId}/messages", new
        {
            content = "Hello team",
            clientMessageId = Guid.NewGuid(),
        })).Content.ReadFromJsonAsync<ChatGroupMessageDto>();
        initialMessage.Should().NotBeNull();

        // 1. Rename: active host trims name; non-host 403; outsider 404; invalid 400.
        (await member.PutAsJsonAsync($"{Root}/{groupId}/name", new { name = "Blocked" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await outsider.PutAsJsonAsync($"{Root}/{groupId}/name", new { name = "Blocked" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await host.PutAsJsonAsync($"{Root}/{groupId}/name", new { name = "   " }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await host.PutAsJsonAsync($"{Root}/{groupId}/name", new { name = new string('a', ChatGroup.MaxNameLength + 1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        hub.Deliveries.Clear();
        var renameResponse = await host.PutAsJsonAsync($"{Root}/{groupId}/name", new { name = "  Updated Group  " });
        renameResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var renamedDto = await renameResponse.Content.ReadFromJsonAsync<ChatGroupConversationDto>();
        renamedDto!.GroupName.Should().Be("Updated Group");
        renamedDto.IsClosed.Should().BeFalse();
        hub.Deliveries.Should().ContainSingle(d =>
            d.Method == "ConversationChanged"
            && d.GroupId == groupId
            && d.Users.OrderBy(u => u).SequenceEqual(new[] { "401", "402", "403", "404" }));

        // 2. Durable leave before dissolution (so we can replay it after dissolution).
        var leaveKey = Guid.NewGuid().ToString("D");
        var leaveRequest = new HttpRequestMessage(HttpMethod.Post, $"{Root}/{groupId}/leave")
        {
            Content = JsonContent.Create(new { replacementHostUserId = (long?)null }),
        };
        leaveRequest.Headers.Add("Idempotency-Key", leaveKey);
        var leaveResponse = await leaver.SendAsync(leaveRequest);
        leaveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var leaveReceipt = await leaveResponse.Content.ReadFromJsonAsync<ChatGroupLeaveReceipt>();
        leaveReceipt.Should().NotBeNull();

        // 3. Kick: non-host 403, outsider 404, self/host 400, existing member 204 + SignalR, absent member 204 without SignalR.
        (await member.DeleteAsync($"{Root}/{groupId}/members/403")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await outsider.DeleteAsync($"{Root}/{groupId}/members/403")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await host.DeleteAsync($"{Root}/{groupId}/members/401")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        hub.Deliveries.Clear();
        (await host.DeleteAsync($"{Root}/{groupId}/members/403")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        hub.Deliveries.Select(d => d.Method).Should().Equal("ConversationChanged", "MembershipChanged");
        hub.Deliveries.Should().OnlyContain(d =>
            d.GroupId == groupId
            && d.Users.OrderBy(u => u).SequenceEqual(new[] { "401", "402", "403" }));

        hub.Deliveries.Clear();
        (await host.DeleteAsync($"{Root}/{groupId}/members/403")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await host.DeleteAsync($"{Root}/{groupId}/members/405")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        hub.Deliveries.Should().BeEmpty();

        // 4. Dissolve: non-host 403, outsider 404, host 204 (and repeat 204).
        (await member.PostAsync($"{Root}/{groupId}/dissolve", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await outsider.PostAsync($"{Root}/{groupId}/dissolve", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        hub.Deliveries.Clear();
        (await host.PostAsync($"{Root}/{groupId}/dissolve", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        hub.Deliveries.Should().ContainSingle(d =>
            d.Method == "ConversationChanged"
            && d.GroupId == groupId
            && d.Users.OrderBy(u => u).SequenceEqual(new[] { "401", "402" }));

        (await host.PostAsync($"{Root}/{groupId}/dissolve", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 5. After dissolve: members & history stay readable, isClosed=true, canReceiveHost=false.
        var page = await member.GetFromJsonAsync<ChatGroupPage>(Root);
        var closedConversation = page!.Items.Single(item => item.GroupId == groupId);
        closedConversation.IsClosed.Should().BeTrue();
        closedConversation.MemberCount.Should().Be(2);

        var membersDto = await member.GetFromJsonAsync<ChatGroupMembersDto>($"{Root}/{groupId}/members");
        membersDto!.IsClosed.Should().BeTrue();
        membersDto.MemberCount.Should().Be(2);
        membersDto.Members.Should().OnlyContain(m => !m.CanReceiveHost);

        var messages = await member.GetFromJsonAsync<ChatGroupMessageDto[]>($"{Root}/{groupId}/messages");
        messages.Should().ContainSingle(m => m.MessageId == initialMessage!.MessageId);
        (await member.PostAsJsonAsync($"{Root}/{groupId}/read", new { throughMessageId = initialMessage!.MessageId }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 6. Closed group rejects send / rename / kick / new leave with 409.
        (await host.PostAsJsonAsync($"{Root}/{groupId}/messages", new { content = "Closed", clientMessageId = Guid.NewGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await host.PutAsJsonAsync($"{Root}/{groupId}/name", new { name = "Cannot Rename" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await host.DeleteAsync($"{Root}/{groupId}/members/402"))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        var newLeave = new HttpRequestMessage(HttpMethod.Post, $"{Root}/{groupId}/leave")
        {
            Content = JsonContent.Create(new { replacementHostUserId = (long?)null }),
        };
        newLeave.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        (await member.SendAsync(newLeave)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // 7. Prior durable leave receipt STILL replays after dissolve.
        var replayLeave = new HttpRequestMessage(HttpMethod.Post, $"{Root}/{groupId}/leave")
        {
            Content = JsonContent.Create(new { replacementHostUserId = (long?)null }),
        };
        replayLeave.Headers.Add("Idempotency-Key", leaveKey);
        var replayResponse = await leaver.SendAsync(replayLeave);
        replayResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await replayResponse.Content.ReadFromJsonAsync<ChatGroupLeaveReceipt>()).Should().Be(leaveReceipt);
    }

    private sealed record RecordedDelivery(string Method, string[] Users, long? GroupId);

    private sealed class RecordingHub : IHubContext<GroupChatHub>
    {
        public List<RecordedDelivery> Deliveries { get; } = [];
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
                long? groupId = null;
                if (args.Length > 0 && args[0] is not null)
                {
                    using var document = JsonDocument.Parse(JsonSerializer.Serialize(args[0]));
                    if (document.RootElement.TryGetProperty("GroupId", out var pascal))
                    {
                        groupId = pascal.GetInt64();
                    }
                    else if (document.RootElement.TryGetProperty("groupId", out var camel))
                    {
                        groupId = camel.GetInt64();
                    }
                }

                owner.Deliveries.Add(new RecordedDelivery(method, users, groupId));
                return Task.CompletedTask;
            }
        }
    }
}