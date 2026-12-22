using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

/// <summary>QA 2026-12-21 (QA-02): four places that cannot be visited are set Inactive.</summary>
public sealed class PoiInactiveQa2112SqlServerTests
{
    private const string MigrationFile = "20261222_poi_inactive_qa2112.sql";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_SetsTheFourPlacesInactive_AndLeavesSimilarPlacesAlone_AndCanRunTwice()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedPlacesAsync(database);

        await ApplyAsync(database);
        await ApplyAsync(database);

        (await StatusAsync(database, 2956)).Should().Be("Inactive");
        (await StatusAsync(database, 3436)).Should().Be("Inactive");
        (await StatusAsync(database, 5503)).Should().Be("Inactive");
        (await StatusAsync(database, 2691)).Should().Be("Inactive");
        // Similar names stay: the bridge, the riverside walk and the dragon boat of the same river.
        (await StatusAsync(database, 4078)).Should().Be("Active");
        (await StatusAsync(database, 3431)).Should().Be("Active");
        (await StatusAsync(database, 5578)).Should().Be("Active");
        // "Đài Vọng Giang" is kept: it waits for the parent-place work.
        (await StatusAsync(database, 6001)).Should().Be("Active");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_MatchesTheNameWithoutCaseOrAccents()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedPlacesAsync(database);
        // The production rows are spelled with some accents missing ("CHỢ NAM O", "Lang Mộ ... Van Diêu").
        await database.ExecuteNonQueryAsync("""
            UPDATE catalog.POIs SET name = N'CHỢ NAM O' WHERE poi_id = 5503;
            UPDATE catalog.POIs SET name = N'Lang Mộ Ngài Nguyễn Van Diêu' WHERE poi_id = 2691;
            """);

        await ApplyAsync(database);

        (await StatusAsync(database, 5503)).Should().Be("Inactive");
        (await StatusAsync(database, 2691)).Should().Be("Inactive");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_DoesNotTouchAPlaceWithTheRightIdButAnotherName()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedPlacesAsync(database);
        await database.ExecuteNonQueryAsync("UPDATE catalog.POIs SET name = N'A different place' WHERE poi_id = 3436;");

        await ApplyAsync(database);

        (await StatusAsync(database, 3436)).Should().Be("Active");
        (await StatusAsync(database, 2956)).Should().Be("Inactive");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_SkipsAPlaceThatAnActiveItineraryStillUses()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedPlacesAsync(database);
        await AddItineraryItemAsync(database, itineraryStatus: "Active", poiId: 2956);

        await ApplyAsync(database);

        (await StatusAsync(database, 2956)).Should().Be("Active", "an Active itinerary still uses it");
        (await StatusAsync(database, 3436)).Should().Be("Inactive");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_SkipsAFavouritePlace_ButNotAPlaceOnlyADraftItineraryUses()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedPlacesAsync(database);
        var traveler = await AddItineraryItemAsync(database, itineraryStatus: "Draft", poiId: 3436);
        await database.ExecuteNonQueryAsync($"""
            INSERT social.PoiFavorites(traveler_user_id, poi_id) VALUES ({traveler}, 5503);
            """);

        await ApplyAsync(database);

        (await StatusAsync(database, 5503)).Should().Be("Active", "a traveler hearted it");
        (await StatusAsync(database, 3436)).Should().Be("Inactive", "only a Draft itinerary holds it");
        (await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM planning.ItineraryItems WHERE poi_id = 3436;")).Should().Be(1);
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
            INSERT INTO catalog.POIs (poi_id, category_id, name, address, latitude, longitude, status)
            VALUES (2956, @category, N'Sông Hàn', N'Đà Nẵng', 16.07, 108.23, 'Active'),
                   (3436, @category, N'Hòn Sụp', N'Sơn Trà', 16.12, 108.30, 'Active'),
                   (5503, @category, N'CHỢ NAM Ô', N'Hòa Vang', 16.12, 108.12, 'Active'),
                   (2691, @category, N'Lăng Mộ Ngài Nguyễn Văn Diêu', N'Ngũ Hành Sơn', 16.00, 108.26, 'Active'),
                   (4078, @category, N'Cầu Sông Hàn', N'An Hải', 16.07, 108.22, 'Active'),
                   (3431, @category, N'Đường đi bộ bờ sông Hàn', N'Hải Châu', 16.07, 108.22, 'Active'),
                   (5578, @category, N'Tàu Rồng Sông Hàn', N'Bạch Đằng', 16.07, 108.22, 'Active'),
                   (6001, @category, N'Đài Vọng Giang', N'Ngũ Hành Sơn', 16.00, 108.26, 'Active');
            SET IDENTITY_INSERT catalog.POIs OFF;
            """);

    /// <summary>Adds a traveler with a manual itinerary of the given status that holds one visit; returns the traveler id.</summary>
    private static async Task<long> AddItineraryItemAsync(
        SqlServerTestDatabase database, string itineraryStatus, long poiId)
    {
        await database.ExecuteNonQueryAsync("""
            INSERT dbo.Users(role, email, full_name, status)
            VALUES ('Traveler', 'inactive-qa2112@example.test', 'Inactive QA traveler', 'Active');
            """);
        var traveler = await database.ExecuteScalarAsync<long>(
            "SELECT user_id FROM dbo.Users WHERE email = 'inactive-qa2112@example.test';");
        await database.ExecuteNonQueryAsync($"""
            INSERT planning.Itineraries(traveler_user_id, source_type, title, status, valid_from, valid_to)
            VALUES ({traveler}, 'Manual', N'QA itinerary', '{itineraryStatus}', DATEADD(DAY, -1, SYSUTCDATETIME()),
                    DATEADD(DAY, 30, SYSUTCDATETIME()));
            INSERT planning.ItineraryItems(itinerary_id, sequence_no, poi_id, stay_duration_minutes, item_kind)
            VALUES (SCOPE_IDENTITY(), 1, {poiId}, 60, 'Visit');
            """);
        return traveler;
    }

    private static async Task ApplyAsync(SqlServerTestDatabase database)
    {
        var path = Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), MigrationFile);
        var script = await File.ReadAllTextAsync(path);
        script = System.Text.RegularExpressions.Regex.Replace(
            script, @"^\s*GO\s*$", string.Empty, System.Text.RegularExpressions.RegexOptions.Multiline);
        await database.ExecuteNonQueryAsync(script);
    }

    private static async Task<string> StatusAsync(SqlServerTestDatabase database, long poiId) =>
        await database.ExecuteScalarAsync<string>($"SELECT status FROM catalog.POIs WHERE poi_id = {poiId};");
}