using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using Xunit;

namespace TripMate.Api.IntegrationTests.Authentication;

/// <summary>SRS BR-11 (DF-009): the failed-login counter is one atomic UPDATE on dbo.Users, so
/// concurrent wrong passwords against the migrated schema never lose a count.</summary>
public sealed class LoginLockoutSqlServerTests
{
    private static readonly DateTimeOffset LockoutEnd = new(2026, 11, 29, 8, 15, 0, TimeSpan.Zero);

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task RecordFailedLogin_FourthAttemptCountsAndFifthLocksAndRestartsCounter()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var userId = await SeedUserAsync(database);

        await using (var context = database.CreateDbContext())
        {
            for (var attempt = 1; attempt <= 4; attempt++)
                (await context.RecordFailedLoginAsync(userId, 5, LockoutEnd, CancellationToken.None)).Should().BeNull();
            (await context.Users.AsNoTracking().SingleAsync(u => u.Id == userId)).FailedLoginAttempts.Should().Be(4);

            (await context.RecordFailedLoginAsync(userId, 5, LockoutEnd, CancellationToken.None)).Should().Be(LockoutEnd);
        }

        await using var verification = database.CreateDbContext();
        var user = await verification.Users.SingleAsync(u => u.Id == userId);
        user.FailedLoginAttempts.Should().Be(0);
        user.LockoutEndUtc.Should().Be(LockoutEnd);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task RecordFailedLogin_ConcurrentAttemptsAreAllCounted()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var userId = await SeedUserAsync(database);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var context = database.CreateDbContext();
            await context.RecordFailedLoginAsync(userId, 5, LockoutEnd, CancellationToken.None);
        }));

        await using var verification = database.CreateDbContext();
        (await verification.Users.SingleAsync(u => u.Id == userId)).FailedLoginAttempts.Should().Be(4);
    }

    private static async Task<long> SeedUserAsync(SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var user = new User
        {
            Email = "lockout@example.com",
            FullName = "Lockout User",
            PasswordHash = "hash",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
            CreatedAtUtc = LockoutEnd.AddDays(-1),
            UpdatedAtUtc = LockoutEnd.AddDays(-1),
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user.Id;
    }
}