using FluentAssertions;

using Microsoft.Data.SqlClient;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public sealed class PoiOpeningHoursStatusMigrationSqlServerTests
{
    private const string FileName = "20261222_poi_opening_hours_status.sql";
    private const string ColumnLength = "SELECT COALESCE(COL_LENGTH('catalog.POIs','opening_hours_status'),0)";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Upgrade_IsRepeatable_AndRollbackRemovesTheColumn()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var (upgrade, rollback) = Scripts();

        await database.ExecuteScriptAsync(rollback);
        await database.ExecuteScriptAsync(rollback);
        (await database.ExecuteScalarAsync<int>(ColumnLength)).Should().Be(0);

        await database.ExecuteScriptAsync(upgrade);
        await database.ExecuteScriptAsync(upgrade);
        (await database.ExecuteScalarAsync<int>(ColumnLength)).Should().BeGreaterThan(0);

        var id = await InsertPoiAsync(database, "Opening status default");
        (await StatusAsync(database, id)).Should().Be("Verified");

        Func<Task> invalid = () => database.ExecuteNonQueryAsync(
            $"UPDATE catalog.POIs SET opening_hours_status = 'Maybe' WHERE poi_id = {id}");
        (await invalid.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(547);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Upgrade_MarksOnlySeededPlanningWindowsAsEstimated()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var (upgrade, rollback) = Scripts();
        await database.ExecuteScriptAsync(rollback);

        var bridge = await InsertPoiAsync(database, "Cầu Rồng (Dragon Bridge)", ("05:00", "23:00"));
        var village = await InsertPoiAsync(database, "Làng đá mỹ nghệ Non Nước", ("08:00", "17:30"));
        var editedPark = await InsertPoiAsync(database, "Công viên APEC", ("05:00", "23:00"), ("06:00", "22:00"));
        var beachWithoutHours = await InsertPoiAsync(database, "Bãi biển Mỹ Khê");
        var museum = await InsertPoiAsync(database, "Bảo tàng thử nghiệm", ("05:00", "23:00"));

        await database.ExecuteScriptAsync(upgrade);

        (await StatusAsync(database, bridge)).Should().Be(nameof(OpeningHoursStatus.Estimated));
        (await StatusAsync(database, village)).Should().Be(nameof(OpeningHoursStatus.Estimated));
        (await StatusAsync(database, editedPark)).Should().Be(nameof(OpeningHoursStatus.Verified));
        (await StatusAsync(database, beachWithoutHours)).Should().Be(nameof(OpeningHoursStatus.Verified));
        (await StatusAsync(database, museum)).Should().Be(nameof(OpeningHoursStatus.Verified));
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rerun_KeepsAStatusStaffChanged()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var (upgrade, rollback) = Scripts();
        await database.ExecuteScriptAsync(rollback);
        var bridge = await InsertPoiAsync(database, "Cầu Sông Hàn (Han River Bridge)", ("05:00", "23:00"));
        await database.ExecuteScriptAsync(upgrade);
        await database.ExecuteNonQueryAsync(
            $"UPDATE catalog.POIs SET opening_hours_status = 'Verified' WHERE poi_id = {bridge}");

        await database.ExecuteScriptAsync(upgrade);

        (await StatusAsync(database, bridge)).Should().Be(nameof(OpeningHoursStatus.Verified));
    }

    private static (string Upgrade, string Rollback) Scripts()
    {
        var folder = SqlServerTestDatabase.DefaultMigrationsDirectory();
        return (Path.Combine(folder, FileName), Path.Combine(folder, "rollback", FileName));
    }

    private static Task<string> StatusAsync(SqlServerTestDatabase database, long id) =>
        database.ExecuteScalarAsync<string>($"SELECT opening_hours_status FROM catalog.POIs WHERE poi_id = {id}");

    /// <summary>One open row per window, on Monday, Tuesday, ...</summary>
    private static async Task<long> InsertPoiAsync(
        SqlServerTestDatabase database,
        string name,
        params (string Open, string Close)[] windows)
    {
        var hours = string.Join(
            Environment.NewLine,
            windows.Select((window, index) =>
                $"INSERT catalog.POIOpeningHours(poi_id,day_of_week,open_time,close_time,is_closed) " +
                $"VALUES (@poi,{index + 1},'{window.Open}','{window.Close}',0);"));
        return await database.ExecuteScalarAsync<long>($"""
            INSERT catalog.POICategories(name) VALUES (NEWID());
            INSERT catalog.POIs(category_id,name,latitude,longitude) VALUES (SCOPE_IDENTITY(),N'{name}',16,108);
            DECLARE @poi bigint = SCOPE_IDENTITY();
            {hours}
            INSERT catalog.POIOpeningHours(poi_id,day_of_week,open_time,close_time,is_closed) VALUES (@poi,0,NULL,NULL,1);
            SELECT @poi;
            """);
    }
}
