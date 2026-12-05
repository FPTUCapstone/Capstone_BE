using System.Globalization;

using FirebaseAdmin;
using FirebaseAdmin.Messaging;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;

namespace TripMate.Infrastructure.Services;

internal sealed class FirebaseChatPushNotifier(
    IApplicationDbContext dbContext,
    IPushTokenProtector protector,
    IFirebaseAuthService firebaseAuthService,
    IDateTimeProvider clock,
    ILogger<FirebaseChatPushNotifier> logger) : IChatPushNotifier
{
    public async Task NotifyNewMessageAsync(
        ChatPushNotificationPayload payload,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = firebaseAuthService;
            if (FirebaseApp.DefaultInstance is null)
            {
                return;
            }

            var recipientIds = payload.RecipientUserIds
                .Where(id => id > 0 && id != payload.SenderUserId)
                .Distinct()
                .ToArray();
            if (recipientIds.Length == 0)
            {
                return;
            }

            var protectedTokens = await dbContext.PushDeviceTokens.AsNoTracking()
                .Where(token => recipientIds.Contains(token.UserId) && token.DeactivatedAtUtc == null)
                .Select(token => token.ProtectedToken)
                .Distinct()
                .ToArrayAsync(cancellationToken);
            if (protectedTokens.Length == 0)
            {
                return;
            }

            var corruptedProtectedTokens = new List<string>();
            var decryptedDevices = new List<(string ProtectedToken, string Token)>();
            foreach (var protectedToken in protectedTokens)
            {
                try
                {
                    var plainToken = protector.Unprotect(protectedToken);
                    if (!string.IsNullOrWhiteSpace(plainToken))
                    {
                        decryptedDevices.Add((protectedToken, plainToken));
                    }
                    else
                    {
                        corruptedProtectedTokens.Add(protectedToken);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    corruptedProtectedTokens.Add(protectedToken);
                }
            }

            if (corruptedProtectedTokens.Count > 0)
            {
                logger.LogWarning(
                    "Deactivating {Count} undecryptable push device token(s) for {ConversationKind}:{ConversationId}.",
                    corruptedProtectedTokens.Count,
                    payload.ConversationKind,
                    payload.ConversationId);
                await DeactivateTokensAsync(corruptedProtectedTokens, cancellationToken);
            }

            var devices = decryptedDevices
                .DistinctBy(device => device.Token, StringComparer.Ordinal)
                .ToArray();
            if (devices.Length == 0)
            {
                return;
            }

            var (title, body) = ChatPushMessageFormatter.BuildTitleAndBody(payload);
            var preview = ChatPushMessageFormatter.FormatPreview(payload.RawContent);
            var tag = $"chat-{payload.ConversationKind}-{payload.ConversationId.ToString(CultureInfo.InvariantCulture)}";

            var message = new MulticastMessage
            {
                Tokens = devices.Select(d => d.Token).ToArray(),
                Notification = new FirebaseAdmin.Messaging.Notification
                {
                    Title = title,
                    Body = body,
                },
                Data = new Dictionary<string, string>
                {
                    ["type"] = ChatPushMessageFormatter.PushType,
                    ["conversationKind"] = payload.ConversationKind,
                    ["conversationId"] = payload.ConversationId.ToString(CultureInfo.InvariantCulture),
                    ["messageId"] = payload.MessageId.ToString(CultureInfo.InvariantCulture),
                    ["senderUserId"] = payload.SenderUserId.ToString(CultureInfo.InvariantCulture),
                    ["senderName"] = payload.SenderName,
                    ["conversationTitle"] = payload.ConversationTitle,
                    ["preview"] = preview,
                },
                Android = new AndroidConfig
                {
                    Priority = Priority.High,
                    Notification = new AndroidNotification
                    {
                        ChannelId = ChatPushMessageFormatter.AndroidChannelId,
                        Tag = tag,
                        Sound = "tripmate_chat_chime",
                        DefaultVibrateTimings = true,
                        Priority = NotificationPriority.MAX,
                        Visibility = NotificationVisibility.PUBLIC,
                        EventTimestamp = DateTime.UtcNow,
                    },
                },
                Apns = new ApnsConfig
                {
                    Aps = new Aps
                    {
                        Sound = "default",
                    },
                },
            };

            var response = await FirebaseMessaging.DefaultInstance
                .SendEachForMulticastAsync(message, cancellationToken);

            var invalidProtectedTokens = response.Responses
                .Select((result, index) => new
                {
                    devices[index].ProtectedToken,
                    result.IsSuccess,
                    ErrorCode = (result.Exception as FirebaseMessagingException)?.MessagingErrorCode,
                })
                .Where(item => !item.IsSuccess
                    && item.ErrorCode is MessagingErrorCode.Unregistered or MessagingErrorCode.SenderIdMismatch)
                .Select(item => item.ProtectedToken)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            if (invalidProtectedTokens.Length > 0)
            {
                await DeactivateTokensAsync(invalidProtectedTokens, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
                "Chat push notification failed for {ConversationKind}:{ConversationId} with {ExceptionType}.",
                payload.ConversationKind,
                payload.ConversationId,
                exception.GetType().Name);
        }
    }

    private async Task DeactivateTokensAsync(
        IReadOnlyCollection<string> protectedTokens,
        CancellationToken cancellationToken)
    {
        var distinctTokens = protectedTokens
            .Where(token => !string.IsNullOrWhiteSpace(token))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (distinctTokens.Length == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        await dbContext.PushDeviceTokens
            .Where(token => token.DeactivatedAtUtc == null
                && distinctTokens.Contains(token.ProtectedToken))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(token => token.DeactivatedAtUtc, now)
                .SetProperty(token => token.UpdatedAtUtc, now), cancellationToken);
    }
}