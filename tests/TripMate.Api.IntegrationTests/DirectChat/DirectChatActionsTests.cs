using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.DirectChat;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.DirectChat;

[Collection(nameof(TripMateApiFactory))]
public sealed class DirectChatActionsTests
{
    [Fact]
    public async Task ReactionsAndRecallAreVisibleToBothParticipantsWithoutLeakingOriginalContent()
    {
        var directory = Directory.CreateTempSubdirectory("tripmate-chat-qa-");
        try
        {
            await using var factory = new TripMateApiFactory(configurationOverrides: new Dictionary<string, string?>
            {
                ["ChatImages:Root"] = directory.FullName
            });
            await factory.WithDbContextAsync(async db =>
            {
                db.Users.AddRange(Enumerable.Range(701, 3).Select(id => new User { Id = id, FullName = $"User {id}", Status = AccountStatus.Active, Role = UserRole.Traveler }));
                await db.SaveChangesAsync(); return true;
            });
            using var alice = factory.CreateAuthenticatedClient(701, UserRole.Traveler);
            using var bob = factory.CreateAuthenticatedClient(702, UserRole.Traveler);
            using var outsider = factory.CreateAuthenticatedClient(703, UserRole.Traveler);
            var conversation = (await (await alice.PostAsJsonAsync("/api/v1/direct-conversations", new { otherUserId = 702 })).Content.ReadFromJsonAsync<DirectConversationDto>())!;
            var path = $"/api/v1/direct-conversations/{conversation.ConversationId}";
            var nonce = Guid.NewGuid();
            var original = "tripmate:reply:44\nQA03 private";
            var message = (await (await alice.PostAsJsonAsync(path + "/messages", new { content = original, clientMessageId = nonce })).Content.ReadFromJsonAsync<DirectMessageDto>())!;
            var action = $"{path}/chat-images/actions/{message.MessageId}";
            foreach (var emoji in new[] { "👍", "❤️", "😂", "😮", "😢", "🙏", "🔥", "👏", "🎉", "😍", "🤝", "💯" })
                Assert.Equal(HttpStatusCode.OK, (await alice.PutAsJsonAsync(action + "/reaction", new { emoji })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await alice.PutAsJsonAsync(action + "/reaction", new { emoji = "🎉" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await bob.PutAsJsonAsync(action + "/reaction", new { emoji = "🎉" })).StatusCode);
            var details = await bob.GetFromJsonAsync<JsonElement>(action);
            Assert.Equal(2, details.GetProperty("reactions").GetProperty("counts").GetProperty("🎉").GetInt32());
            Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(action)).StatusCode);
            var batchPath = $"{path}/chat-images/actions/batch?messageIds={message.MessageId}&messageIds=999999";
            Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(batchPath)).StatusCode);
            var batch = await bob.GetFromJsonAsync<JsonElement>(batchPath);
            var entry = Assert.Single(batch.EnumerateObject());
            Assert.Equal(message.MessageId.ToString(), entry.Name);
            Assert.Equal(2, entry.Value.GetProperty("reactions").GetProperty("counts").GetProperty("🎉").GetInt32());
            Assert.Equal(HttpStatusCode.NoContent, (await alice.PutAsJsonAsync(action, new { operation = "pin" })).StatusCode);
            Assert.Single((await bob.GetFromJsonAsync<JsonElement>(path + "/chat-images/actions/pinned")).EnumerateArray());
            Assert.Equal(HttpStatusCode.NoContent, (await alice.PutAsJsonAsync(action, new { operation = "recall" })).StatusCode);
            Assert.Empty((await bob.GetFromJsonAsync<JsonElement>(path + "/chat-images/actions/pinned")).EnumerateArray());
            var recalled = (await bob.GetFromJsonAsync<JsonElement>(batchPath)).GetProperty(message.MessageId.ToString());
            Assert.True(recalled.GetProperty("recalled").GetBoolean());
            Assert.Equal("Tin nhắn đã được thu hồi", recalled.GetProperty("content").GetString());
            Assert.Equal(HttpStatusCode.Conflict, (await bob.PutAsJsonAsync(action + "/reaction", new { emoji = "🎉" })).StatusCode);
            foreach (var user in new[] { alice, bob })
            {
                Assert.Equal("Tin nhắn đã được thu hồi", Assert.Single((await user.GetFromJsonAsync<DirectMessageDto[]>(path + "/messages"))!).Content);
                Assert.Equal("Tin nhắn đã được thu hồi", Assert.Single((await user.GetFromJsonAsync<DirectConversationPage>("/api/v1/direct-conversations"))!.Items).LastMessage);
            }
            Assert.Equal("Tin nhắn đã được thu hồi", (await (await alice.PostAsJsonAsync(path + "/messages", new { content = original, clientMessageId = nonce })).Content.ReadFromJsonAsync<DirectMessageDto>())!.Content);
        }
        finally { directory.Delete(recursive: true); }
    }
}
