using FluentAssertions;

namespace TripMate.Api.IntegrationTests.Infrastructure;

/// <summary>UC-10 fill prompt: the migration adds fill_prompt_closed (default 0) and the rollback drops it.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class FillPromptClosedMigrationSqlServerTests
{
    private const string MigrationFile = "20261214_uc10_fill_prompt_closed.sql";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_OnExistingRows_LeavesThePromptOpen_AndIsSafeToRerun()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await database.ExecuteScriptAsync(RollbackPath());
        var travelerId = await InsertTravelerAsync(database);
        var requestId = await InsertRequestAsync(database, travelerId);

        await database.ExecuteScriptAsync(MigrationPath());
        await database.ExecuteScriptAsync(MigrationPath());

        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM planning.SchedulingRequests
            WHERE request_id = {requestId} AND fill_prompt_closed = 0;
            """)).Should().Be(1);
        var newRequestId = await InsertRequestAsync(database, travelerId);
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM planning.SchedulingRequests
            WHERE request_id = {newRequestId} AND fill_prompt_closed = 0;
            """)).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rollback_DropsTheColumn_KeepsTheRows_AndIsSafeToRerun()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await InsertTravelerAsync(database);
        var requestId = await InsertRequestAsync(database, travelerId);
        await database.ExecuteNonQueryAsync(
            $"UPDATE planning.SchedulingRequests SET fill_prompt_closed = 1 WHERE request_id = {requestId};");

        await database.ExecuteScriptAsync(RollbackPath());
        await database.ExecuteScriptAsync(RollbackPath());

        (await database.ExecuteScalarAsync<int>($"""
            SELECT CASE WHEN COL_LENGTH(N'planning.SchedulingRequests', N'fill_prompt_closed') IS NULL
                AND OBJECT_ID(N'planning.DF_SchedulingRequests_FillPromptClosed') IS NULL
                AND EXISTS (SELECT 1 FROM planning.SchedulingRequests WHERE request_id = {requestId})
                THEN 1 ELSE 0 END;
            """)).Should().Be(1);
    }

    private static Task<long> InsertTravelerAsync(SqlServerTestDatabase database) =>
        database.ExecuteScalarAsync<long>($"""
            INSERT dbo.Users(role, email, full_name)
            VALUES ('Traveler', N'fill-{Guid.NewGuid():N}@example.com', N'Fill Traveler');
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);

    // Names no fill_prompt_closed value, so the same insert works before and after the migration.
    private static Task<long> InsertRequestAsync(SqlServerTestDatabase database, long travelerId) =>
        database.ExecuteScalarAsync<long>($"""
            INSERT planning.SchedulingRequests(
                traveler_user_id, idempotency_key, request_hash, start_at, start_latitude, start_longitude,
                destination_latitude, destination_longitude, available_minutes, search_radius_km)
            VALUES (
                {travelerId}, NEWID(), REPLICATE('a', 64), '2027-01-10T01:00:00', 16.06, 108.22,
                16.06, 108.22, 480, 10);
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);

    private static string MigrationPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), MigrationFile);

    private static string RollbackPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), "rollback", MigrationFile);
}