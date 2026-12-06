using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Admin.UserAccounts;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using Xunit;

namespace TripMate.Application.UnitTests.Features.Admin.UserAccounts;

public sealed class ListUserAccountsQueryHandlerTests
{
    private static TestDbContext Db() =>
        new(new DbContextOptionsBuilder<TestDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task Handle_WhenActorMustChangePassword_ShouldReturnForbidden()
    {
        // P2-TM228-2 (Backend half): a provisioned Staff/Administrator account that has not
        // completed its forced password change must not reach the admin user-account endpoints.
        await using var db = Db();
        db.Users.Add(new User
        {
            Id = 10,
            Role = UserRole.Staff,
            Status = AccountStatus.Active,
            MustChangePassword = true,
            FullName = "Staff pending password change",
            Email = "staff-pending@tm228.test",
        });
        await db.SaveChangesAsync();
        var current = new FakeCurrentUserService { UserId = 10, Role = nameof(UserRole.Staff) };

        var listResult = await new ListUserAccountsQueryHandler(db, current)
            .Handle(new ListUserAccountsQuery(), default);
        var getResult = await new GetUserAccountQueryHandler(db, current, new NoOpAuditFailureRecorder())
            .Handle(new GetUserAccountQuery(20), default);
        var moderateResult = await new ModerateUserAccountCommandHandler(
            db, current, new FakeDateTimeProvider(), new NoOpAuditFailureRecorder(), new NoOpUserUnlockLock())
            .Handle(new ModerateUserAccountCommand(20, Lock: true, Reason: "Violation"), default);

        Assert.True(listResult.IsFailure);
        Assert.Equal(UserAccountErrors.Forbidden, listResult.ErrorCode);
        Assert.True(getResult.IsFailure);
        Assert.Equal(UserAccountErrors.Forbidden, getResult.ErrorCode);
        Assert.True(moderateResult.IsFailure);
        Assert.Equal(UserAccountErrors.Forbidden, moderateResult.ErrorCode);
    }

    [Fact]
    public async Task Handle_WhenActorHasChangedPassword_ShouldSucceed()
    {
        await using var db = Db();
        db.Users.Add(new User
        {
            Id = 10,
            Role = UserRole.Staff,
            Status = AccountStatus.Active,
            MustChangePassword = false,
            FullName = "Staff",
            Email = "staff@tm228.test",
        });
        await db.SaveChangesAsync();
        var handler = new ListUserAccountsQueryHandler(db, new FakeCurrentUserService { UserId = 10, Role = nameof(UserRole.Staff) });

        var result = await handler.Handle(new ListUserAccountsQuery(), default);

        Assert.True(result.IsSuccess, result.ErrorMessage);
    }

    private sealed class NoOpAuditFailureRecorder : IAuditFailureRecorder
    {
        public Task RecordAsync(AuditFailureEvent auditEvent) => Task.CompletedTask;
    }

    private sealed class NoOpUserUnlockLock : IUserUnlockLock
    {
        public Task AcquireAsync(long administratorUserId, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task AcquireTargetUserAsync(long targetUserId, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}