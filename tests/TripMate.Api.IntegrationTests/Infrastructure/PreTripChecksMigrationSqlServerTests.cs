using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Infrastructure;

/// <summary>TM-234 slice B: <c>trip.PreTripChecks</c> script, rollback and the one-check-per-chain-and-date index.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class PreTripChecksMigrationSqlServerTests
{
    private const string MigrationName = "20261209_tm234_pre_trip_checks.sql";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_RerunsAndRollbackRoundTrips()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var migrations = SqlServerTestDatabase.DefaultMigrationsDirectory();
        var migration = await File.ReadAllTextAsync(Path.Combine(migrations, MigrationName));
        var rollback = await File.ReadAllTextAsync(Path.Combine(migrations, "rollback", MigrationName));

        // The test database already has every migration applied: run it again, roll back, re-apply.
        await database.ExecuteNonQueryAsync(migration);
        await database.ExecuteNonQueryAsync(rollback);
        await database.ExecuteNonQueryAsync(rollback);
        await database.ExecuteNonQueryAsync(migration);

        await using var context = database.CreateDbContext();
        (await context.ItineraryPreTripChecks.CountAsync()).Should().Be(0);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task OneCheckPerChainAndDate_IsEnforcedAndRoundTripsUtcAndNotification()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var itineraryId = await SeedAsync(database);
        var checkedAt = new DateTimeOffset(2026, 12, 9, 12, 15, 0, TimeSpan.Zero);
        var date = new DateOnly(2026, 12, 10);

        await using (var context = database.CreateDbContext())
        {
            var notification = new Notification
            {
                UserId = 1,
                Channel = NotificationChannel.InApp,
                Type = Notification.PreTripCheckType,
                RelatedEntityType = Notification.ItineraryRelatedEntityType,
                RelatedEntityId = itineraryId,
                CreatedAtUtc = checkedAt,
            };
            context.Notifications.Add(notification);
            context.ItineraryPreTripChecks.Add(ItineraryPreTripCheck.Create(
                1, ItineraryPreTripCheck.ChainKeyFor(null, itineraryId), itineraryId, date,
                ItineraryPreTripCheck.WarningOutcome, 1, checkedAt, notification));
            await context.SaveChangesAsync();
        }

        await using (var context = database.CreateDbContext())
        {
            var saved = await context.ItineraryPreTripChecks.SingleAsync();
            saved.CheckedAtUtc.Should().Be(checkedAt);
            saved.CheckedAtUtc.Offset.Should().Be(TimeSpan.Zero);
            saved.LocalDate.Should().Be(date);
            saved.NotificationId.Should().NotBeNull();

            context.ItineraryPreTripChecks.Add(ItineraryPreTripCheck.Create(
                1, saved.ChainKey, itineraryId, date, ItineraryPreTripCheck.NoRiskOutcome, 0, checkedAt, null));
            var duplicate = () => context.SaveChangesAsync();
            var thrown = await duplicate.Should().ThrowAsync<DbUpdateException>();
            context.IsPreTripCheckUniqueConflict(thrown.Which).Should().BeTrue();
        }
    }

    private static async Task<long> SeedAsync(SqlServerTestDatabase database)
    {
        await database.ExecuteNonQueryAsync("""
            SET IDENTITY_INSERT dbo.Users ON;
            INSERT INTO dbo.Users (user_id, role, email, full_name, status)
            VALUES (1, 'Traveler', 'tm234-migration@example.com', 'TM-234 Traveler', 'Active');
            SET IDENTITY_INSERT dbo.Users OFF;

            SET IDENTITY_INSERT planning.Itineraries ON;
            INSERT INTO planning.Itineraries
                (itinerary_id, traveler_user_id, source_type, title, status, version)
            VALUES (1, 1, 'Manual', 'Tomorrow', 'Active', 1);
            SET IDENTITY_INSERT planning.Itineraries OFF;
            """);
        return 1;
    }
}