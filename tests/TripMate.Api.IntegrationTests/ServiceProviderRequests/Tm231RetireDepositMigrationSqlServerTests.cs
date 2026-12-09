using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;

namespace TripMate.Api.IntegrationTests.ServiceProviderRequests;

/// <summary>TM-231: retiring the percentage deposit moves services back to PayAtVenue and keeps existing bookings.</summary>
public sealed class Tm231RetireDepositMigrationSqlServerTests
{
    private const string MigrationFileName = "20261210_tm231_retire_deposit_policy.sql";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Migration_MovesDepositServicesToPayAtVenue_KeepsDepositBookings_AndRerunsQuietly()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await database.ExecuteNonQueryAsync($"""
            UPDATE commercial.Services SET payment_policy = N'Deposit', deposit_percent = 30 WHERE service_id = {seed.ServiceId};
            UPDATE commercial.ServiceBookings SET payment_policy = N'Deposit', deposit_percent = 30,
                amount_due_online = 37037, amount_paid = 37037, payment_status = N'DepositPaid'
            WHERE service_booking_id = {seed.BookingId};
            """);

        await database.ExecuteScriptAsync(MigrationPath());
        await database.ExecuteScriptAsync(MigrationPath());

        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM commercial.Services
            WHERE service_id = {seed.ServiceId} AND payment_policy = N'PayAtVenue' AND deposit_percent IS NULL;
            """)).Should().Be(1);
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM commercial.ServiceBookings
            WHERE service_booking_id = {seed.BookingId} AND payment_policy = N'Deposit' AND deposit_percent = 30
                AND payment_status = N'DepositPaid' AND amount_paid = 37037;
            """)).Should().Be(1, "a booking keeps the policy it was made with");
    }

    private static string MigrationPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), MigrationFileName);
}