using System.Globalization;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Data.SqlClient;

using TripMate.Api.IntegrationTests.Infrastructure;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

/// <summary>
/// POI-DETAIL-SEED: runs the generated seed migration and its rollback against a SQL Server database whose
/// catalog holds production-shaped fixtures rebuilt from the 2026-12-19 snapshot files.
/// </summary>
public sealed class PoiDetailSeedMigrationSqlServerTests
{
    private const string MigrationName = "20261219_poi_detail_curated_seed.sql";
    private const string BeachCategory = "68";
    private const string TransportCategory = "78";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_OnDatabaseWithoutCuratedPois_ChangesNothing()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await EnsureCategoryAsync(database, 9001, "Unrelated category");
        await InsertPoiAsync(database, new FixturePoi("Unrelated", 16.2m, 108.2m, 9001), "Active");
        var before = await SnapshotAsync(database);

        await database.ExecuteScriptAsync(ForwardPath());

        (await SnapshotAsync(database)).Should().Be(before);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_AppliesCuratedContent_ToPoisWhoseIdsDifferFromProduction()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await EnsureCategoryAsync(database, 9001, "Unrelated category");
        for (var index = 0; index < 7; index++)
        {
            await InsertPoiAsync(database, new FixturePoi($"Shift {index}", 17m + index / 100m, 108m, 9001), "Active");
        }

        var seed = Seed.Load();
        await SeedCuratedAsync(database, seed);
        var admin = await InsertAdministratorAsync(database);

        await database.ExecuteScriptAsync(ForwardPath());

        foreach (var poi in seed.Pois)
        {
            var state = await ReadPoiAsync(database, poi.Snapshot.Name);
            state.VisitTips.Should().Be(poi.VisitTips);
            state.Phone.Should().Be(poi.Phone);
            state.Website.Should().Be(poi.Website);
            state.Description.Should().Be(poi.NewDescription ?? poi.Snapshot.Description);
            state.Cost.Should().Be(poi.NewCost ?? poi.Snapshot.Cost);
            state.Duration.Should().Be(poi.NewDuration ?? poi.Snapshot.Duration);
            state.Hours.Should().Equal(poi.NewHours ?? poi.Snapshot.Hours);
            state.UpdatedAt.Should().BeAfter(poi.Snapshot.UpdatedAt);
            state.Guides.Should().Equal($"1/Published/{admin}/{admin}/{poi.EvidenceCount}");
        }

        (await ScalarAsync<int>(database,
            "SELECT COUNT(*) FROM dbo.AuditLogs WHERE action_type = 'POI_UPDATE' AND after_data LIKE N'%20261219_poi_detail_curated_seed%'"))
            .Should().Be(seed.Pois.Count);
        (await ScalarAsync<int>(database,
            "SELECT COUNT(*) FROM catalog.PoiGuideEvidence WHERE decision <> 'Approved' OR checked_at <> '2026-12-19' OR valid_until <> '2027-12-19'"))
            .Should().Be(0);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_FillsCategoryTips_OnlyForActiveEligiblePoisWithoutTips()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = Seed.Load();
        await SeedCuratedAsync(database, seed);
        await InsertAdministratorAsync(database);
        await EnsureCategoryAsync(database, int.Parse(TransportCategory, CultureInfo.InvariantCulture), "Giao thông");
        var beach = int.Parse(BeachCategory, CultureInfo.InvariantCulture);
        await InsertPoiAsync(database, new FixturePoi("Bãi tắm thử", 15.9m, 108.3m, beach), "Active");
        await InsertPoiAsync(database, new FixturePoi("Bãi tắm có mẹo", 15.91m, 108.3m, beach) { VisitTips = "Mẹo của Staff" }, "Active");
        await InsertPoiAsync(database, new FixturePoi("Bãi tắm đã đóng", 15.92m, 108.3m, beach), "Inactive");
        await InsertPoiAsync(database, new FixturePoi("[TM231 UAT] Bãi tắm", 15.93m, 108.3m, beach), "Active");
        await InsertPoiAsync(database, new FixturePoi("Chùa Tam Tôn", 16.003952m, 108.262145m, beach), "Active");
        await InsertPoiAsync(database, new FixturePoi("Bến xe thử", 15.94m, 108.3m, int.Parse(TransportCategory, CultureInfo.InvariantCulture)), "Active");

        await database.ExecuteScriptAsync(ForwardPath());

        (await ReadPoiAsync(database, "Bãi tắm thử")).VisitTips.Should().Be(seed.CategoryTips[BeachCategory]);
        (await ReadPoiAsync(database, "Bãi tắm có mẹo")).VisitTips.Should().Be("Mẹo của Staff");
        (await ReadPoiAsync(database, "Bãi tắm đã đóng")).VisitTips.Should().BeNull();
        (await ReadPoiAsync(database, "[TM231 UAT] Bãi tắm")).VisitTips.Should().BeNull();
        (await ReadPoiAsync(database, "Chùa Tam Tôn")).VisitTips.Should().BeNull("TM-251 owns this POI");
        (await ReadPoiAsync(database, "Bến xe thử")).VisitTips.Should().BeNull("transport has no category tip");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_RunTwice_ChangesNothingTheSecondTime()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedCuratedAsync(database, Seed.Load());
        await InsertAdministratorAsync(database);

        await database.ExecuteScriptAsync(ForwardPath());
        var afterFirst = await SnapshotAsync(database);
        await database.ExecuteScriptAsync(ForwardPath());

        (await SnapshotAsync(database)).Should().Be(afterFirst);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_KeepsStaffEditsAndExistingContent()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = Seed.Load();
        await SeedCuratedAsync(database, seed);
        await InsertAdministratorAsync(database);
        var edited = seed.Pois.First(p => p.NewDescription is not null && p.NewHours is not null);
        var withTips = seed.Pois.First(p => p.Phone is not null);
        var withGuide = seed.Pois.First(p => p != edited && p != withTips);
        await ExecuteAsync(database,
            "UPDATE catalog.POIs SET description = N'Staff viết tay.', updated_at = SYSUTCDATETIME() WHERE name = @name;",
            ("@name", edited.Snapshot.Name));
        await ExecuteAsync(database,
            "UPDATE catalog.POIs SET visit_tips = N'Mẹo Staff', phone_number = N'0900 000 000' WHERE name = @name;",
            ("@name", withTips.Snapshot.Name));
        var staff = await InsertAdministratorAsync(database, "staff-guide@tripmate.test", "Staff");
        await ExecuteAsync(database,
            "INSERT catalog.PoiGuideRevisions (poi_id, version_no, schema_version, payload_json, status, editor_id, created_at) " +
            "SELECT poi_id, 1, 1, N'{\"schemaVersion\":1}', 'Draft', @staff, SYSUTCDATETIME() FROM catalog.POIs WHERE name = @name;",
            ("@name", withGuide.Snapshot.Name), ("@staff", staff));

        await database.ExecuteScriptAsync(ForwardPath());

        var keptEdit = await ReadPoiAsync(database, edited.Snapshot.Name);
        keptEdit.Description.Should().Be("Staff viết tay.");
        keptEdit.Hours.Should().Equal(edited.Snapshot.Hours, "the POI changed after the snapshot");
        var keptTips = await ReadPoiAsync(database, withTips.Snapshot.Name);
        keptTips.VisitTips.Should().Be("Mẹo Staff");
        keptTips.Phone.Should().Be("0900 000 000");
        keptTips.Website.Should().Be(withTips.Website);
        (await ReadPoiAsync(database, withGuide.Snapshot.Name)).Guides.Should().Equal($"1/Draft/{staff}/-/0");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_WithoutAnAdministrator_SkipsGuidesAndAppliesTheRest()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = Seed.Load();
        await SeedCuratedAsync(database, seed);

        await database.ExecuteScriptAsync(ForwardPath());

        (await ScalarAsync<int>(database, "SELECT COUNT(*) FROM catalog.PoiGuideRevisions")).Should().Be(0);
        var first = seed.Pois[0];
        (await ReadPoiAsync(database, first.Snapshot.Name)).VisitTips.Should().Be(first.VisitTips);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_WhenACuratedPoiMatchesTwoRows_ThrowsAndChangesNothing()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = Seed.Load();
        await SeedCuratedAsync(database, seed);
        await InsertAdministratorAsync(database);
        var first = seed.Pois[0].Snapshot;
        await InsertPoiAsync(database, first with { Description = "dup" }, "Active");
        var before = await SnapshotAsync(database);

        var act = () => database.ExecuteScriptAsync(ForwardPath());

        (await act.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(51260);
        (await SnapshotAsync(database)).Should().Be(before);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rollback_AfterMigration_RestoresEveryOldValue()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = Seed.Load();
        await SeedCuratedAsync(database, seed);
        await InsertAdministratorAsync(database);
        var beach = int.Parse(BeachCategory, CultureInfo.InvariantCulture);
        await InsertPoiAsync(database, new FixturePoi("Bãi tắm thử", 15.9m, 108.3m, beach), "Active");

        await database.ExecuteScriptAsync(ForwardPath());
        await database.ExecuteScriptAsync(RollbackPath());

        foreach (var poi in seed.Pois)
        {
            var state = await ReadPoiAsync(database, poi.Snapshot.Name);
            state.VisitTips.Should().BeNull();
            state.Phone.Should().BeNull();
            state.Website.Should().BeNull();
            state.Description.Should().Be(poi.Snapshot.Description);
            state.Cost.Should().Be(poi.Snapshot.Cost);
            state.Duration.Should().Be(poi.Snapshot.Duration);
            state.Hours.Should().Equal(poi.Snapshot.Hours);
            state.Guides.Should().BeEmpty();
        }

        (await ReadPoiAsync(database, "Bãi tắm thử")).VisitTips.Should().BeNull();
        (await ScalarAsync<int>(database, "SELECT COUNT(*) FROM catalog.PoiGuideEvidence")).Should().Be(0);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rollback_KeepsValuesEditedAfterTheMigration()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = Seed.Load();
        await SeedCuratedAsync(database, seed);
        await InsertAdministratorAsync(database);
        await database.ExecuteScriptAsync(ForwardPath());
        var poi = seed.Pois[0];
        await ExecuteAsync(database, "UPDATE catalog.POIs SET visit_tips = N'Staff sửa sau seed' WHERE name = @name;",
            ("@name", poi.Snapshot.Name));

        await database.ExecuteScriptAsync(RollbackPath());

        (await ReadPoiAsync(database, poi.Snapshot.Name)).VisitTips.Should().Be("Staff sửa sau seed");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rollback_WithoutPriorMigration_ChangesNothing()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedCuratedAsync(database, Seed.Load());
        await InsertAdministratorAsync(database);
        var before = await SnapshotAsync(database);

        await database.ExecuteScriptAsync(RollbackPath());

        (await SnapshotAsync(database)).Should().Be(before);
    }

    // ---- script contract (no SQL Server needed) ------------------------------------------------

    [Fact]
    public void ForwardAndRollbackScripts_FollowTheRepositoryRules()
    {
        foreach (var path in new[] { ForwardPath(), RollbackPath() })
        {
            var sql = File.ReadAllText(path);
            sql.Should().Contain("SET QUOTED_IDENTIFIER ON;");
            sql.Should().Contain("SET XACT_ABORT ON;");
            sql.Should().Contain("COLLATE Latin1_General_100_CI_AI");
            sql.Should().Contain("THROW");
            sql.Should().NotMatchRegex(@"(?im)^\s*GO\s*$", "the script is one batch and one transaction");
            sql.Should().NotMatchRegex(@"(?i)\bpoi_id\s*=\s*\d", "POIs are matched by name and coordinates, never by id");
            sql.Should().NotMatchRegex(@"(?i)google|tripadvisor|facebook", "no map, booking or social platform content");
        }

        File.ReadAllText(ForwardPath()).Should().Contain("TripMate:PoiMutation:");
    }

    [Fact]
    public void RollbackScript_LivesOutsideTheForwardMigrationGlob()
    {
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "database", "migrations"), "*.sql", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Should().Contain(MigrationName)
            .And.NotContain(name => name!.Contains("rollback", StringComparison.OrdinalIgnoreCase));
        File.Exists(RollbackPath()).Should().BeTrue();
    }

    // ---- fixtures ------------------------------------------------------------------------------

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TripMate.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Could not locate the TripMate repository root.");
    }

    private static string SeedDirectory() => Path.Combine(RepositoryRoot(), "database", "poi-enrichment", "poi-detail-seed");

    private static string ForwardPath() => Path.Combine(RepositoryRoot(), "database", "migrations", MigrationName);

    private static string RollbackPath() => Path.Combine(RepositoryRoot(), "database", "migrations", "rollback", MigrationName);

    private static async Task SeedCuratedAsync(SqlServerTestDatabase database, Seed seed)
    {
        foreach (var poi in seed.Pois)
        {
            await EnsureCategoryAsync(database, poi.Snapshot.CategoryId, "Category " + poi.Snapshot.CategoryId);
            await InsertPoiAsync(database, poi.Snapshot, "Active");
        }
    }

    private static async Task EnsureCategoryAsync(SqlServerTestDatabase database, int id, string name) =>
        await ExecuteAsync(database,
            "IF NOT EXISTS (SELECT 1 FROM catalog.POICategories WHERE category_id = @id) BEGIN " +
            "SET IDENTITY_INSERT catalog.POICategories ON; " +
            "INSERT catalog.POICategories (category_id, name) VALUES (@id, @name); " +
            "SET IDENTITY_INSERT catalog.POICategories OFF; END;",
            ("@id", id), ("@name", name));

    private static async Task InsertPoiAsync(SqlServerTestDatabase database, FixturePoi poi, string status)
    {
        await EnsureCategoryAsync(database, poi.CategoryId, "Category " + poi.CategoryId);
        await ExecuteAsync(database,
            "INSERT catalog.POIs (category_id, name, description, latitude, longitude, estimated_visit_cost, " +
            "avg_visit_duration_minutes, visit_tips, status, updated_at) " +
            "VALUES (@category, @name, @description, @lat, @lng, @cost, @duration, @tips, @status, @updated);",
            ("@category", poi.CategoryId), ("@name", poi.Name), ("@description", (object?)poi.Description ?? DBNull.Value),
            ("@lat", poi.Latitude), ("@lng", poi.Longitude), ("@cost", (object?)poi.Cost ?? DBNull.Value),
            ("@duration", poi.Duration), ("@tips", (object?)poi.VisitTips ?? DBNull.Value), ("@status", status),
            ("@updated", poi.UpdatedAt));
        foreach (var row in poi.HourRows)
        {
            await ExecuteAsync(database,
                "INSERT catalog.POIOpeningHours (poi_id, day_of_week, open_time, close_time, is_closed) " +
                "SELECT poi_id, @day, @open, @close, @closed FROM catalog.POIs " +
                "WHERE name = @name AND latitude = @lat AND longitude = @lng AND (description = @description OR (description IS NULL AND @description IS NULL));",
                ("@day", row.Day), ("@open", (object?)row.Open ?? DBNull.Value), ("@close", (object?)row.Close ?? DBNull.Value),
                ("@closed", row.Closed), ("@name", poi.Name), ("@lat", poi.Latitude), ("@lng", poi.Longitude),
                ("@description", (object?)poi.Description ?? DBNull.Value));
        }
    }

    private static async Task<long> InsertAdministratorAsync(
        SqlServerTestDatabase database, string email = "seed-admin@tripmate.test", string role = "Administrator") =>
        await ScalarAsync<long>(database,
            $"INSERT dbo.Users (role, email, full_name, status) OUTPUT inserted.user_id VALUES ('{role}', N'{email}', N'Seed {role}', 'Active');");

    private static async Task ExecuteAsync(SqlServerTestDatabase database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            // DATETIME2(7): AddWithValue would send DATETIME and round away the snapshot precision.
            var parameter = command.Parameters.AddWithValue(name, value);
            if (value is DateTime)
            {
                parameter.SqlDbType = System.Data.SqlDbType.DateTime2;
                parameter.Scale = 7;
            }
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(SqlServerTestDatabase database, string sql)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T)Convert.ChangeType((await command.ExecuteScalarAsync())!, typeof(T), CultureInfo.InvariantCulture);
    }

    private static async Task<string> SnapshotAsync(SqlServerTestDatabase database)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.name, p.description, p.estimated_visit_cost, p.avg_visit_duration_minutes, p.visit_tips,
                   p.phone_number, p.website_url, p.status, CONVERT(VARCHAR(40), p.updated_at, 126),
                   (SELECT STRING_AGG(CONCAT(h.day_of_week, '=', h.open_time, '-', h.close_time, '/', h.is_closed), ',')
                        WITHIN GROUP (ORDER BY h.day_of_week)
                    FROM catalog.POIOpeningHours AS h WHERE h.poi_id = p.poi_id),
                   (SELECT COUNT(*) FROM catalog.PoiGuideRevisions AS r WHERE r.poi_id = p.poi_id),
                   (SELECT COUNT(*) FROM catalog.PoiGuideEvidence AS e
                        INNER JOIN catalog.PoiGuideRevisions AS r ON r.revision_id = e.revision_id WHERE r.poi_id = p.poi_id),
                   (SELECT COUNT(*) FROM dbo.AuditLogs AS a WHERE a.affected_entity = 'POI' AND a.affected_entity_id = p.poi_id)
            FROM catalog.POIs AS p ORDER BY p.name, p.latitude, p.description;
            """;
        var builder = new StringBuilder();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            for (var column = 0; column < reader.FieldCount; column++)
            {
                builder.Append(reader.IsDBNull(column) ? "<null>" : Convert.ToString(reader.GetValue(column), CultureInfo.InvariantCulture)).Append('|');
            }

            builder.AppendLine();
        }

        return builder.ToString();
    }

    private static async Task<PoiState> ReadPoiAsync(SqlServerTestDatabase database, string name)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT poi_id, description, estimated_visit_cost, avg_visit_duration_minutes, visit_tips, phone_number,
                   website_url, updated_at
            FROM catalog.POIs WHERE name = @name;
            """;
        command.Parameters.AddWithValue("@name", name);
        long id;
        PoiState state;
        await using (var reader = await command.ExecuteReaderAsync())
        {
            (await reader.ReadAsync()).Should().BeTrue($"POI '{name}' should exist");
            id = reader.GetInt64(0);
            state = new PoiState(
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetDecimal(2),
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetDateTime(7),
                [],
                []);
            (await reader.ReadAsync()).Should().BeFalse($"POI '{name}' should be unique in the fixture");
        }

        await using (var hours = connection.CreateCommand())
        {
            hours.CommandText = "SELECT day_of_week, open_time, close_time, is_closed FROM catalog.POIOpeningHours WHERE poi_id = @id ORDER BY day_of_week;";
            hours.Parameters.AddWithValue("@id", id);
            await using var reader = await hours.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                state.Hours.Add(HourLabel(reader.GetByte(0), reader.IsDBNull(1) ? null : reader.GetTimeSpan(1),
                    reader.IsDBNull(2) ? null : reader.GetTimeSpan(2), reader.GetBoolean(3)));
            }
        }

        await using (var guides = connection.CreateCommand())
        {
            guides.CommandText = """
                SELECT CONCAT(r.version_no, '/', r.status, '/', r.editor_id, '/', COALESCE(CONVERT(VARCHAR(20), r.reviewer_id), '-'), '/',
                       (SELECT COUNT(*) FROM catalog.PoiGuideEvidence AS e WHERE e.revision_id = r.revision_id))
                FROM catalog.PoiGuideRevisions AS r WHERE r.poi_id = @id ORDER BY r.version_no;
                """;
            guides.Parameters.AddWithValue("@id", id);
            await using var reader = await guides.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                state.Guides.Add(reader.GetString(0));
            }
        }

        return state;
    }

    private static string HourLabel(int day, TimeSpan? open, TimeSpan? close, bool closed) =>
        closed ? $"{day}=closed" : $"{day}={open:hh\\:mm\\:ss}-{close:hh\\:mm\\:ss}";

    private sealed record PoiState(
        string? Description, decimal? Cost, int Duration, string? VisitTips, string? Phone, string? Website,
        DateTime UpdatedAt, List<string> Hours, List<string> Guides);

    private sealed record HourRow(int Day, TimeSpan? Open, TimeSpan? Close, bool Closed);

    private sealed record FixturePoi(string Name, decimal Latitude, decimal Longitude, int CategoryId)
    {
        public string? Description { get; init; }

        public decimal? Cost { get; init; }

        public int Duration { get; init; } = 60;

        public string? VisitTips { get; init; }

        public DateTime UpdatedAt { get; init; } = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Unspecified);

        public IReadOnlyList<HourRow> HourRows { get; init; } = [];

        public List<string> Hours => HourRows.Select(r => HourLabel(r.Day, r.Open, r.Close, r.Closed)).ToList();
    }

    private sealed record CuratedPoi(
        FixturePoi Snapshot, string? VisitTips, string? Phone, string? Website, string? NewDescription, decimal? NewCost,
        int? NewDuration, List<string>? NewHours, int EvidenceCount);

    private sealed record Seed(List<CuratedPoi> Pois, Dictionary<string, string> CategoryTips)
    {
        public static Seed Load()
        {
            var directory = SeedDirectory();
            using var curated = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "curated.json")));
            using var guides = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "generated", "guides.json")));
            using var tips = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "category-tips.json")));
            var evidence = guides.RootElement.GetProperty("pois").EnumerateArray()
                .ToDictionary(p => p.GetProperty("id").GetInt32(), p => p.GetProperty("evidence").GetArrayLength());

            var pois = new List<CuratedPoi>();
            foreach (var item in curated.RootElement.GetProperty("pois").EnumerateArray())
            {
                var id = item.GetProperty("id").GetInt32();
                using var snapshot = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "snapshot", $"{id}.json")));
                var s = snapshot.RootElement;
                var fixture = new FixturePoi(
                    s.GetProperty("name").GetString()!,
                    s.GetProperty("latitude").GetDecimal(),
                    s.GetProperty("longitude").GetDecimal(),
                    s.GetProperty("categoryId").GetInt32())
                {
                    Description = s.GetProperty("description").GetString(),
                    Cost = s.GetProperty("estimatedVisitCost").ValueKind == JsonValueKind.Null ? null : s.GetProperty("estimatedVisitCost").GetDecimal(),
                    Duration = s.GetProperty("averageVisitDurationMinutes").GetInt32(),
                    UpdatedAt = DateTimeOffset.Parse(s.GetProperty("updatedAtUtc").GetString()!, CultureInfo.InvariantCulture).UtcDateTime,
                    HourRows = s.GetProperty("openingHours").EnumerateArray().Select(h => new HourRow(
                        h.GetProperty("dayOfWeek").GetInt32(),
                        Time(h.GetProperty("openTime")),
                        Time(h.GetProperty("closeTime")),
                        h.GetProperty("isClosed").GetBoolean())).ToList(),
                };
                List<string>? newHours = null;
                if (item.TryGetProperty("hours", out var hours))
                {
                    var open = TimeSpan.Parse(hours.GetProperty("open").GetString()!, CultureInfo.InvariantCulture);
                    var close = TimeSpan.Parse(hours.GetProperty("close").GetString()!, CultureInfo.InvariantCulture);
                    newHours = Enumerable.Range(0, 7).Select(day => HourLabel(day, open, close, false)).ToList();
                }

                pois.Add(new CuratedPoi(
                    fixture,
                    Text(item, "visitTips"),
                    Text(item, "phone"),
                    Text(item, "website"),
                    Text(item, "description"),
                    item.TryGetProperty("cost", out var cost) ? cost.GetDecimal() : null,
                    item.TryGetProperty("duration", out var duration) ? duration.GetInt32() : null,
                    newHours,
                    evidence.GetValueOrDefault(id)));
            }

            var categoryTips = tips.RootElement.GetProperty("tips").EnumerateObject()
                .ToDictionary(p => p.Name, p => p.Value.GetString()!);
            return new Seed(pois, categoryTips);
        }

        private static string? Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) ? value.GetString() : null;

        private static TimeSpan? Time(JsonElement value) =>
            value.ValueKind == JsonValueKind.Null ? null : TimeSpan.Parse(value.GetString()!, CultureInfo.InvariantCulture);
    }
}