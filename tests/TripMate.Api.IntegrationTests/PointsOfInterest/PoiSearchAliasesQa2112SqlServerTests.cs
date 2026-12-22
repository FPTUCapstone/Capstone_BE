using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

/// <summary>QA 2026-12-21 (QA-08): aliases for the Cham museum and the airport, and the airport's verification.</summary>
public sealed class PoiSearchAliasesQa2112SqlServerTests
{
    private const string MigrationFile = "20261222_poi_search_aliases_qa2112.sql";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_SetsAliasesAndVerifiesOnlyTheAirport_AndLeavesEverythingElse()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedPlacesAsync(database);

        await ApplyAsync(database);
        await ApplyAsync(database);

        (await ReadAliasesAsync(database, 1)).Should().Contain("Bảo tàng Chăm").And.Contain("Cham Museum");
        (await ReadAliasesAsync(database, 5088)).Should().Contain("Sân bay Quốc tế Đà Nẵng").And.Contain("Danang Airport");
        (await ReadVerifiedCountAsync(database, 5088)).Should().Be(1, "the airport is the one place verified");
        // Everything else is left as it was: Asia Park, a decoy and the museum's duplicate.
        (await ReadAliasesAsync(database, 342)).Should().BeNull();
        (await ReadAliasesAsync(database, 4196)).Should().BeNull();
        (await ReadAliasesAsync(database, 4482)).Should().BeNull();
        (await ReadVerifiedCountAsync(database, 342)).Should().Be(0);
        (await ReadVerifiedCountAsync(database, 4196)).Should().Be(0);
        (await database.ExecuteScalarAsync<string>("SELECT status FROM catalog.POIs WHERE poi_id = 342;"))
            .Should().Be("Inactive");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_KeepsAnAliasThatIsAlreadySet_AndAVerificationDate()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedPlacesAsync(database);
        await database.ExecuteNonQueryAsync("""
            UPDATE catalog.POIs SET search_aliases = N'Custom alias' WHERE poi_id = 1;
            UPDATE catalog.POIs SET verified_at = '2026-11-01T00:00:00' WHERE poi_id = 5088;
            """);

        await ApplyAsync(database);

        (await ReadAliasesAsync(database, 1)).Should().Be("Custom alias");
        (await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM catalog.POIs WHERE poi_id = 5088 AND verified_at = '2026-11-01T00:00:00';"))
            .Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_DoesNotTouchAPlaceWithTheRightIdButAnotherName()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedPlacesAsync(database);
        await database.ExecuteNonQueryAsync("""
            UPDATE catalog.POIs SET name = N'A different place' WHERE poi_id IN (1, 5088);
            """);

        await ApplyAsync(database);

        (await ReadAliasesAsync(database, 1)).Should().BeNull();
        (await ReadAliasesAsync(database, 5088)).Should().BeNull();
        (await ReadVerifiedCountAsync(database, 5088)).Should().Be(0);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_OnADatabaseWithoutTheseRows_ChangesNothing()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();

        await ApplyAsync(database);

        (await database.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM catalog.POIs;")).Should().Be(0);
    }

    private static async Task SeedPlacesAsync(SqlServerTestDatabase database) =>
        await database.ExecuteNonQueryAsync("""
            INSERT catalog.POICategories(name) VALUES (N'Culture');
            DECLARE @category INT = SCOPE_IDENTITY();
            SET IDENTITY_INSERT catalog.POIs ON;
            INSERT INTO catalog.POIs (poi_id, category_id, name, address, latitude, longitude, status, verified_at)
            VALUES (1, @category, N'Bảo tàng Điêu khắc Chăm Đà Nẵng', N'02 2 Tháng 9', 16.060301, 108.223268, 'Active', '2026-09-14'),
                   (4482, @category, N'Bảo tàng Điêu khắc Chăm Đà Nẵng (bản trùng 4482)', N'02 2 Tháng 9', 16.060301, 108.223268, 'Inactive', '2026-09-14'),
                   (5088, @category, N'Cảng hàng không quốc tế Đà Nẵng', N'Hòa Cường', 16.056980, 108.202537, 'Active', NULL),
                   (342, @category, N'Công viên Châu Á - Asia Park', N'1 Phan Đăng Lưu', 16.039, 108.226, 'Inactive', NULL),
                   (4196, @category, N'King sân bay', N'Trường Thi', 16.05, 108.2, 'Active', NULL);
            SET IDENTITY_INSERT catalog.POIs OFF;
            """);

    private static async Task ApplyAsync(SqlServerTestDatabase database)
    {
        var path = Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), MigrationFile);
        var script = await File.ReadAllTextAsync(path);
        script = System.Text.RegularExpressions.Regex.Replace(
            script, @"^\s*GO\s*$", string.Empty, System.Text.RegularExpressions.RegexOptions.Multiline);
        await database.ExecuteNonQueryAsync(script);
    }

    private static async Task<string?> ReadAliasesAsync(SqlServerTestDatabase database, long poiId)
    {
        var value = await database.ExecuteScalarAsync<string>(
            $"SELECT ISNULL(search_aliases, N'<null>') FROM catalog.POIs WHERE poi_id = {poiId};");
        return value == "<null>" ? null : value;
    }

    private static async Task<int> ReadVerifiedCountAsync(SqlServerTestDatabase database, long poiId) =>
        await database.ExecuteScalarAsync<int>(
            $"SELECT COUNT(*) FROM catalog.POIs WHERE poi_id = {poiId} AND verified_at IS NOT NULL;");
}