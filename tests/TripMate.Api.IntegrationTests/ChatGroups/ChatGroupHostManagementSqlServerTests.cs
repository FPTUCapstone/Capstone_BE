using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;

namespace TripMate.Api.IntegrationTests.ChatGroups;

[Collection(nameof(TripMateApiFactory))]
public sealed class ChatGroupHostManagementSqlServerTests
{
    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task HostManagementAndPeer20261128Migrations_BackfillAndApplyIdempotentlyInAlphabeticalOrder()
    {
        var migrationsDir = Path.Combine(AppContext.BaseDirectory, "Database", "migrations");
        var baseChatGroupsScript = Path.Combine(migrationsDir, "20261127_add_chat_groups.sql");
        var ordered20261128Scripts = new[]
        {
            "20261128_add_chat_group_host_management.sql",
            "20261128_add_chat_group_leave.sql",
            "20261128_add_itinerary_shares.sql",
        }
        .OrderBy(name => name, StringComparer.Ordinal)
        .Select(name => Path.Combine(migrationsDir, name))
        .ToArray();

        File.Exists(baseChatGroupsScript).Should().BeTrue();
        ordered20261128Scripts.Should().OnlyContain(path => File.Exists(path));

        await using var database = await SqlServerTestDatabase.CreateEmptyAsync();

        // Provision only dbo.Users + pre-20261128 social.ChatGroups schema so backfill runs on real legacy rows.
        await database.ExecuteNonQueryAsync("""
            CREATE TABLE dbo.Users (
                user_id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Users PRIMARY KEY
            );
            SET IDENTITY_INSERT dbo.Users ON;
            INSERT INTO dbo.Users (user_id) VALUES (10), (20), (30);
            SET IDENTITY_INSERT dbo.Users OFF;
            """);
        await database.ExecuteScriptAsync(baseChatGroupsScript);

        var legacyRequestId = Guid.NewGuid();
        await database.ExecuteNonQueryAsync($"""
            INSERT INTO social.ChatGroups (group_name, host_user_id, client_request_id, created_at)
            VALUES (N'Legacy Squad', 10, '{legacyRequestId:D}', '2026-11-27T12:00:00');
            DECLARE @gid bigint = SCOPE_IDENTITY();
            INSERT INTO social.ChatGroupMembers (group_id, user_id, read_through_message_id)
            VALUES (@gid, 10, 0), (@gid, 20, 0), (@gid, 30, 0);
            """);

        // Pass 1: apply 20261128 migrations in alphabetical order.
        foreach (var script in ordered20261128Scripts)
        {
            await database.ExecuteScriptAsync(script);
        }

        (await database.ExecuteScalarAsync<string>(
            "SELECT initial_group_name FROM social.ChatGroups WHERE group_id = 1"))
            .Should().Be("Legacy Squad");
        (await database.ExecuteScalarAsync<bool>(
            "SELECT is_closed FROM social.ChatGroups WHERE group_id = 1"))
            .Should().BeFalse();
        (await database.ExecuteScalarAsync<long>(
            "SELECT created_by_user_id FROM social.ChatGroups WHERE group_id = 1"))
            .Should().Be(10L);
        (await database.ExecuteScalarAsync<string>(
            "SELECT initial_member_user_ids FROM social.ChatGroups WHERE group_id = 1"))
            .Should().Be("10,20,30");
        (await database.ExecuteScalarAsync<int>(
            "SELECT CASE WHEN OBJECT_ID(N'social.ItineraryShares', N'U') IS NOT NULL THEN 1 ELSE 0 END"))
            .Should().Be(1);

        // Simulate a host rename before rerunning migrations to verify initial_group_name is never overwritten.
        await database.ExecuteNonQueryAsync(
            "UPDATE social.ChatGroups SET group_name = N'Renamed Squad' WHERE group_id = 1;");

        // Pass 2: reapply all three 20261128 migrations in alphabetical order (idempotency).
        foreach (var script in ordered20261128Scripts)
        {
            await database.ExecuteScriptAsync(script);
        }

        (await database.ExecuteScalarAsync<string>(
            "SELECT group_name FROM social.ChatGroups WHERE group_id = 1"))
            .Should().Be("Renamed Squad");
        (await database.ExecuteScalarAsync<string>(
            "SELECT initial_group_name FROM social.ChatGroups WHERE group_id = 1"))
            .Should().Be("Legacy Squad");
        (await database.ExecuteScalarAsync<bool>(
            "SELECT is_closed FROM social.ChatGroups WHERE group_id = 1"))
            .Should().BeFalse();

        // Verify DF_ChatGroups_IsClosed defaults newly inserted rows to 0 when is_closed is omitted.
        var newRequestId = Guid.NewGuid();
        await database.ExecuteNonQueryAsync($"""
            INSERT INTO social.ChatGroups
                (group_name, initial_group_name, host_user_id, created_by_user_id, initial_member_user_ids, client_request_id, created_at)
            VALUES (N'Default Closed Check', N'Default Closed Check', 10, 10, N'10,20,30', '{newRequestId:D}', '2026-11-28T12:00:00');
            """);
        (await database.ExecuteScalarAsync<bool>(
            $"SELECT is_closed FROM social.ChatGroups WHERE client_request_id = '{newRequestId:D}'"))
            .Should().BeFalse();
    }
}