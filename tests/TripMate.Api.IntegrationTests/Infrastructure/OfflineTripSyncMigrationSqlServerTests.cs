using FluentAssertions;

using Microsoft.Data.SqlClient;

namespace TripMate.Api.IntegrationTests.Infrastructure;

/// <summary>UC-70: spec section 5, the additive migration of the v7 offline sync inbox.</summary>
public sealed class OfflineTripSyncMigrationSqlServerTests
{
    private const string MigrationFileName = "20261129_uc70_offline_trip_data_sync.sql";

    private const string HostileSetOptions = """
        SET ANSI_NULLS OFF;
        SET ANSI_PADDING OFF;
        SET ANSI_WARNINGS OFF;
        SET ARITHABORT OFF;
        SET CONCAT_NULL_YIELDS_NULL OFF;
        SET QUOTED_IDENTIFIER OFF;
        SET NUMERIC_ROUNDABORT ON;
        """;

    [Fact]
    public async Task MigrationText_IsIdempotentTransactionalAndNamesTheContractObjects()
    {
        var migration = await File.ReadAllTextAsync(GetMigrationPath());

        migration.Should().Contain("BEGIN TRANSACTION");
        migration.Should().Contain("COMMIT TRANSACTION");
        migration.Should().Contain("SET QUOTED_IDENTIFIER ON");
        migration.Should().Contain("COL_LENGTH(N'trip.OfflineSyncItems', N'traveler_user_id') IS NULL");
        migration.Should().Contain("UX_OfflineSyncItems_Traveler_ClientRecord");
        migration.Should().Contain("IX_OfflineSyncItems_Conflicts");
        migration.Should().Contain("CK_OfflineSyncItems_Outcome");
        migration.Should().Contain("FK_OfflineSyncBatches_Session");
        migration.Should().NotContain("DROP ", "the forward migration never drops anything");
        migration.Should().NotContain("UPDATE ", "no existing row is rewritten");
        migration.Should().NotContainEquivalentOf("latitude");
        migration.Should().NotContainEquivalentOf("longitude");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task SeedStyleRows_SurviveTheMigrationRunTwiceUnderHostileSetOptions()
    {
        await using var database = await SqlServerTestDatabase.CreateEmptyAsync();
        await ApplySchemaV7Async(database);
        await SeedLegacyRowsAsync(database);

        var migration = await File.ReadAllTextAsync(GetMigrationPath());
        await database.ExecuteNonQueryAsync(HostileSetOptions + Environment.NewLine + migration);
        await database.ExecuteScriptAsync(GetMigrationPath());

        (await database.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM trip.OfflineSyncBatches;")).Should().Be(2);
        (await database.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM trip.OfflineSyncItems;")).Should().Be(3);
        (await database.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM trip.OfflineSyncItems
            WHERE client_record_id IN (N'OB01-004', N'OB02-004')
              AND traveler_user_id IS NULL
              AND record_type IS NULL
              AND outcome IS NULL
              AND local_version IS NULL
              AND conflict_field IS NULL
              AND local_value IS NULL
              AND server_value IS NULL
              AND applied_value IS NULL
              AND resolved_at IS NULL
              AND acknowledged_at IS NULL;
            """)).Should().Be(3);
        (await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM trip.OfflineSyncBatches WHERE session_id IS NULL;")).Should().Be(2);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_AddsTheNullableColumnsWithTheDocumentedTypes()
    {
        await using var database = await SqlServerTestDatabase.CreateEmptyAsync();
        await ApplySchemaV7Async(database);
        await database.ExecuteScriptAsync(GetMigrationPath());

        (await database.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM (VALUES
                (N'trip.OfflineSyncBatches', N'session_id', N'bigint', 8),
                (N'trip.OfflineSyncItems', N'traveler_user_id', N'bigint', 8),
                (N'trip.OfflineSyncItems', N'record_type', N'varchar', 30),
                (N'trip.OfflineSyncItems', N'outcome', N'varchar', 10),
                (N'trip.OfflineSyncItems', N'local_version', N'int', 4),
                (N'trip.OfflineSyncItems', N'conflict_field', N'varchar', 30),
                (N'trip.OfflineSyncItems', N'local_value', N'nvarchar', 400),
                (N'trip.OfflineSyncItems', N'server_value', N'nvarchar', 400),
                (N'trip.OfflineSyncItems', N'applied_value', N'nvarchar', 400),
                (N'trip.OfflineSyncItems', N'resolved_at', N'datetime2', 8),
                (N'trip.OfflineSyncItems', N'acknowledged_at', N'datetime2', 8)
            ) AS expected(table_name, column_name, type_name, max_length)
            INNER JOIN sys.columns AS columns
                ON columns.object_id = OBJECT_ID(expected.table_name)
               AND columns.name = expected.column_name
            INNER JOIN sys.types AS types
                ON types.user_type_id = columns.user_type_id
            WHERE types.name = expected.type_name
              AND columns.max_length = expected.max_length
              AND columns.is_nullable = 1;
            """)).Should().Be(11);

        (await database.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.indexes
            WHERE object_id = OBJECT_ID(N'trip.OfflineSyncItems')
              AND name = N'UX_OfflineSyncItems_Traveler_ClientRecord'
              AND is_unique = 1
              AND has_filter = 1;
            """)).Should().Be(1);
        (await database.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.foreign_keys
            WHERE name = N'FK_OfflineSyncBatches_Session'
              AND parent_object_id = OBJECT_ID(N'trip.OfflineSyncBatches')
              AND delete_referential_action_desc = N'CASCADE';
            """)).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TheIdempotencyIndex_RejectsADuplicateTravelerRecordButAllowsLegacyNullRows()
    {
        await using var database = await SqlServerTestDatabase.CreateEmptyAsync();
        await ApplySchemaV7Async(database);
        await SeedLegacyRowsAsync(database);
        await database.ExecuteScriptAsync(GetMigrationPath());

        // Legacy rows repeat client_record_id values and have no traveler: they stay outside the filter.
        await database.ExecuteNonQueryAsync("""
            INSERT trip.OfflineSyncItems(batch_id, data_type, client_record_id, payload)
            SELECT TOP (1) batch_id, 'Other', N'OB01-004', N'{}' FROM trip.OfflineSyncBatches;
            """);

        var travelerId = await database.ExecuteScalarAsync<long>("SELECT TOP (1) user_id FROM dbo.Users;");
        var batchId = await database.ExecuteScalarAsync<long>("SELECT TOP (1) batch_id FROM trip.OfflineSyncBatches;");
        var insert = $"""
            INSERT trip.OfflineSyncItems(batch_id, data_type, client_record_id, payload, traveler_user_id, outcome)
            VALUES ({batchId}, 'GpsLog', N'r-0001', N'[]', {travelerId}, 'Applied');
            """;
        await database.ExecuteNonQueryAsync(insert);

        Func<Task> duplicate = () => database.ExecuteNonQueryAsync(insert);

        (await duplicate.Should().ThrowAsync<SqlException>())
            .Which.Message.Should().Contain("UX_OfflineSyncItems_Traveler_ClientRecord");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TheOutcomeCheck_RejectsAnUnknownValue()
    {
        await using var database = await SqlServerTestDatabase.CreateEmptyAsync();
        await ApplySchemaV7Async(database);
        await SeedLegacyRowsAsync(database);
        await database.ExecuteScriptAsync(GetMigrationPath());
        var batchId = await database.ExecuteScalarAsync<long>("SELECT TOP (1) batch_id FROM trip.OfflineSyncBatches;");

        Func<Task> bogus = () => database.ExecuteNonQueryAsync($"""
            INSERT trip.OfflineSyncItems(batch_id, data_type, payload, outcome)
            VALUES ({batchId}, 'Other', N'[]', 'Bogus');
            """);

        (await bogus.Should().ThrowAsync<SqlException>())
            .Which.Message.Should().Contain("CK_OfflineSyncItems_Outcome");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rollback_RestoresTheOriginalShapeWhenNoUc70DataExists()
    {
        await using var database = await SqlServerTestDatabase.CreateEmptyAsync();
        await ApplySchemaV7Async(database);
        await SeedLegacyRowsAsync(database);
        await database.ExecuteScriptAsync(GetMigrationPath());

        await database.ExecuteScriptAsync(GetRollbackPath());

        (await database.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.columns
            WHERE object_id IN (OBJECT_ID(N'trip.OfflineSyncBatches'), OBJECT_ID(N'trip.OfflineSyncItems'))
              AND name IN (N'session_id', N'traveler_user_id', N'record_type', N'outcome', N'local_version',
                           N'conflict_field', N'local_value', N'server_value', N'applied_value',
                           N'resolved_at', N'acknowledged_at');
            """)).Should().Be(0);
        (await database.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM trip.OfflineSyncItems;")).Should().Be(3);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rollback_RefusesOnceAnItemBelongsToATraveler()
    {
        await using var database = await SqlServerTestDatabase.CreateEmptyAsync();
        await ApplySchemaV7Async(database);
        await SeedLegacyRowsAsync(database);
        await database.ExecuteScriptAsync(GetMigrationPath());
        var travelerId = await database.ExecuteScalarAsync<long>("SELECT TOP (1) user_id FROM dbo.Users;");
        var batchId = await database.ExecuteScalarAsync<long>("SELECT TOP (1) batch_id FROM trip.OfflineSyncBatches;");
        await database.ExecuteNonQueryAsync($"""
            INSERT trip.OfflineSyncItems(batch_id, data_type, client_record_id, payload, traveler_user_id, outcome)
            VALUES ({batchId}, 'GpsLog', N'r-0001', N'[]', {travelerId}, 'Applied');
            """);

        Func<Task> rollback = () => database.ExecuteScriptAsync(GetRollbackPath());

        (await rollback.Should().ThrowAsync<SqlException>()).Which.Message.Should().Contain("Rollback refused");
        (await database.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM sys.columns
            WHERE object_id = OBJECT_ID(N'trip.OfflineSyncItems') AND name = N'traveler_user_id';
            """)).Should().Be(1);
    }

    private static async Task SeedLegacyRowsAsync(SqlServerTestDatabase database)
    {
        await database.ExecuteNonQueryAsync("""
            INSERT dbo.Users(role, email, full_name)
            VALUES ('Traveler', N'uc70-legacy@example.com', N'UC-70 Legacy');
            DECLARE @userId BIGINT = SCOPE_IDENTITY();

            INSERT trip.OfflineSyncBatches(user_id, device_id, batch_uuid, total_items, success_items, failed_items, status)
            VALUES (@userId, N'uat-device-01', N'c2051cbc-6d79-5e3f-bc37-8094ce000001', 2, 2, 0, 'Completed'),
                   (@userId, N'uat-device-02', N'b1070e7b-c7ef-5eb0-8374-e4a07c000002', 1, 1, 0, 'Completed');

            INSERT trip.OfflineSyncItems(batch_id, data_type, client_record_id, payload, sync_status)
            SELECT batch_id, 'GpsLog', N'OB01-004', N'{"uat": true}', 'Applied'
            FROM trip.OfflineSyncBatches WHERE device_id = N'uat-device-01'
            UNION ALL
            SELECT batch_id, 'TripStateChange', N'OB02-004', N'{"uat": true}', 'Applied'
            FROM trip.OfflineSyncBatches WHERE device_id = N'uat-device-02'
            UNION ALL
            SELECT batch_id, 'Other', N'OB01-004', N'{"uat": true}', 'Failed'
            FROM trip.OfflineSyncBatches WHERE device_id = N'uat-device-01';
            """);
    }

    private static Task ApplySchemaV7Async(SqlServerTestDatabase database) =>
        database.ExecuteScriptAsync(Path.Combine(
            AppContext.BaseDirectory,
            "Database",
            "tripmate_schema_v7.sql"));

    private static string GetMigrationPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), MigrationFileName);

    private static string GetRollbackPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), "rollback", MigrationFileName);
}