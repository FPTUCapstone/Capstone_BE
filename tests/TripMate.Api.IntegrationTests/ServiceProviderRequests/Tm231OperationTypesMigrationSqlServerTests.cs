using FluentAssertions;

using Microsoft.Data.SqlClient;

using TripMate.Api.IntegrationTests.Infrastructure;

namespace TripMate.Api.IntegrationTests.ServiceProviderRequests;

/// <summary>TM-231 slice D: the idempotency journal accepts provider cancellation and refund operations.</summary>
public sealed class Tm231OperationTypesMigrationSqlServerTests
{
    private const string MigrationFileName = "20261209_tm231_service_operation_types.sql";
    private const int CheckViolation = 547;

    [Fact]
    public async Task MigrationAndRollbackText_AreTransactionalGuardedAndNameTheConstraint()
    {
        var migration = await File.ReadAllTextAsync(MigrationPath());
        var rollback = await File.ReadAllTextAsync(RollbackPath());

        migration.Should().Contain("BEGIN TRANSACTION").And.Contain("COMMIT TRANSACTION")
            .And.Contain("CK_ServiceProviderRequestOperations_Type").And.Contain("'Cancel'").And.Contain("'Refund'");
        migration.Should().NotContain("DROP TABLE");
        rollback.Should().Contain("THROW 51233").And.Contain("BEGIN TRANSACTION").And.Contain("COMMIT TRANSACTION");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_IsIdempotent_AndTheCheckAcceptsExactlyTheFourOperationTypes()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);

        await database.ExecuteScriptAsync(MigrationPath());
        await database.ExecuteScriptAsync(MigrationPath());

        foreach (var type in new[] { "Decision", "Outcome", "Cancel", "Refund" })
            await InsertOperationAsync(database, seed, type);
        var unknown = () => InsertOperationAsync(database, seed, "Other");
        (await unknown.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(CheckViolation);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rollback_RefusesWhileCancelOrRefundRowsExist_ThenRestoresTheNarrowCheck_AndTheMigrationReapplies()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await InsertOperationAsync(database, seed, "Cancel");

        var refused = () => database.ExecuteScriptAsync(RollbackPath());
        (await refused.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(51233);
        await InsertOperationAsync(database, seed, "Refund");

        await database.ExecuteNonQueryAsync("DELETE FROM commercial.ServiceProviderRequestOperations;");
        await database.ExecuteScriptAsync(RollbackPath());
        await database.ExecuteScriptAsync(RollbackPath());

        await InsertOperationAsync(database, seed, "Decision");
        var narrowed = () => InsertOperationAsync(database, seed, "Cancel");
        (await narrowed.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(CheckViolation);

        await database.ExecuteScriptAsync(MigrationPath());
        await InsertOperationAsync(database, seed, "Cancel");
    }

    private static Task InsertOperationAsync(SqlServerTestDatabase database,
        ServiceProviderRequestSqlServerTests.Seed seed, string type) =>
        database.ExecuteNonQueryAsync($"""
            INSERT INTO commercial.ServiceProviderRequestOperations
                (service_booking_id, actor_user_id, idempotency_key, operation_type, request_hash, response_json, created_at)
            VALUES ({seed.BookingId}, {seed.ActorId}, NEWID(), '{type}', REPLICATE('a', 64), '[]', SYSUTCDATETIME());
            """);

    private static string MigrationPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), MigrationFileName);

    private static string RollbackPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), "rollback", MigrationFileName);
}