using FluentAssertions;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

/// <summary>UC-52 batch D: the break and special-day tables, their rollbacks and their EF mapping.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class PoiOpeningBreaksAndExceptionsMigrationSqlServerTests
{
    private const string Breaks = "20261222_poi_opening_breaks.sql";
    private const string Exceptions = "20261222_poi_opening_exceptions.sql";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Upgrades_AreRepeatable_AndRollbacksRemoveTheTables()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var folder = SqlServerTestDatabase.DefaultMigrationsDirectory();
        foreach (var file in new[] { Breaks, Exceptions })
        {
            await database.ExecuteScriptAsync(Path.Combine(folder, "rollback", file));
            await database.ExecuteScriptAsync(Path.Combine(folder, "rollback", file));
            await database.ExecuteScriptAsync(Path.Combine(folder, file));
            await database.ExecuteScriptAsync(Path.Combine(folder, file));
        }

        (await database.ExecuteScalarAsync<int>(
            "SELECT CASE WHEN OBJECT_ID('catalog.POIOpeningBreaks') IS NULL THEN 0 ELSE 1 END")).Should().Be(1);
        (await database.ExecuteScalarAsync<int>(
            "SELECT CASE WHEN OBJECT_ID('catalog.POIOpeningExceptions') IS NULL THEN 0 ELSE 1 END")).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Constraints_RejectInvalidRows()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var (poi, user) = await SeedAsync(database);

        Func<Task> inverted = () => database.ExecuteNonQueryAsync(
            $"INSERT catalog.POIOpeningBreaks(poi_id,day_of_week,break_start,break_end) VALUES ({poi},1,'13:00','12:00')");
        (await inverted.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(547);

        Func<Task> closedWithTimes = () => database.ExecuteNonQueryAsync($"""
            INSERT catalog.POIOpeningExceptions(poi_id,exception_date,is_closed,open_time,close_time,updated_by_id,updated_at_utc)
            VALUES ({poi},'2027-02-06',1,'08:00','10:00',{user},SYSUTCDATETIME())
            """);
        (await closedWithTimes.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(547);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task EfMapping_RoundTripsBreaksAndSpecialDays()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var (poiId, userId) = await SeedAsync(database);
        await database.ExecuteNonQueryAsync($"""
            INSERT catalog.POIOpeningHours(poi_id,day_of_week,open_time,close_time,is_closed) VALUES ({poiId},2,'07:30','17:00',0);
            INSERT catalog.POIOpeningBreaks(poi_id,day_of_week,break_start,break_end) VALUES ({poiId},2,'11:30','13:30');
            INSERT catalog.POIOpeningExceptions(poi_id,exception_date,is_closed,open_time,close_time,note,updated_by_id,updated_at_utc)
            VALUES ({poiId},'2027-02-06',1,NULL,NULL,N'Tết',{userId},SYSUTCDATETIME());
            """);

        await using var db = database.CreateDbContext();
        var poi = await db.PointsOfInterest
            .Include(item => item.OpeningHours)
            .Include(item => item.OpeningBreaks)
            .Include(item => item.OpeningExceptions)
            .SingleAsync(item => item.Id == poiId);

        poi.OpeningBreaks.Should().ContainSingle(pause => pause.BreakStart == new TimeOnly(11, 30));
        poi.OpeningExceptions.Should().ContainSingle(day => day.Date == new DateOnly(2027, 2, 6) && day.Note == "Tết");
        poi.OpeningIntervalsOn(new DateOnly(2027, 2, 6))!.Value.Count.Should().Be(0);
    }

    private static async Task<(long Poi, long User)> SeedAsync(SqlServerTestDatabase database)
    {
        var user = await database.ExecuteScalarAsync<long>("""
            INSERT dbo.Users(role,email,full_name) VALUES ('Staff', NEWID(), 'Hours test');
            SELECT CAST(SCOPE_IDENTITY() AS bigint);
            """);
        var poi = await database.ExecuteScalarAsync<long>("""
            INSERT catalog.POICategories(name) VALUES (NEWID());
            INSERT catalog.POIs(category_id,name,latitude,longitude) VALUES (SCOPE_IDENTITY(),N'Bảo tàng thử',16,108);
            SELECT CAST(SCOPE_IDENTITY() AS bigint);
            """);
        return (poi, user);
    }
}