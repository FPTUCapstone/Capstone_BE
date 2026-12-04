using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.TravelGroups.Chat;

namespace TripMate.Application.Features.LocationShares;

public static class LocationShareErrors
{
    public const string Invalid = "LocationShares.Invalid";
    public const string NotFound = "LocationShares.NotFound";
    public const string Forbidden = "LocationShares.Forbidden";
    public const string Conflict = "LocationShares.Conflict";
}

public sealed record ShareLocation(
    long ActorId,
    string? ConversationKind,
    long ConversationId,
    decimal Latitude,
    decimal Longitude,
    Guid ClientRequestId) : IRequest<Result<LocationShareSent>>;

public sealed record GetLocationShare(long ActorId, Guid ShareId) : IRequest<Result<LocationShareDto>>;

public sealed record GetActiveLocationSessions(long ActorId) : IRequest<Result<ActiveLocationSessionsDto>>;

public sealed record GetConversationLocationSetting(
    long ActorId,
    string? ConversationKind,
    long ConversationId) : IRequest<Result<ConversationLocationSettingDto>>;

public sealed record UpdateConversationLocationSetting(
    long ActorId,
    string? ConversationKind,
    long ConversationId,
    bool Enabled) : IRequest<Result<ConversationLocationSettingDto>>;

public sealed record PublishConversationLocation(
    long ActorId,
    string? ConversationKind,
    long ConversationId,
    decimal Latitude,
    decimal Longitude,
    string SessionVersion) : IRequest<Result<ConversationLocationItemDto>>;

public sealed record GetConversationLocations(
    long ActorId,
    string? ConversationKind,
    long ConversationId) : IRequest<Result<ConversationLocationsDto>>;

public sealed record ClearConversationLocation(
    long ActorId,
    string? ConversationKind,
    long ConversationId) : IRequest<Result>;

public sealed record LocationShareReceipt(Guid ShareId, long MessageId, string? SessionVersion);

public sealed record LocationShareSent(
    LocationShareReceipt Receipt,
    bool Created,
    GroupMessageDto? TravelMessage,
    string SenderName,
    string ConversationTitle,
    IReadOnlyCollection<long> RecipientUserIds);

public sealed record LocationShareDto(
    Guid ShareId,
    string ConversationKind,
    long ConversationId,
    long SenderUserId,
    string SenderName,
    decimal Latitude,
    decimal Longitude,
    DateTimeOffset SharedAtUtc,
    bool IsActive);

public sealed record ActiveLocationSessionItemDto(string ConversationKind, long ConversationId);

public sealed record ActiveLocationSessionsDto(IReadOnlyList<ActiveLocationSessionItemDto> Sessions);

public sealed record ConversationLocationSettingDto(
    string ConversationKind,
    long ConversationId,
    bool Enabled,
    DateTimeOffset? UpdatedAtUtc,
    string? SessionVersion);

public sealed record ConversationLocationItemDto(
    long UserId,
    string DisplayName,
    decimal Latitude,
    decimal Longitude,
    DateTimeOffset RecordedAtUtc);

public sealed record ConversationLocationsDto(
    string ConversationKind,
    long ConversationId,
    IReadOnlyList<ConversationLocationItemDto> Locations);
