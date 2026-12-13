using FluentAssertions;

using Microsoft.Data.SqlClient;

namespace TripMate.Api.IntegrationTests.Infrastructure;

[Collection(nameof(TripMateApiFactory))]
public sealed class MultiDayTripsMigrationSqlServerTests
{
    private const string MigrationFile = "20261213_uc10_multi_day_trips.sql";

    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public async Task Trips_DayCount_AllowsTwoToFourOnly(int dayCount, bool accepted)
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await InsertTravelerAsync(database);

        var insert = () => InsertTripAsync(database, travelerId, dayCount);

        if (accepted)
        {
            await insert.Should().NotThrowAsync();
        }
        else
        {
            await insert.Should().ThrowAsync<SqlException>().WithMessage("*CK_Trips_DayCount*");
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Trips_RejectsSameTravelerAndKeyTwice()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await InsertTravelerAsync(database);
        var otherTravelerId = await InsertTravelerAsync(database);
        var key = Guid.NewGuid();
        await InsertTripAsync(database, travelerId, key: key);

        var replay = () => InsertTripAsync(database, travelerId, key: key);
        var otherTraveler = () => InsertTripAsync(database, otherTravelerId, key: key);

        await replay.Should().ThrowAsync<SqlException>().WithMessage("*UQ_Trips_Traveler_Key*");
        await otherTraveler.Should().NotThrowAsync();
    }

    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData("Processing", true, true, 1, null)]
    [InlineData("Processing", false, true, 1, "CK_Trips_GenerationReservation")]
    [InlineData("Processing", true, false, 1, "CK_Trips_GenerationReservation")]
    [InlineData("Processing", true, true, 0, "CK_Trips_GenerationReservation")]
    [InlineData("Completed", false, false, 1, null)]
    [InlineData("Failed", false, false, 1, null)]
    [InlineData("Completed", true, false, 1, "CK_Trips_GenerationReservation")]
    [InlineData("Failed", false, true, 1, "CK_Trips_GenerationReservation")]
    [InlineData("Pending", false, false, 0, "CK_Trips_Status")]
    public async Task Trips_Reservation_OwnerAndLeaseExistOnlyWhileProcessing(
        string status,
        bool hasOwner,
        bool hasLease,
        int attempt,
        string? violatedConstraint)
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await InsertTravelerAsync(database);
        var owner = hasOwner ? "NEWID()" : "NULL";
        var lease = hasLease ? "DATEADD(MINUTE, 1, SYSUTCDATETIME())" : "NULL";

        var insert = () => database.ExecuteNonQueryAsync($"""
            INSERT planning.Trips(
                traveler_user_id, start_date, day_count, idempotency_key, request_hash,
                status, generation_owner_id, generation_lease_expires_at, generation_attempt)
            VALUES (
                {travelerId}, '2027-01-10', 3, NEWID(), REPLICATE('a', 64),
                '{status}', {owner}, {lease}, {attempt});
            """);

        if (violatedConstraint is null)
        {
            await insert.Should().NotThrowAsync();
        }
        else
        {
            await insert.Should().ThrowAsync<SqlException>().WithMessage($"*{violatedConstraint}*");
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Trips_Defaults()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await InsertTravelerAsync(database);

        var tripId = await InsertTripAsync(database, travelerId);

        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM planning.Trips
            WHERE trip_id = {tripId}
              AND time_zone_id = 'Asia/Ho_Chi_Minh'
              AND mandatory_poi_ids_json = N'[]'
              AND generation_attempt = 0
              AND created_at IS NOT NULL;
            """)).Should().Be(1);
    }

    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData(false, null, null)]
    [InlineData(false, 1, "CK_SchedulingRequests_TripDay")]
    [InlineData(true, null, "CK_SchedulingRequests_TripDay")]
    [InlineData(true, 0, "CK_SchedulingRequests_TripDay")]
    [InlineData(true, 1, null)]
    [InlineData(true, 4, null)]
    [InlineData(true, 5, "CK_SchedulingRequests_TripDay")]
    public async Task SchedulingRequests_TripDayLink(bool hasTrip, int? dayNo, string? violatedConstraint)
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await InsertTravelerAsync(database);
        long? tripId = hasTrip ? await InsertTripAsync(database, travelerId) : null;

        var insert = () => InsertRequestAsync(database, travelerId, tripId, dayNo);

        if (violatedConstraint is null)
        {
            await insert.Should().NotThrowAsync();
        }
        else
        {
            await insert.Should().ThrowAsync<SqlException>().WithMessage($"*{violatedConstraint}*");
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task SchedulingRequests_OneRequestPerTripDay()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await InsertTravelerAsync(database);
        var tripId = await InsertTripAsync(database, travelerId);
        await InsertRequestAsync(database, travelerId, tripId, 1);

        var sameDay = () => InsertRequestAsync(database, travelerId, tripId, 1);
        var singleDay = () => InsertRequestAsync(database, travelerId, tripId: null, dayNo: null);

        await sameDay.Should().ThrowAsync<SqlException>().WithMessage("*UX_SchedulingRequests_Trip_Day*");
        await singleDay.Should().NotThrowAsync();
        await singleDay.Should().NotThrowAsync();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TravelGroups_OneActiveGroupPerTrip()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await InsertTravelerAsync(database);
        var tripId = await InsertTripAsync(database, travelerId);
        var itineraryId = await InsertItineraryAsync(database, travelerId);
        var firstGroupId = await InsertGroupAsync(database, itineraryId, travelerId, tripId);

        var secondActive = () => InsertGroupAsync(database, itineraryId, travelerId, tripId);
        await secondActive.Should().ThrowAsync<SqlException>().WithMessage("*UX_TravelGroups_Trip_Active*");

        await database.ExecuteNonQueryAsync($"""
            UPDATE social.TravelGroups SET status = 'Closed', closed_at = SYSUTCDATETIME()
            WHERE group_id = {firstGroupId};
            """);
        await secondActive.Should().NotThrowAsync();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TravelGroups_WithoutTrip_KeepSeveralActiveGroups()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await InsertTravelerAsync(database);
        var itineraryId = await InsertItineraryAsync(database, travelerId);
        await InsertGroupAsync(database, itineraryId, travelerId);

        var second = () => InsertGroupAsync(database, itineraryId, travelerId);

        await second.Should().NotThrowAsync();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_OnExistingRows_KeepsThem_AndIsSafeToRerun()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await database.ExecuteScriptAsync(RollbackPath());
        var travelerId = await InsertTravelerAsync(database);
        var requestId = await InsertRequestAsync(database, travelerId, tripId: null, dayNo: null);
        var itineraryId = await InsertItineraryAsync(database, travelerId);
        var groupId = await InsertGroupAsync(database, itineraryId, travelerId);

        await database.ExecuteScriptAsync(MigrationPath());
        await database.ExecuteScriptAsync(MigrationPath());

        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM planning.SchedulingRequests
            WHERE request_id = {requestId} AND trip_id IS NULL AND day_no IS NULL;
            """)).Should().Be(1);
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM planning.Itineraries WHERE itinerary_id = {itineraryId};
            """)).Should().Be(1);
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM social.TravelGroups
            WHERE group_id = {groupId} AND trip_id IS NULL AND status = 'Active';
            """)).Should().Be(1);
        (await database.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM (
                SELECT name, is_disabled, is_not_trusted FROM sys.foreign_keys
                UNION ALL
                SELECT name, is_disabled, is_not_trusted FROM sys.check_constraints) AS c
            WHERE c.name IN ('FK_SchedulingRequests_Trip', 'CK_SchedulingRequests_TripDay', 'FK_TravelGroups_Trip')
              AND c.is_disabled = 0 AND c.is_not_trusted = 0;
            """)).Should().Be(3);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rollback_RemovesTripObjects_AndIsSafeToRerun()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();

        await database.ExecuteScriptAsync(RollbackPath());
        await database.ExecuteScriptAsync(RollbackPath());

        (await database.ExecuteScalarAsync<int>("""
            SELECT CASE WHEN OBJECT_ID(N'planning.Trips') IS NULL
                AND COL_LENGTH(N'planning.SchedulingRequests', N'trip_id') IS NULL
                AND COL_LENGTH(N'planning.SchedulingRequests', N'day_no') IS NULL
                AND COL_LENGTH(N'social.TravelGroups', N'trip_id') IS NULL
                THEN 1 ELSE 0 END;
            """)).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rollback_RefusesWhileTripsExist()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var travelerId = await InsertTravelerAsync(database);
        var tripId = await InsertTripAsync(database, travelerId);
        await InsertRequestAsync(database, travelerId, tripId, 1);

        var rollback = () => database.ExecuteScriptAsync(RollbackPath());

        (await rollback.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(51214);
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM planning.SchedulingRequests AS r
            JOIN planning.Trips AS t ON t.trip_id = r.trip_id
            WHERE t.trip_id = {tripId} AND r.day_no = 1;
            """)).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task SchemaFile_AloneCreatesTripObjects()
    {
        await using var database = await SqlServerTestDatabase.CreateEmptyAsync();

        await database.ExecuteScriptAsync(SqlServerTestDatabase.DefaultSchemaPath());

        (await database.ExecuteScalarAsync<int>("""
            SELECT CASE WHEN OBJECT_ID(N'planning.Trips') IS NOT NULL
                AND COL_LENGTH(N'planning.SchedulingRequests', N'trip_id') IS NOT NULL
                AND COL_LENGTH(N'planning.SchedulingRequests', N'day_no') IS NOT NULL
                AND COL_LENGTH(N'social.TravelGroups', N'trip_id') IS NOT NULL
                AND INDEXPROPERTY(
                    OBJECT_ID(N'planning.SchedulingRequests'), N'UX_SchedulingRequests_Trip_Day', 'IndexID') IS NOT NULL
                THEN 1 ELSE 0 END;
            """)).Should().Be(1);
    }

    private static Task<long> InsertTravelerAsync(SqlServerTestDatabase database) =>
        database.ExecuteScalarAsync<long>($"""
            INSERT dbo.Users(role, email, full_name)
            VALUES ('Traveler', N'trip-{Guid.NewGuid():N}@example.com', N'Trip Traveler');
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);

    private static Task<long> InsertTripAsync(
        SqlServerTestDatabase database,
        long travelerId,
        int dayCount = 3,
        Guid? key = null) =>
        database.ExecuteScalarAsync<long>($"""
            INSERT planning.Trips(
                traveler_user_id, start_date, day_count, idempotency_key, request_hash, status)
            VALUES (
                {travelerId}, '2027-01-10', {dayCount}, '{key ?? Guid.NewGuid()}', REPLICATE('a', 64), 'Completed');
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);

    private static Task<long> InsertRequestAsync(
        SqlServerTestDatabase database,
        long travelerId,
        long? tripId,
        int? dayNo)
    {
        // Single-day rows name no trip columns, so the same insert also works on the schema before this migration.
        var tripColumns = tripId is null && dayNo is null ? string.Empty : ", trip_id, day_no";
        var tripValues = tripId is null && dayNo is null
            ? string.Empty
            : $", {tripId?.ToString() ?? "NULL"}, {dayNo?.ToString() ?? "NULL"}";

        return database.ExecuteScalarAsync<long>($"""
            INSERT planning.SchedulingRequests(
                traveler_user_id, idempotency_key, request_hash, start_at, start_latitude, start_longitude,
                destination_latitude, destination_longitude, available_minutes, search_radius_km{tripColumns})
            VALUES (
                {travelerId}, NEWID(), REPLICATE('a', 64), '2027-01-10T01:00:00', 16.06, 108.22,
                16.06, 108.22, 480, 10{tripValues});
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);
    }

    private static Task<long> InsertItineraryAsync(SqlServerTestDatabase database, long travelerId) =>
        database.ExecuteScalarAsync<long>($"""
            INSERT planning.Itineraries(traveler_user_id, source_type, title, status)
            VALUES ({travelerId}, 'Manual', N'Trip day', 'Draft');
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);

    private static Task<long> InsertGroupAsync(
        SqlServerTestDatabase database,
        long itineraryId,
        long hostId,
        long? tripId = null)
    {
        var tripColumn = tripId is null ? string.Empty : ", trip_id";
        var tripValue = tripId is null ? string.Empty : $", {tripId}";

        return database.ExecuteScalarAsync<long>($"""
            INSERT social.TravelGroups(itinerary_id, host_user_id, name{tripColumn})
            VALUES ({itineraryId}, {hostId}, N'Trip group'{tripValue});
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);
    }

    private static string MigrationPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), MigrationFile);

    private static string RollbackPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), "rollback", MigrationFile);
}