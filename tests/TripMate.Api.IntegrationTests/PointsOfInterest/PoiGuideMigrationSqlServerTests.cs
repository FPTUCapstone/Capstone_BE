using FluentAssertions;

using Microsoft.Data.SqlClient;

using TripMate.Api.IntegrationTests.Infrastructure;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public sealed class PoiGuideMigrationSqlServerTests
{
    private const string FileName = "20261215_poi_guide.sql";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task GoogleMaps_RepeatedUpgradeAndRollbackPreserveAdminLinks()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var folder = SqlServerTestDatabase.DefaultMigrationsDirectory();
        const string script = "20261215_poi_google_maps.sql";
        var rollback = Path.Combine(folder, "rollback", script);
        var upgrade = Path.Combine(folder, script);
        await database.ExecuteScriptAsync(rollback);
        await database.ExecuteScriptAsync(rollback);
        (await database.ExecuteScalarAsync<int>("SELECT COALESCE(COL_LENGTH('catalog.POIs','google_maps_url'),0)")).Should().Be(0);
        await database.ExecuteScriptAsync(upgrade);
        await database.ExecuteScriptAsync(upgrade);
        var id = await database.ExecuteScalarAsync<long>("""
            INSERT catalog.POICategories(name) VALUES (NEWID());
            INSERT catalog.POIs(category_id,name,latitude,longitude,google_maps_url,google_place_id)
            VALUES (SCOPE_IDENTITY(),'Test maps',16,108,'https://www.google.com/maps?cid=123','ChIJ123');
            SELECT CAST(SCOPE_IDENTITY() AS bigint);
            """);
        await database.ExecuteScriptAsync(rollback);
        await database.ExecuteScriptAsync(upgrade);
        await using var db = database.CreateDbContext();
        var poi = await db.PointsOfInterest.FindAsync(id);
        poi!.GoogleMapsUrl.Should().Be("https://www.google.com/maps?cid=123");
        poi.GooglePlaceId.Should().Be("ChIJ123");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Upgrade_IsRepeatable_ConstrainsPublication_AndRollbackKeepsHistory()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var folder = SqlServerTestDatabase.DefaultMigrationsDirectory();
        var rollback = Path.Combine(folder, "rollback", FileName);
        var upgrade = Path.Combine(folder, FileName);
        const string exists = "SELECT CASE WHEN OBJECT_ID('catalog.PoiGuideRevisions') IS NULL THEN 0 ELSE 1 END";
        (await database.ExecuteScalarAsync<int>(exists)).Should().Be(1);
        await database.ExecuteScriptAsync(rollback);
        await database.ExecuteScriptAsync(rollback);
        (await database.ExecuteScalarAsync<int>(exists)).Should().Be(0);
        await database.ExecuteScriptAsync(upgrade);
        await database.ExecuteScriptAsync(upgrade);
        var id = await database.ExecuteScalarAsync<long>("""
            INSERT dbo.Users(role,email,full_name) VALUES ('Administrator', NEWID(), 'Guide test');
            DECLARE @actor bigint = SCOPE_IDENTITY();
            INSERT catalog.POICategories(name) VALUES (NEWID());
            INSERT catalog.POIs(category_id,name,latitude,longitude) VALUES (SCOPE_IDENTITY(),'Guide test',16,108);
            DECLARE @poi bigint = SCOPE_IDENTITY();
            INSERT catalog.PoiGuideRevisions(poi_id,version_no,schema_version,payload_json,status,editor_id,created_at,reviewer_id,published_at)
            VALUES (@poi,1,1,N'{}','Published',@actor,SYSUTCDATETIME(),@actor,SYSUTCDATETIME()),
                   (@poi,2,1,N'{}','Draft',@actor,SYSUTCDATETIME(),NULL,NULL);
            SELECT @poi;
            """);
        Func<Task> duplicate = () => database.ExecuteNonQueryAsync($"""
            UPDATE catalog.PoiGuideRevisions SET status='Published', reviewer_id=editor_id, published_at=SYSUTCDATETIME()
            WHERE poi_id={id} AND version_no=2;
            """);
        (await duplicate.Should().ThrowAsync<SqlException>()).Which.Number.Should().BeOneOf(2601, 2627);
        Func<Task> orphan = () => database.ExecuteNonQueryAsync($"""
            UPDATE catalog.PoiGuideRevisions SET poi_id=-1 WHERE poi_id={id} AND version_no=1;
            """);
        (await orphan.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(547);
        await database.ExecuteScriptAsync(rollback);
        await database.ExecuteScriptAsync(upgrade);
        (await database.ExecuteScalarAsync<int>(
            $"SELECT COUNT(*) FROM catalog.PoiGuideRevisions WHERE poi_id={id}")).Should().Be(2);
        (await database.ExecuteScalarAsync<int>(
            $"SELECT COUNT(*) FROM catalog.POIs WHERE poi_id={id}")).Should().Be(1);
    }
}