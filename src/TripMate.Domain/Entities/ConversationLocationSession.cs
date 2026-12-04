using System.Globalization;

using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

/// <summary>
/// Live location-sharing opt-in and latest ephemeral GPS fix scoped to a specific
/// (ConversationKind, ConversationId, UserId) tuple so direct, chat-group, and travel-group IDs never collide.
/// </summary>
public sealed class ConversationLocationSession : BaseEntity
{
    public const string TravelGroup = ItineraryShare.TravelGroup;
    public const string ChatGroup = ItineraryShare.ChatGroup;
    public const string Direct = ItineraryShare.Direct;
    public const string ThreadUserIndex = "UX_ConversationLocationSessions_ThreadUser";

    private ConversationLocationSession()
    {
    }

    private ConversationLocationSession(
        string conversationKind,
        long conversationId,
        long userId,
        bool enabled,
        DateTimeOffset updatedAtUtc)
    {
        if (conversationKind is not (TravelGroup or ChatGroup or Direct))
        {
            throw new ArgumentException("Unknown conversation kind.", nameof(conversationKind));
        }

        if (conversationId <= 0 || userId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(conversationId), "Positive conversation and user IDs are required.");
        }

        ConversationKind = conversationKind;
        ConversationId = conversationId;
        UserId = userId;
        Enabled = enabled;
        UpdatedAtUtc = updatedAtUtc.ToUniversalTime();
    }

    public static ConversationLocationSession Create(
        string conversationKind,
        long conversationId,
        long userId,
        bool enabled,
        DateTimeOffset updatedAtUtc) =>
        new(conversationKind, conversationId, userId, enabled, updatedAtUtc);

    public string ConversationKind { get; private set; } = string.Empty;
    public long ConversationId { get; private set; }
    public long UserId { get; private set; }
    public bool Enabled { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }
    public decimal? Latitude { get; private set; }
    public decimal? Longitude { get; private set; }
    public DateTimeOffset? RecordedAtUtc { get; private set; }

    public string? SessionVersion => Enabled
        ? UpdatedAtUtc.UtcTicks.ToString(CultureInfo.InvariantCulture)
        : null;

    public void SetEnabled(bool enabled, DateTimeOffset updatedAtUtc)
    {
        Enabled = enabled;
        UpdatedAtUtc = updatedAtUtc.ToUniversalTime();
        if (!enabled)
        {
            ClearPosition();
        }
    }

    public void PublishPosition(decimal latitude, decimal longitude, DateTimeOffset recordedAtUtc)
    {
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(nameof(latitude), "Valid GPS coordinates are required.");
        }

        Latitude = latitude;
        Longitude = longitude;
        RecordedAtUtc = recordedAtUtc.ToUniversalTime();
    }

    public void ClearPosition()
    {
        Latitude = null;
        Longitude = null;
        RecordedAtUtc = null;
    }
}
