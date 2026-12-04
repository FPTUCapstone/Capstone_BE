using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;

namespace TripMate.Api.IntegrationTests.Payouts;

/// <summary>QA-P0-TM82-TM106-TM110 (plan Task D1): the row_version column backing
/// PayoutBatch's new concurrency token (Task D2).</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class PayoutBatchRowVersionMigrationSqlServerTests
{
    private static string MigrationPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TripMate.slnx")))
        {
            directory = directory.Parent;
        }
        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Repository not found."),
            "database", "migrations", "20261204_payout_batch_rowversion.sql");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_IsIdempotent_AndColumnExistsWithRowVersionType()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();

        await database.ExecuteScriptAsync(MigrationPath());
        await database.ExecuteScriptAsync(MigrationPath());

        (await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'payment.PayoutBatch') " +
            "AND name = N'row_version';"))
            .Should().Be(1);
        (await database.ExecuteScalarAsync<string>(
            "SELECT TYPE_NAME(user_type_id) FROM sys.columns " +
            "WHERE object_id = OBJECT_ID(N'payment.PayoutBatch') AND name = N'row_version';"))
            .Should().Be("timestamp");
        (await database.ExecuteScalarAsync<int>(
            "SELECT is_nullable FROM sys.columns WHERE object_id = OBJECT_ID(N'payment.PayoutBatch') " +
            "AND name = N'row_version';"))
            .Should().Be(0);
    }
}
