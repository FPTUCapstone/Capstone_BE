namespace TripMate.Domain.Entities;

/// <summary>
/// An immutable location-share card receipt paired with its initial preview coordinate and chat message ID.
/// </summary>
public sealed class LocationShare
{
    public const string TravelGroup = ItineraryShare.TravelGroup;
    public const string ChatGroup = ItineraryShare.ChatGroup;
    public const string Direct = ItineraryShare.Direct;
    public const string MessagePrefix = "tripmate:location-share:";
    public const string RetryIndex = "UX_LocationShares_ActorClientRequest";
    public const int SenderNameMaxLength = 200;

    private LocationShare()
    {
    }

    public LocationShare(
        Guid shareId,
        long actorId,
        Guid clientRequestId,
        string conversationKind,
        long conversationId,
        long messageId,
        string senderName,
        decimal latitude,
        decimal longitude,
        DateTimeOffset sharedAtUtc)
    {
        if (shareId == Guid.Empty || clientRequestId == Guid.Empty || actorId <= 0 || conversationId <= 0 || messageId <= 0)
        {
            throw new ArgumentException("A location share requires valid identifiers.");
        }

        if (conversationKind is not (TravelGroup or ChatGroup or Direct))
        {
            throw new ArgumentException("Unknown conversation kind.", nameof(conversationKind));
        }

        if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(nameof(latitude), "Valid GPS coordinates are required.");
        }

        var normalizedName = string.IsNullOrWhiteSpace(senderName) ? "Thành viên" : senderName.Trim();
        if (normalizedName.Length > SenderNameMaxLength)
        {
            normalizedName = normalizedName[..SenderNameMaxLength];
        }

        ShareId = shareId;
        ActorId = actorId;
        ClientRequestId = clientRequestId;
        ConversationKind = conversationKind;
        ConversationId = conversationId;
        MessageId = messageId;
        SenderName = normalizedName;
        Latitude = latitude;
        Longitude = longitude;
        SharedAtUtc = sharedAtUtc.ToUniversalTime();
    }

    public Guid ShareId { get; private set; }
    public long ActorId { get; private set; }
    public Guid ClientRequestId { get; private set; }
    public string ConversationKind { get; private set; } = string.Empty;
    public long ConversationId { get; private set; }
    public long MessageId { get; private set; }
    public string SenderName { get; private set; } = string.Empty;
    public decimal Latitude { get; private set; }
    public decimal Longitude { get; private set; }
    public DateTimeOffset SharedAtUtc { get; private set; }
}
