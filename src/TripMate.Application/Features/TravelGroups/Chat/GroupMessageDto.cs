namespace TripMate.Application.Features.TravelGroups.Chat;

public sealed record GroupMessageDto(
    long MessageId,
    long GroupId,
    long SenderUserId,
    string SenderName,
    string? SenderAvatarUrl,
    string MessageType,
    string Content,
    string? MetadataJson,
    DateTimeOffset CreatedAtUtc,
    int ReadByCount,
    bool IsReadByMe,
    int PresentCount,
    bool IsPresentByMe,
    IReadOnlyList<long> PaidUserIds,
    IReadOnlyDictionary<int, int> PollVoteCounts,
    int? MyPollVoteOption,
    Guid? ClientMessageId = null,
    long Revision = 0,
    DateTimeOffset? EditedAtUtc = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Recalled = false);