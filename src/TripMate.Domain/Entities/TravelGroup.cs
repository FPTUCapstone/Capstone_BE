using TripMate.Domain.Common;
using TripMate.Domain.Constants;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/**
 * [UC-17] Travel Group Entity
 * Maps social.TravelGroups in database/tripmate_schema_v7.sql.
 * Represents a group formed around a shared itinerary with an assigned Host.
 *
 * Properties:
 *   - Id (long): Primary key (group_id).
 *   - ItineraryId (long): Linked itinerary ID (itinerary_id).
 *   - HostUserId (long): ID of the creator/host traveler (host_user_id).
 *   - Name (string?): User-defined group name (max 150 chars).
 *   - CreatedAtUtc (DateTimeOffset): UTC timestamp of creation.
 *   - Status/ClosedAtUtc: Explicit UC-21 group lifecycle.
 */
public class TravelGroup : BaseEntity
{
    private readonly List<GroupMember> _groupMembers = [];
    private readonly List<GroupInvitation> _groupInvitations = [];

    private TravelGroup()
    {
    }

    private TravelGroup(
        long itineraryId,
        long hostUserId,
        string name,
        DateTimeOffset createdAtUtc,
        long? tripId)
    {
        if (tripId is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tripId));
        }

        if (itineraryId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(itineraryId));
        }

        if (hostUserId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(hostUserId));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A travel group name is required.", nameof(name));
        }

        var normalizedName = name.Trim();
        if (normalizedName.Length > 150)
        {
            throw new ArgumentException("A travel group name cannot exceed 150 characters.", nameof(name));
        }

        ItineraryId = itineraryId;
        TripId = tripId;
        HostUserId = hostUserId;
        Name = normalizedName;
        CreatedAtUtc = createdAtUtc;
        Status = TravelGroupStatus.Active;
    }

    private TravelGroup(
        Itinerary itinerary,
        long hostUserId,
        string name,
        DateTimeOffset createdAtUtc)
    {
        ArgumentNullException.ThrowIfNull(itinerary);

        if (hostUserId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(hostUserId));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A travel group name is required.", nameof(name));
        }

        var normalizedName = name.Trim();
        if (normalizedName.Length > 150)
        {
            throw new ArgumentException("A travel group name cannot exceed 150 characters.", nameof(name));
        }

        Itinerary = itinerary;
        ItineraryId = itinerary.Id;
        HostUserId = hostUserId;
        Name = normalizedName;
        CreatedAtUtc = createdAtUtc;
        Status = TravelGroupStatus.Active;
    }

    /// <param name="tripId">The multi-day trip the itinerary is a day of; the group then covers every day.</param>
    public static TravelGroup Create(
        long itineraryId,
        long hostUserId,
        string name,
        DateTimeOffset createdAtUtc,
        long? tripId = null) =>
        new(itineraryId, hostUserId, name, createdAtUtc, tripId);

    /// <summary>
    /// Creates a travel group bound by navigation property to an itinerary created in the same transaction.
    /// </summary>
    public static TravelGroup CreateForItinerary(
        Itinerary itinerary,
        long hostUserId,
        string name,
        DateTimeOffset createdAtUtc) =>
        new(itinerary, hostUserId, name, createdAtUtc);

    public long ItineraryId { get; private set; }

    public long? TripId { get; private set; }

    public Itinerary Itinerary { get; private set; } = null!;

    public long HostUserId { get; private set; }

    public User HostUser { get; private set; } = null!;

    public string Name { get; private set; } = string.Empty;

    public string? AvatarUrl { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public TravelGroupStatus Status { get; private set; }

    public DateTimeOffset? ClosedAtUtc { get; private set; }

    public IReadOnlyCollection<GroupMember> GroupMembers => _groupMembers.AsReadOnly();

    public IReadOnlyCollection<GroupInvitation> GroupInvitations => _groupInvitations.AsReadOnly();

    public void Rename(string name)
    {
        if (Status != TravelGroupStatus.Active || ClosedAtUtc is not null)
        {
            throw new InvalidOperationException("Only an active travel group can be renamed.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var normalizedName = name.Trim();
        if (normalizedName.Length > TravelGroupConstants.MaxGroupNameLength)
        {
            throw new ArgumentException("A travel group name cannot exceed 150 characters.", nameof(name));
        }

        Name = normalizedName;
    }

    public void SetAvatarUrl(string? avatarUrl)
    {
        if (Status != TravelGroupStatus.Active || ClosedAtUtc is not null)
        {
            throw new InvalidOperationException("Only an active travel group can update its avatar.");
        }

        if (string.IsNullOrWhiteSpace(avatarUrl))
        {
            AvatarUrl = null;
            return;
        }

        var normalized = avatarUrl.Trim();
        if (normalized.Length > 500)
        {
            throw new ArgumentException("A travel group avatar URL cannot exceed 500 characters.", nameof(avatarUrl));
        }

        AvatarUrl = normalized;
    }

    public void Close(DateTimeOffset closedAtUtc)
    {
        if (Status != TravelGroupStatus.Active)
        {
            throw new InvalidOperationException("Only an active travel group can be closed.");
        }

        if (_groupMembers.Any(member => member.Status == GroupMemberStatus.Active))
        {
            throw new InvalidOperationException("An active member must leave before the travel group can close.");
        }

        Status = TravelGroupStatus.Closed;
        ClosedAtUtc = closedAtUtc;
    }

    public void TransferHostTo(GroupMember successor)
    {
        ArgumentNullException.ThrowIfNull(successor);
        if (Status != TravelGroupStatus.Active
            || !ReferenceEquals(successor.TravelGroup, this)
            || !_groupMembers.Contains(successor)
            || successor.Status != GroupMemberStatus.Active
            || successor.UserId == HostUserId)
        {
            throw new InvalidOperationException("The successor must be another active member of this open group.");
        }

        HostUserId = successor.UserId;
    }

    public void AddMember(GroupMember member)
    {
        ArgumentNullException.ThrowIfNull(member);

        if (!ReferenceEquals(member.TravelGroup, this))
        {
            throw new ArgumentException("The member belongs to a different travel group.", nameof(member));
        }

        if (_groupMembers.Any(existing => existing.UserId == member.UserId))
        {
            throw new InvalidOperationException("A user cannot be added to the same travel group twice.");
        }

        _groupMembers.Add(member);
    }

}