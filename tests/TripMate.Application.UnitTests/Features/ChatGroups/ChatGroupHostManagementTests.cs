using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.ChatGroups;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.ChatGroups;

public sealed class ChatGroupHostManagementTests
{
    private static async Task<TestDbContext> SeedAsync()
    {
        var db = TestDbContext.Create();
        db.Users.AddRange(
            new User { Id = 1, FullName = "Host", Status = AccountStatus.Active },
            new User { Id = 2, FullName = "Member Two", Status = AccountStatus.Active },
            new User { Id = 3, FullName = "Member Three", Status = AccountStatus.Active },
            new User { Id = 4, FullName = "Member Four", Status = AccountStatus.Active },
            new User { Id = 5, FullName = "Outsider", Status = AccountStatus.Active },
            new User { Id = 6, FullName = "Locked User", Status = AccountStatus.Locked });
        await db.SaveChangesAsync(default);
        return db;
    }

    [Fact]
    public async Task Rename_RequiresActiveHost_TrimsName_AndPreservesInitialCreationReplay()
    {
        await using var db = await SeedAsync();
        var handlers = new ChatGroupHandlers(db, new FakeDateTimeProvider());
        var createKey = Guid.NewGuid();
        var created = await handlers.Handle(new CreateChatGroup(1, "Original Name", [2, 3], createKey), default);
        Assert.True(created.IsSuccess);
        var groupId = created.Value.GroupId;

        Assert.Equal(ChatGroupErrors.Forbidden, (await handlers.Handle(new RenameChatGroup(2, groupId, "Nope"), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.NotFound, (await handlers.Handle(new RenameChatGroup(5, groupId, "Nope"), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.Forbidden, (await handlers.Handle(new RenameChatGroup(6, groupId, "Nope"), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.Invalid, (await handlers.Handle(new RenameChatGroup(1, groupId, "   "), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.Invalid, (await handlers.Handle(new RenameChatGroup(1, groupId, new string('x', ChatGroup.MaxNameLength + 1)), default)).ErrorCode);

        var renamed = await handlers.Handle(new RenameChatGroup(1, groupId, "  Renamed Team  "), default);
        Assert.True(renamed.IsSuccess);
        Assert.Equal("Renamed Team", renamed.Value.GroupName);
        Assert.False(renamed.Value.IsClosed);

        // Creation replay still compares immutable InitialGroupName and returns current GroupName.
        var replay = await handlers.Handle(new CreateChatGroup(1, "Original Name", [3, 2], createKey), default);
        Assert.True(replay.IsSuccess);
        Assert.Equal(groupId, replay.Value.GroupId);
        Assert.Equal("Renamed Team", replay.Value.GroupName);

        var replayConflict = await handlers.Handle(new CreateChatGroup(1, "Renamed Team", [2, 3], createKey), default);
        Assert.Equal(ChatGroupErrors.Conflict, replayConflict.ErrorCode);
    }

    [Fact]
    public async Task Kick_EnforcesHostRules_AndDistinguishesRemovedFromAbsentMember()
    {
        await using var db = await SeedAsync();
        var handlers = new ChatGroupHandlers(db, new FakeDateTimeProvider());
        var groupId = (await handlers.Handle(new CreateChatGroup(1, "Kick Group", [2, 3, 4], Guid.NewGuid()), default)).Value.GroupId;

        Assert.Equal(ChatGroupErrors.Forbidden, (await handlers.Handle(new KickChatGroupMember(2, groupId, 3), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.NotFound, (await handlers.Handle(new KickChatGroupMember(5, groupId, 3), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.Invalid, (await handlers.Handle(new KickChatGroupMember(1, groupId, 1), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.Invalid, (await handlers.Handle(new KickChatGroupMember(1, groupId, 0), default)).ErrorCode);

        var removed = await handlers.Handle(new KickChatGroupMember(1, groupId, 4), default);
        Assert.True(removed.IsSuccess);
        Assert.True(removed.Value);
        Assert.False(await db.ChatGroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == 4));

        // Repeat kick of an already absent user succeeds idempotently with Value=false (suppresses SignalR notify).
        var absent = await handlers.Handle(new KickChatGroupMember(1, groupId, 4), default);
        Assert.True(absent.IsSuccess);
        Assert.False(absent.Value);

        var outsiderKick = await handlers.Handle(new KickChatGroupMember(1, groupId, 5), default);
        Assert.True(outsiderKick.IsSuccess);
        Assert.False(outsiderKick.Value);
    }

    [Fact]
    public async Task Dissolve_RetainsHistoryAndMembers_BlocksMutations_AndReplaysPriorLeaveReceipt()
    {
        await using var db = await SeedAsync();
        var handlers = new ChatGroupHandlers(db, new FakeDateTimeProvider());
        var groupId = (await handlers.Handle(new CreateChatGroup(1, "Archive Group", [2, 3, 4], Guid.NewGuid()), default)).Value.GroupId;

        var msg = (await handlers.Handle(new SendChatGroupMessage(1, groupId, "Before close", Guid.NewGuid()), default)).Value;

        // Member 4 leaves before dissolution so we can verify durable leave replay survives dissolution.
        var leaveCommand = new LeaveChatGroup(4, groupId, Guid.NewGuid(), null);
        var priorLeave = await handlers.Handle(leaveCommand, default);
        Assert.True(priorLeave.IsSuccess);

        Assert.Equal(ChatGroupErrors.Forbidden, (await handlers.Handle(new DissolveChatGroup(2, groupId), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.NotFound, (await handlers.Handle(new DissolveChatGroup(5, groupId), default)).ErrorCode);

        var dissolved = await handlers.Handle(new DissolveChatGroup(1, groupId), default);
        Assert.True(dissolved.IsSuccess);
        Assert.True((await handlers.Handle(new DissolveChatGroup(1, groupId), default)).IsSuccess);

        // Members and message history remain readable; canReceiveHost is false for every member.
        var listed = await handlers.Handle(new ListChatGroups(2), default);
        Assert.True(listed.IsSuccess);
        var conversation = Assert.Single(listed.Value.Items);
        Assert.True(conversation.IsClosed);
        Assert.Equal(3, conversation.MemberCount);

        var members = await handlers.Handle(new GetChatGroupMembers(2, groupId), default);
        Assert.True(members.IsSuccess);
        Assert.True(members.Value.IsClosed);
        Assert.Equal(3, members.Value.MemberCount);
        Assert.All(members.Value.Members, member => Assert.False(member.CanReceiveHost));

        var messages = await handlers.Handle(new GetChatGroupMessages(2, groupId), default);
        Assert.True(messages.IsSuccess);
        Assert.Single(messages.Value);
        Assert.True((await handlers.Handle(new ReadChatGroup(2, groupId, msg.MessageId), default)).IsSuccess);

        // Mutations are rejected with Conflict when closed.
        Assert.Equal(ChatGroupErrors.Conflict, (await handlers.Handle(new SendChatGroupMessage(1, groupId, "After close", Guid.NewGuid()), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.Conflict, (await handlers.Handle(new RenameChatGroup(1, groupId, "New Name"), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.Conflict, (await handlers.Handle(new KickChatGroupMember(1, groupId, 3), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.Conflict, (await handlers.Handle(new LeaveChatGroup(2, groupId, Guid.NewGuid(), null), default)).ErrorCode);
        Assert.Equal(ChatGroupErrors.Conflict, (await handlers.Handle(new LeaveChatGroup(1, groupId, Guid.NewGuid(), 2), default)).ErrorCode);

        // Prior durable leave receipt still replays without a new mutation.
        var replayedLeave = await handlers.Handle(leaveCommand, default);
        Assert.True(replayedLeave.IsSuccess);
        Assert.Equal(priorLeave.Value, replayedLeave.Value);
    }
}