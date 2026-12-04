using System.Globalization;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.ChatGroups;
using TripMate.Application.Features.DirectChat;
using TripMate.Application.Features.TravelGroups.Chat;
using TripMate.Application.Features.TravelGroups.Chat.SendGroupMessage;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.LocationShares;

public sealed class LocationShareHandlers(
    IApplicationDbContext db,
    IDateTimeProvider clock,
    ISender sender) :
    IRequestHandler<ShareLocation, Result<LocationShareSent>>,
    IRequestHandler<GetLocationShare, Result<LocationShareDto>>,
    IRequestHandler<GetActiveLocationSessions, Result<ActiveLocationSessionsDto>>,
    IRequestHandler<GetConversationLocationSetting, Result<ConversationLocationSettingDto>>,
    IRequestHandler<UpdateConversationLocationSetting, Result<ConversationLocationSettingDto>>,
    IRequestHandler<PublishConversationLocation, Result<ConversationLocationItemDto>>,
    IRequestHandler<GetConversationLocations, Result<ConversationLocationsDto>>,
    IRequestHandler<ClearConversationLocation, Result>
{
    private static readonly TimeSpan FreshnessWindow = TimeSpan.FromMinutes(2);

    private static bool IsValidKind(string? kind) =>
        kind is LocationShare.TravelGroup or LocationShare.ChatGroup or LocationShare.Direct;

    private static bool IsValidCoords(decimal latitude, decimal longitude) =>
        latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;

    private static Result<T> Invalid<T>(string message) => Result.Failure<T>(LocationShareErrors.Invalid, message);
    private static Result<T> Missing<T>() => Result.Failure<T>(LocationShareErrors.NotFound, "Conversation or location share not found.");
    private static Result<T> Forbidden<T>() => Result.Failure<T>(LocationShareErrors.Forbidden, "An Active account is required.");

    private Task<bool> IsActiveUserAsync(long actorId, CancellationToken ct) =>
        db.Users.AsNoTracking().AnyAsync(u => u.Id == actorId && u.Status == AccountStatus.Active, ct);

    private Task<bool> CanAccessAsync(string kind, long conversationId, long actorId, bool writing, CancellationToken ct) => kind switch
    {
        LocationShare.TravelGroup => db.GroupMembers.AsNoTracking().AnyAsync(m =>
            m.GroupId == conversationId
            && m.UserId == actorId
            && m.Status == GroupMemberStatus.Active
            && m.User.Status == AccountStatus.Active
            && (m.User.Role == UserRole.Traveler || m.User.Role == UserRole.TourOperator)
            && (!writing || m.TravelGroup.Status == TravelGroupStatus.Active), ct),
        LocationShare.ChatGroup => db.ChatGroups.AsNoTracking().AnyAsync(g =>
            g.Id == conversationId
            && g.Members.Any(m => m.UserId == actorId)
            && (!writing || !g.IsClosed), ct),
        LocationShare.Direct => db.DirectConversations.AsNoTracking().AnyAsync(c =>
            c.Id == conversationId
            && (c.LowerUserId == actorId || c.UpperUserId == actorId)
            && c.LowerUser.Status == AccountStatus.Active
            && c.UpperUser.Status == AccountStatus.Active, ct),
        _ => Task.FromResult(false),
    };

    private async Task<HashSet<long>> GetActiveParticipantIdsAsync(string kind, long conversationId, CancellationToken ct)
    {
        return kind switch
        {
            LocationShare.TravelGroup => (await db.GroupMembers.AsNoTracking()
                .Where(m => m.GroupId == conversationId
                    && m.Status == GroupMemberStatus.Active
                    && m.User.Status == AccountStatus.Active
                    && m.TravelGroup.Status == TravelGroupStatus.Active)
                .Select(m => m.UserId)
                .ToListAsync(ct)).ToHashSet(),
            LocationShare.ChatGroup => (await db.ChatGroupMembers.AsNoTracking()
                .Where(m => m.GroupId == conversationId
                    && m.User.Status == AccountStatus.Active)
                .Select(m => m.UserId)
                .ToListAsync(ct)).ToHashSet(),
            LocationShare.Direct => (await db.DirectConversations.AsNoTracking()
                .Where(c => c.Id == conversationId
                    && c.LowerUser.Status == AccountStatus.Active
                    && c.UpperUser.Status == AccountStatus.Active)
                .Select(c => new { c.LowerUserId, c.UpperUserId })
                .SingleOrDefaultAsync(ct)) is { } pair
                    ? [pair.LowerUserId, pair.UpperUserId]
                    : [],
            _ => [],
        };
    }

    private async Task<string> GetConversationTitleAsync(string kind, long conversationId, string fallback, CancellationToken ct)
    {
        return kind switch
        {
            LocationShare.TravelGroup => await db.TravelGroups.AsNoTracking()
                .Where(g => g.Id == conversationId)
                .Select(g => g.Name)
                .SingleOrDefaultAsync(ct) ?? fallback,
            LocationShare.ChatGroup => await db.ChatGroups.AsNoTracking()
                .Where(g => g.Id == conversationId)
                .Select(g => g.GroupName)
                .SingleOrDefaultAsync(ct) ?? fallback,
            _ => fallback,
        };
    }

    public async Task<Result<LocationShareSent>> Handle(ShareLocation r, CancellationToken ct)
    {
        if (r.ActorId <= 0 || r.ConversationId <= 0 || r.ClientRequestId == Guid.Empty
            || !IsValidKind(r.ConversationKind) || !IsValidCoords(r.Latitude, r.Longitude))
        {
            return Invalid<LocationShareSent>("Positive IDs, valid coordinates, a nonempty GUID, and an exact conversation kind are required.");
        }

        var kind = r.ConversationKind!;
        var shareId = Guid.NewGuid();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await db.ExecuteInSerializableResultTransactionAsync(async token =>
                {
                    var actor = await db.Users.AsNoTracking()
                        .Where(u => u.Id == r.ActorId && u.Status == AccountStatus.Active)
                        .Select(u => new { u.Id, u.FullName })
                        .SingleOrDefaultAsync(token);
                    if (actor is null) return Forbidden<LocationShareSent>();

                    var existing = await db.LocationShares.AsNoTracking()
                        .SingleOrDefaultAsync(s => s.ActorId == r.ActorId && s.ClientRequestId == r.ClientRequestId, token);
                    if (existing is not null
                        && (existing.ConversationKind != kind || existing.ConversationId != r.ConversationId))
                    {
                        return Result.Failure<LocationShareSent>(
                            LocationShareErrors.Conflict,
                            "Client request ID was already used with a different conversation.");
                    }

                    if (!await CanAccessAsync(kind, r.ConversationId, r.ActorId, true, token))
                    {
                        return Missing<LocationShareSent>();
                    }

                    var now = clock.UtcNow;
                    if (existing is not null)
                    {
                        var existingSession = await db.ConversationLocationSessions.AsNoTracking()
                            .SingleOrDefaultAsync(s => s.ConversationKind == kind
                                && s.ConversationId == r.ConversationId
                                && s.UserId == r.ActorId, token);
                        return Result.Success(new LocationShareSent(
                            new LocationShareReceipt(existing.ShareId, existing.MessageId, existingSession?.SessionVersion),
                            false,
                            null,
                            actor.FullName,
                            actor.FullName,
                            []));
                    }

                    var session = await db.ConversationLocationSessions
                        .SingleOrDefaultAsync(s => s.ConversationKind == kind
                            && s.ConversationId == r.ConversationId
                            && s.UserId == r.ActorId, token);
                    if (session is null)
                    {
                        session = ConversationLocationSession.Create(kind, r.ConversationId, r.ActorId, true, now);
                        db.ConversationLocationSessions.Add(session);
                    }
                    else
                    {
                        session.SetEnabled(true, now);
                    }

                    session.PublishPosition(r.Latitude, r.Longitude, now);

                    // Keep legacy TravelGroup location tables synchronized so existing GroupLocationsController stays consistent.
                    if (kind == LocationShare.TravelGroup)
                    {
                        var member = await db.GroupMembers.FirstOrDefaultAsync(m =>
                            m.GroupId == r.ConversationId && m.UserId == r.ActorId && m.Status == GroupMemberStatus.Active, token);
                        if (member is not null)
                        {
                            member.SetLocationSharing(true, now);
                            var oldGroupLocations = await db.GroupLocations
                                .Where(l => l.GroupId == r.ConversationId && l.UserId == r.ActorId)
                                .ToListAsync(token);
                            db.GroupLocations.RemoveRange(oldGroupLocations);
                            db.GroupLocations.Add(GroupLocation.Create(r.ConversationId, r.ActorId, r.Latitude, r.Longitude, now));
                        }
                    }

                    var content = LocationShare.MessagePrefix + shareId.ToString("D");
                    long messageId;
                    GroupMessageDto? travelMessage = null;
                    switch (kind)
                    {
                        case LocationShare.TravelGroup:
                            var travel = await sender.Send(
                                new SendGroupMessageCommand(r.ConversationId, r.ActorId, GroupMessage.TextType, content, ClientMessageId: shareId),
                                token);
                            if (travel.IsFailure) return SendFailure();
                            travelMessage = travel.Value;
                            messageId = travel.Value.MessageId;
                            break;
                        case LocationShare.ChatGroup:
                            var chatGroup = await sender.Send(
                                new SendChatGroupMessage(r.ActorId, r.ConversationId, content, shareId),
                                token);
                            if (chatGroup.IsFailure) return SendFailure();
                            messageId = chatGroup.Value.MessageId;
                            break;
                        default:
                            var direct = await sender.Send(
                                new SendDirectMessage(r.ActorId, r.ConversationId, content, shareId),
                                token);
                            if (direct.IsFailure) return SendFailure();
                            messageId = direct.Value.MessageId;
                            break;
                    }

                    var share = new LocationShare(
                        shareId,
                        r.ActorId,
                        r.ClientRequestId,
                        kind,
                        r.ConversationId,
                        messageId,
                        actor.FullName,
                        r.Latitude,
                        r.Longitude,
                        now);
                    db.LocationShares.Add(share);
                    await db.SaveChangesAsync(token);

                    var participants = await GetActiveParticipantIdsAsync(kind, r.ConversationId, token);
                    var conversationTitle = await GetConversationTitleAsync(kind, r.ConversationId, actor.FullName, token);

                    return Result.Success(new LocationShareSent(
                        new LocationShareReceipt(shareId, messageId, session.SessionVersion),
                        true,
                        travelMessage,
                        actor.FullName,
                        conversationTitle,
                        participants.Where(id => id != r.ActorId).ToArray()));
                }, ct);
            }
            catch (Exception ex) when (db.IsDeadlock(ex)
                || ex is DbUpdateException update && (update is DbUpdateConcurrencyException
                    || GroupChatPersistence.IsUniqueConflict(update, LocationShare.RetryIndex)))
            {
                db.ClearTrackedEntities();
                ct.ThrowIfCancellationRequested();
                if (attempt >= 3)
                {
                    return Result.Failure<LocationShareSent>(
                        LocationShareErrors.Conflict,
                        "Concurrent location share request. Retry with the same clientRequestId.");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(10 * (attempt + 1)), ct);
            }
        }
    }

    private static Result<LocationShareSent> SendFailure() =>
        Result.Failure<LocationShareSent>(
            LocationShareErrors.Conflict,
            "The location message could not be sent. Retry with the same clientRequestId.");

    public async Task<Result<LocationShareDto>> Handle(GetLocationShare r, CancellationToken ct)
    {
        if (r.ShareId == Guid.Empty || !await IsActiveUserAsync(r.ActorId, ct))
        {
            return Missing<LocationShareDto>();
        }

        var share = await db.LocationShares.AsNoTracking()
            .SingleOrDefaultAsync(s => s.ShareId == r.ShareId, ct);
        if (share is null || !await CanAccessAsync(share.ConversationKind, share.ConversationId, r.ActorId, false, ct))
        {
            return Missing<LocationShareDto>();
        }

        var inHistory = share.ConversationKind switch
        {
            LocationShare.TravelGroup => await db.GroupMessages.AsNoTracking().AnyAsync(m =>
                m.Id == share.MessageId && m.GroupId == share.ConversationId && m.SenderUserId == share.ActorId, ct),
            LocationShare.ChatGroup => await db.ChatGroupMessages.AsNoTracking().AnyAsync(m =>
                m.Id == share.MessageId && m.GroupId == share.ConversationId && m.SenderUserId == share.ActorId, ct),
            LocationShare.Direct => await db.DirectMessages.AsNoTracking().AnyAsync(m =>
                m.Id == share.MessageId && m.ConversationId == share.ConversationId && m.SenderUserId == share.ActorId, ct),
            _ => false,
        };
        if (!inHistory)
        {
            return Missing<LocationShareDto>();
        }

        var cutoff = clock.UtcNow - FreshnessWindow;
        var session = await db.ConversationLocationSessions.AsNoTracking()
            .SingleOrDefaultAsync(s => s.ConversationKind == share.ConversationKind
                && s.ConversationId == share.ConversationId
                && s.UserId == share.ActorId, ct);

        var isActive = session is { Enabled: true } && session.RecordedAtUtc >= cutoff;
        var lat = isActive && session!.Latitude.HasValue ? session.Latitude.Value : share.Latitude;
        var lng = isActive && session!.Longitude.HasValue ? session.Longitude.Value : share.Longitude;

        return Result.Success(new LocationShareDto(
            share.ShareId,
            share.ConversationKind,
            share.ConversationId,
            share.ActorId,
            share.SenderName,
            lat,
            lng,
            share.SharedAtUtc,
            isActive));
    }

    public async Task<Result<ActiveLocationSessionsDto>> Handle(GetActiveLocationSessions r, CancellationToken ct)
    {
        if (!await IsActiveUserAsync(r.ActorId, ct))
        {
            return Forbidden<ActiveLocationSessionsDto>();
        }

        var sessions = await db.ConversationLocationSessions.AsNoTracking()
            .Where(s => s.UserId == r.ActorId && s.Enabled)
            .Select(s => new ActiveLocationSessionItemDto(s.ConversationKind, s.ConversationId))
            .ToListAsync(ct);

        var activeList = new List<ActiveLocationSessionItemDto>();
        foreach (var item in sessions)
        {
            if (await CanAccessAsync(item.ConversationKind, item.ConversationId, r.ActorId, true, ct))
            {
                activeList.Add(item);
            }
        }

        // Include any legacy TravelGroup sessions enabled via GroupLocationsController.
        var legacyGroupIds = await db.GroupMembers.AsNoTracking()
            .Where(m => m.UserId == r.ActorId
                && m.Status == GroupMemberStatus.Active
                && m.TravelGroup.Status == TravelGroupStatus.Active
                && m.LocationSharingEnabled)
            .Select(m => m.GroupId)
            .ToListAsync(ct);

        foreach (var groupId in legacyGroupIds)
        {
            var entry = new ActiveLocationSessionItemDto(LocationShare.TravelGroup, groupId);
            if (!activeList.Contains(entry))
            {
                activeList.Add(entry);
            }
        }

        return Result.Success(new ActiveLocationSessionsDto(activeList));
    }

    public async Task<Result<ConversationLocationSettingDto>> Handle(GetConversationLocationSetting r, CancellationToken ct)
    {
        if (r.ConversationId <= 0 || !IsValidKind(r.ConversationKind))
        {
            return Invalid<ConversationLocationSettingDto>("Valid conversation kind and ID are required.");
        }

        if (!await IsActiveUserAsync(r.ActorId, ct))
        {
            return Forbidden<ConversationLocationSettingDto>();
        }

        var kind = r.ConversationKind!;
        if (!await CanAccessAsync(kind, r.ConversationId, r.ActorId, true, ct))
        {
            return Missing<ConversationLocationSettingDto>();
        }

        var session = await db.ConversationLocationSessions.AsNoTracking()
            .SingleOrDefaultAsync(s => s.ConversationKind == kind
                && s.ConversationId == r.ConversationId
                && s.UserId == r.ActorId, ct);

        if (session is not null)
        {
            return Result.Success(new ConversationLocationSettingDto(
                kind, r.ConversationId, session.Enabled, session.UpdatedAtUtc, session.SessionVersion));
        }

        if (kind == LocationShare.TravelGroup)
        {
            var member = await db.GroupMembers.AsNoTracking()
                .Where(m => m.GroupId == r.ConversationId && m.UserId == r.ActorId && m.Status == GroupMemberStatus.Active)
                .Select(m => new { m.LocationSharingEnabled, m.LocationSharingUpdatedAtUtc })
                .SingleOrDefaultAsync(ct);
            if (member is not null)
            {
                var version = member.LocationSharingEnabled
                    ? member.LocationSharingUpdatedAtUtc?.UtcTicks.ToString(CultureInfo.InvariantCulture)
                    : null;
                return Result.Success(new ConversationLocationSettingDto(
                    kind, r.ConversationId, member.LocationSharingEnabled, member.LocationSharingUpdatedAtUtc, version));
            }
        }

        return Result.Success(new ConversationLocationSettingDto(kind, r.ConversationId, false, null, null));
    }

    public Task<Result<ConversationLocationSettingDto>> Handle(UpdateConversationLocationSetting r, CancellationToken ct)
    {
        if (r.ConversationId <= 0 || !IsValidKind(r.ConversationKind))
        {
            return Task.FromResult(Invalid<ConversationLocationSettingDto>("Valid conversation kind and ID are required."));
        }

        var kind = r.ConversationKind!;
        return db.ExecuteInSerializableResultTransactionAsync(async token =>
        {
            if (!await IsActiveUserAsync(r.ActorId, token))
            {
                return Forbidden<ConversationLocationSettingDto>();
            }

            if (!await CanAccessAsync(kind, r.ConversationId, r.ActorId, true, token))
            {
                return Missing<ConversationLocationSettingDto>();
            }

            var now = clock.UtcNow;
            var session = await db.ConversationLocationSessions
                .SingleOrDefaultAsync(s => s.ConversationKind == kind
                    && s.ConversationId == r.ConversationId
                    && s.UserId == r.ActorId, token);
            if (session is null)
            {
                session = ConversationLocationSession.Create(kind, r.ConversationId, r.ActorId, r.Enabled, now);
                db.ConversationLocationSessions.Add(session);
            }
            else
            {
                session.SetEnabled(r.Enabled, now);
            }

            if (kind == LocationShare.TravelGroup)
            {
                var member = await db.GroupMembers.FirstOrDefaultAsync(m =>
                    m.GroupId == r.ConversationId && m.UserId == r.ActorId && m.Status == GroupMemberStatus.Active, token);
                if (member is not null)
                {
                    member.SetLocationSharing(r.Enabled, now);
                    if (!r.Enabled)
                    {
                        var oldGroupLocations = await db.GroupLocations
                            .Where(l => l.GroupId == r.ConversationId && l.UserId == r.ActorId)
                            .ToListAsync(token);
                        db.GroupLocations.RemoveRange(oldGroupLocations);
                    }
                }
            }

            await db.SaveChangesAsync(token);
            return Result.Success(new ConversationLocationSettingDto(
                kind, r.ConversationId, session.Enabled, session.UpdatedAtUtc, session.SessionVersion));
        }, ct);
    }

    public Task<Result<ConversationLocationItemDto>> Handle(PublishConversationLocation r, CancellationToken ct)
    {
        if (r.ConversationId <= 0 || !IsValidKind(r.ConversationKind)
            || !IsValidCoords(r.Latitude, r.Longitude) || string.IsNullOrWhiteSpace(r.SessionVersion))
        {
            return Task.FromResult(Invalid<ConversationLocationItemDto>("Valid conversation, coordinates, and sessionVersion are required."));
        }

        var kind = r.ConversationKind!;
        return db.ExecuteInSerializableResultTransactionAsync(async token =>
        {
            var actor = await db.Users.AsNoTracking()
                .Where(u => u.Id == r.ActorId && u.Status == AccountStatus.Active)
                .Select(u => new { u.Id, u.FullName })
                .SingleOrDefaultAsync(token);
            if (actor is null) return Forbidden<ConversationLocationItemDto>();

            if (!await CanAccessAsync(kind, r.ConversationId, r.ActorId, true, token))
            {
                return Missing<ConversationLocationItemDto>();
            }

            var session = await db.ConversationLocationSessions
                .SingleOrDefaultAsync(s => s.ConversationKind == kind
                    && s.ConversationId == r.ConversationId
                    && s.UserId == r.ActorId, token);

            if (session is null || !session.Enabled)
            {
                return Result.Failure<ConversationLocationItemDto>(
                    LocationShareErrors.Conflict,
                    "Enable location sharing before publishing a position.");
            }

            if (!string.Equals(session.SessionVersion, r.SessionVersion, StringComparison.Ordinal))
            {
                return Result.Failure<ConversationLocationItemDto>(
                    LocationShareErrors.Conflict,
                    "This location-sharing session has expired. Refresh before sending another position.");
            }

            var now = clock.UtcNow;
            session.PublishPosition(r.Latitude, r.Longitude, now);

            if (kind == LocationShare.TravelGroup)
            {
                var oldGroupLocations = await db.GroupLocations
                    .Where(l => l.GroupId == r.ConversationId && l.UserId == r.ActorId)
                    .ToListAsync(token);
                db.GroupLocations.RemoveRange(oldGroupLocations);
                db.GroupLocations.Add(GroupLocation.Create(r.ConversationId, r.ActorId, r.Latitude, r.Longitude, now));
            }

            await db.SaveChangesAsync(token);
            return Result.Success(new ConversationLocationItemDto(
                actor.Id, actor.FullName, r.Latitude, r.Longitude, now));
        }, ct);
    }

    public async Task<Result<ConversationLocationsDto>> Handle(GetConversationLocations r, CancellationToken ct)
    {
        if (r.ConversationId <= 0 || !IsValidKind(r.ConversationKind))
        {
            return Invalid<ConversationLocationsDto>("Valid conversation kind and ID are required.");
        }

        if (!await IsActiveUserAsync(r.ActorId, ct))
        {
            return Forbidden<ConversationLocationsDto>();
        }

        var kind = r.ConversationKind!;
        if (!await CanAccessAsync(kind, r.ConversationId, r.ActorId, true, ct))
        {
            return Missing<ConversationLocationsDto>();
        }

        var participants = await GetActiveParticipantIdsAsync(kind, r.ConversationId, ct);
        if (participants.Count == 0)
        {
            return Result.Success(new ConversationLocationsDto(kind, r.ConversationId, []));
        }

        var cutoff = clock.UtcNow - FreshnessWindow;
        var sessionRows = await db.ConversationLocationSessions.AsNoTracking()
            .Where(s => s.ConversationKind == kind
                && s.ConversationId == r.ConversationId
                && s.Enabled
                && participants.Contains(s.UserId)
                && s.Latitude.HasValue
                && s.Longitude.HasValue
                && s.RecordedAtUtc.HasValue
                && s.RecordedAtUtc.Value >= cutoff
                && s.RecordedAtUtc.Value >= s.UpdatedAtUtc)
            .ToListAsync(ct);

        var byUser = new Dictionary<long, (decimal Lat, decimal Lng, DateTimeOffset RecordedAtUtc)>();
        foreach (var row in sessionRows)
        {
            byUser[row.UserId] = (row.Latitude!.Value, row.Longitude!.Value, row.RecordedAtUtc!.Value);
        }

        // Merge any fresh TravelGroup locations published via legacy GroupLocationsController.
        if (kind == LocationShare.TravelGroup)
        {
            var legacyRows = await db.GroupLocations.AsNoTracking()
                .Where(l => l.GroupId == r.ConversationId
                    && participants.Contains(l.UserId)
                    && l.RecordedAtUtc >= cutoff
                    && db.GroupMembers.Any(m => m.GroupId == r.ConversationId
                        && m.UserId == l.UserId
                        && m.Status == GroupMemberStatus.Active
                        && m.LocationSharingEnabled
                        && m.LocationSharingUpdatedAtUtc.HasValue
                        && l.RecordedAtUtc >= m.LocationSharingUpdatedAtUtc.Value))
                .OrderByDescending(l => l.RecordedAtUtc)
                .ToListAsync(ct);
            foreach (var row in legacyRows)
            {
                if (!byUser.TryGetValue(row.UserId, out var current) || row.RecordedAtUtc > current.RecordedAtUtc)
                {
                    byUser[row.UserId] = (row.Latitude, row.Longitude, row.RecordedAtUtc);
                }
            }
        }

        if (byUser.Count == 0)
        {
            return Result.Success(new ConversationLocationsDto(kind, r.ConversationId, []));
        }

        var userIds = byUser.Keys.ToArray();
        var names = await db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var items = byUser
            .OrderBy(entry => entry.Key)
            .Select(entry => new ConversationLocationItemDto(
                entry.Key,
                names.GetValueOrDefault(entry.Key, "Thành viên"),
                entry.Value.Lat,
                entry.Value.Lng,
                entry.Value.RecordedAtUtc))
            .ToArray();

        return Result.Success(new ConversationLocationsDto(kind, r.ConversationId, items));
    }

    public async Task<Result> Handle(ClearConversationLocation r, CancellationToken ct)
    {
        if (r.ConversationId <= 0 || !IsValidKind(r.ConversationKind))
        {
            return Result.Failure(LocationShareErrors.Invalid, "Valid conversation kind and ID are required.");
        }

        if (!await IsActiveUserAsync(r.ActorId, ct))
        {
            return Result.Failure(LocationShareErrors.Forbidden, "An Active account is required.");
        }

        var kind = r.ConversationKind!;
        if (!await CanAccessAsync(kind, r.ConversationId, r.ActorId, false, ct))
        {
            return Result.Failure(LocationShareErrors.NotFound, "Conversation not found.");
        }

        var session = await db.ConversationLocationSessions
            .SingleOrDefaultAsync(s => s.ConversationKind == kind
                && s.ConversationId == r.ConversationId
                && s.UserId == r.ActorId, ct);
        session?.ClearPosition();

        if (kind == LocationShare.TravelGroup)
        {
            var oldGroupLocations = await db.GroupLocations
                .Where(l => l.GroupId == r.ConversationId && l.UserId == r.ActorId)
                .ToListAsync(ct);
            db.GroupLocations.RemoveRange(oldGroupLocations);
        }

        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}
