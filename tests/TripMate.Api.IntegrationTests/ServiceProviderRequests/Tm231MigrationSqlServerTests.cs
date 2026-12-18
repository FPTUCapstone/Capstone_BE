using FluentAssertions;

using Microsoft.Data.SqlClient;

using TripMate.Api.IntegrationTests.Infrastructure;

namespace TripMate.Api.IntegrationTests.ServiceProviderRequests;

/// <summary>
/// TM-231 spec §6 and §12.2 B1: the additive, idempotent unified service booking migration and its guarded rollback.
/// The template database already carries every migration, so "legacy" databases are produced by rolling back first.
/// </summary>
public sealed class Tm231MigrationSqlServerTests
{
    private const string MigrationFileName = "20261208_tm231_unified_service_booking.sql";
    private const int CheckViolation = 547;
    private const long OrderNamespace = 7_000_000_000_000_000;

    private const string HostileSetOptions = """
        SET ANSI_NULLS OFF;
        SET ANSI_PADDING OFF;
        SET ANSI_WARNINGS OFF;
        SET ARITHABORT OFF;
        SET CONCAT_NULL_YIELDS_NULL OFF;
        SET QUOTED_IDENTIFIER OFF;
        SET NUMERIC_ROUNDABORT ON;
        """;

    [Fact]
    public async Task MigrationText_IsTransactionalGuardedAndNamesTheContractObjects()
    {
        var migration = await File.ReadAllTextAsync(MigrationPath());

        migration.Should().Contain("SET XACT_ABORT ON");
        migration.Should().Contain("SET QUOTED_IDENTIFIER ON");
        migration.Should().Contain("BEGIN TRANSACTION");
        migration.Should().Contain("COMMIT TRANSACTION");
        migration.Should().Contain("COL_LENGTH(N'commercial.Services', N'payment_policy') IS NULL");
        migration.Should().Contain("COL_LENGTH(N'commercial.ServiceBookings', N'payment_status') IS NULL");
        migration.Should().Contain("OBJECT_ID(N'commercial.ServiceOffers', N'U') IS NULL");
        migration.Should().Contain("OBJECT_ID(N'commercial.ServicePaymentAttempts', N'U') IS NULL");
        migration.Should().Contain("OBJECT_ID(N'payment.OperatorPaymentChannels', N'U') IS NULL",
            "the channel table comes from an earlier migration and must exist first");
        migration.Should().Contain("CK_Services_PaymentPolicy");
        migration.Should().Contain("CK_Services_DepositPercent");
        migration.Should().Contain("UX_ServiceOffers_OpenPerInquiry");
        migration.Should().Contain("UX_ServicePaymentAttempts_ActivePerBooking");
        migration.Should().Contain("UX_ServiceBookings_Offer");
        migration.Should().NotContain("DROP TABLE", "the forward migration never drops a table");
    }

    [Fact]
    public async Task RollbackText_IsTransactionalAndRefusesToEraseTm231Data()
    {
        var rollback = await File.ReadAllTextAsync(RollbackPath());

        rollback.Should().Contain("SET XACT_ABORT ON");
        rollback.Should().Contain("BEGIN TRANSACTION");
        rollback.Should().Contain("COMMIT TRANSACTION");
        rollback.Should().Contain("THROW 51231");
        rollback.Should().Contain("CK_ServiceBookings_RequestStatus");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Upgrade_RunTwiceUnderHostileSetOptions_GivesLegacyRowsTheBackwardCompatibleDefaults()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await database.ExecuteScriptAsync(RollbackPath());
        // Raw SQL: the current EF model already maps the TM-231 columns, the legacy schema does not have them.
        var bookingId = await database.ExecuteScalarAsync<long>("""
            INSERT dbo.Users(role, email, full_name) VALUES ('Traveler', N'tm231-legacy@example.test', N'Legacy Traveler');
            DECLARE @traveler BIGINT = SCOPE_IDENTITY();
            INSERT commercial.ServiceProviders(name, service_category) VALUES (N'Legacy hotel', 'Hotel');
            DECLARE @provider BIGINT = SCOPE_IDENTITY();
            INSERT commercial.Services(provider_id, service_category, name, price_amount, price_unit)
                VALUES (@provider, 'Hotel', N'Legacy room', 500000, 'PerNight');
            DECLARE @service BIGINT = SCOPE_IDENTITY();
            INSERT commercial.ServiceBookings(traveler_user_id, service_id, start_datetime, quantity, total_price, status)
                VALUES (@traveler, @service, '2026-10-01T01:00:00', 1, 500000, 'Confirmed');
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);

        var migration = await File.ReadAllTextAsync(MigrationPath());
        await database.ExecuteNonQueryAsync(HostileSetOptions + Environment.NewLine + migration);
        await database.ExecuteScriptAsync(MigrationPath());

        (await database.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM commercial.Services
            WHERE name = N'Legacy room' AND payment_policy = N'PayAtVenue' AND deposit_percent IS NULL;
            """)).Should().Be(1);
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM commercial.ServiceBookings
            WHERE service_booking_id = {bookingId}
              AND payment_policy = N'PayAtVenue' AND deposit_percent IS NULL
              AND amount_due_online = 0 AND amount_paid = 0
              AND payment_status = N'Unpaid' AND payment_deadline IS NULL AND paid_at IS NULL
              AND cancelled_by IS NULL AND cancellation_reason IS NULL AND cancelled_at IS NULL
              AND refund_status = N'None' AND refund_amount = 0 AND refund_reference IS NULL AND refunded_at IS NULL
              AND offer_id IS NULL;
            """)).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ServicePolicyCheck_AllowsOnlyAWholeDepositPercentBetween10And90()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);

        foreach (var (policy, percent) in new[] { ("Deposit", "NULL"), ("Deposit", "9"), ("Deposit", "91"), ("Full", "50"),
                     ("PayAtVenue", "50"), ("Later", "NULL") })
        {
            var update = () => database.ExecuteNonQueryAsync($"""
                UPDATE commercial.Services SET payment_policy = N'{policy}', deposit_percent = {percent}
                WHERE service_id = {seed.ServiceId};
                """);
            (await update.Should().ThrowAsync<SqlException>($"{policy}/{percent} must be rejected"))
                .Which.Number.Should().Be(CheckViolation);
        }

        foreach (var (policy, percent) in new[] { ("Deposit", "10"), ("Deposit", "90"), ("Full", "NULL"), ("PayAtVenue", "NULL") })
        {
            await database.ExecuteNonQueryAsync($"""
                UPDATE commercial.Services SET payment_policy = N'{policy}', deposit_percent = {percent}
                WHERE service_id = {seed.ServiceId};
                """);
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task BookingChecks_AcceptTheNewStatusesAndRejectUnknownValues()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        var where = $"WHERE service_booking_id = {seed.BookingId};";

        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET status = 'AwaitingPayment' {where}");
        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET status = 'PaymentExpired' {where}");
        await database.ExecuteNonQueryAsync($"""
            UPDATE commercial.ServiceBookings
            SET payment_policy = N'Deposit', deposit_percent = 30, payment_status = N'DepositPaid',
                cancelled_by = N'Provider', refund_status = N'Pending', refund_amount = 10 {where}
            """);

        foreach (var assignment in new[]
                 {
                     "status = 'Bogus'", "payment_status = N'Bogus'", "refund_status = N'Bogus'", "cancelled_by = N'Bogus'",
                     "payment_policy = N'Bogus'", "payment_policy = N'Full', deposit_percent = 30",
                     // NULL must not slip through the CHECK as UNKNOWN.
                     "payment_policy = N'Deposit', deposit_percent = NULL", "deposit_percent = 9", "deposit_percent = 91",
                     "amount_due_online = -1", "amount_paid = -1", "refund_amount = -1",
                 })
        {
            var update = () => database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET {assignment} {where}");
            (await update.Should().ThrowAsync<SqlException>($"'{assignment}' must be rejected"))
                .Which.Number.Should().Be(CheckViolation);
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Offers_AllowOneOpenOfferPerInquiryAndOneBookingPerOffer()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        var inquiryId = await InsertInquiryAsync(database, seed);

        var firstOffer = await InsertOfferAsync(database, seed, inquiryId, "Open");
        var secondOpen = () => InsertOfferAsync(database, seed, inquiryId, "Open");
        (await secondOpen.Should().ThrowAsync<SqlException>()).Which.Number.Should().BeOneOf(2601, 2627);
        await InsertOfferAsync(database, seed, inquiryId, "Withdrawn");

        var badStatus = () => InsertOfferAsync(database, seed, inquiryId, "Bogus");
        (await badStatus.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(CheckViolation);

        await database.ExecuteNonQueryAsync(
            $"UPDATE commercial.ServiceBookings SET offer_id = {firstOffer} WHERE service_booking_id = {seed.BookingId};");
        var secondBookingForOffer = () => database.ExecuteNonQueryAsync($"""
            INSERT INTO commercial.ServiceBookings (traveler_user_id, service_id, start_datetime, quantity, total_price, status, offer_id)
            VALUES ({seed.TravelerId}, {seed.ServiceId}, '2026-12-20T07:00:00', 1, 100000, 'AwaitingPayment', {firstOffer});
            """);
        (await secondBookingForOffer.Should().ThrowAsync<SqlException>()).Which.Number.Should().BeOneOf(2601, 2627);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task PaymentAttempts_UseTheServiceOrderNamespaceAndOneActiveAttemptPerBooking()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        var channelId = await database.ExecuteScalarAsync<long>($"""
            INSERT INTO payment.OperatorPaymentChannels (tour_operator_user_id, status)
            OUTPUT inserted.channel_id VALUES ({seed.ActorId}, 'Ready');
            """);

        await InsertAttemptAsync(database, seed, channelId, OrderNamespace, "Pending", 50_000);

        var secondActive = () => InsertAttemptAsync(database, seed, channelId, OrderNamespace + 1, "Creating", 50_000);
        (await secondActive.Should().ThrowAsync<SqlException>()).Which.Number.Should().BeOneOf(2601, 2627);
        var duplicateOrder = () => InsertAttemptAsync(database, seed, channelId, OrderNamespace, "Expired", 50_000);
        (await duplicateOrder.Should().ThrowAsync<SqlException>()).Which.Number.Should().BeOneOf(2601, 2627);

        foreach (var (orderCode, status, amount) in new[]
                 {
                     (OrderNamespace - 1, "Expired", 50_000L), (OrderNamespace + 1_000_000_000_000, "Expired", 50_000L),
                     (OrderNamespace + 2, "Expired", 0L), (OrderNamespace + 3, "Bogus", 50_000L),
                 })
        {
            var insert = () => InsertAttemptAsync(database, seed, channelId, orderCode, status, amount);
            (await insert.Should().ThrowAsync<SqlException>($"{orderCode}/{status}/{amount} must be rejected"))
                .Which.Number.Should().Be(CheckViolation);
        }

        await InsertAttemptAsync(database, seed, channelId, OrderNamespace + 999_999_999_999, "Expired", 2_000);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rollback_RefusesWhileTm231DataExists_ThenRestoresTheLegacyShape_AndTheMigrationReapplies()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await database.ExecuteNonQueryAsync(
            $"UPDATE commercial.ServiceBookings SET status = 'AwaitingPayment' WHERE service_booking_id = {seed.BookingId};");

        var refused = () => database.ExecuteScriptAsync(RollbackPath());
        (await refused.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(51231);
        (await ColumnExistsAsync(database, "commercial.ServiceBookings", "payment_status")).Should().BeTrue(
            "a refused rollback changes nothing");

        await database.ExecuteNonQueryAsync(
            $"UPDATE commercial.ServiceBookings SET status = 'Confirmed' WHERE service_booking_id = {seed.BookingId};");
        await database.ExecuteNonQueryAsync(
            $"UPDATE commercial.ServiceBookings SET fulfilment_json = N'{{}}' WHERE service_booking_id = {seed.BookingId};");
        (await refused.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(51231);
        await database.ExecuteNonQueryAsync(
            $"UPDATE commercial.ServiceBookings SET fulfilment_json = NULL WHERE service_booking_id = {seed.BookingId};");
        await database.ExecuteScriptAsync(RollbackPath());
        await database.ExecuteScriptAsync(RollbackPath());

        foreach (var column in new[] { "payment_policy", "deposit_percent" })
            (await ColumnExistsAsync(database, "commercial.Services", column)).Should().BeFalse(column);
        foreach (var column in new[]
                 {
                     "payment_policy", "deposit_percent", "amount_due_online", "amount_paid", "payment_status",
                     "payment_deadline", "paid_at", "cancelled_by", "cancellation_reason", "cancelled_at",
                     "refund_status", "refund_amount", "refund_reference", "refunded_at", "offer_id",
                     "refund_settled", "refund_reported", "refund_reported_at", "refund_disputed_at", "fulfilment_json", "needs_review",
                 })
            (await ColumnExistsAsync(database, "commercial.ServiceBookings", column)).Should().BeFalse(column);
        (await database.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM sys.tables
            WHERE object_id IN (OBJECT_ID(N'commercial.ServiceOffers'), OBJECT_ID(N'commercial.ServicePaymentAttempts'));
            """)).Should().Be(0);
        var legacyStatus = () => database.ExecuteNonQueryAsync(
            $"UPDATE commercial.ServiceBookings SET status = 'AwaitingPayment' WHERE service_booking_id = {seed.BookingId};");
        (await legacyStatus.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(CheckViolation);

        await database.ExecuteScriptAsync(MigrationPath());
        (await ColumnExistsAsync(database, "commercial.ServiceBookings", "payment_status")).Should().BeTrue();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Tm225Rerun_KeepsTheWidenedStatusCheck_AndAcceptsTm231Rows()
    {
        // apply-schema.sh reruns every migration; TM-225 must not undo TM-231 or reject its statuses.
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        var where = $"WHERE service_booking_id = {seed.BookingId};";
        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET status = 'AwaitingPayment' {where}");
        var tm225 = Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), "20261114_tm225_service_request_lifecycle.sql");

        await database.ExecuteScriptAsync(tm225);
        await database.ExecuteScriptAsync(tm225);

        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET status = 'PaymentExpired' {where}");
        var unknown = () => database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET status = 'Bogus' {where}");
        (await unknown.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(CheckViolation);
    }

    private static async Task<bool> ColumnExistsAsync(SqlServerTestDatabase database, string table, string column) =>
        await database.ExecuteScalarAsync<int>(
            $"SELECT CASE WHEN COL_LENGTH(N'{table}', N'{column}') IS NULL THEN 0 ELSE 1 END;") == 1;

    private static Task<long> InsertInquiryAsync(SqlServerTestDatabase database, ServiceProviderRequestSqlServerTests.Seed seed) =>
        database.ExecuteScalarAsync<long>($"""
            INSERT INTO commercial.StayInquiries
                (poi_id, traveler_id, arrival, departure, guests, contact_name, contact, submit_key, submit_hash, created_at, status)
            OUTPUT inserted.inquiry_id
            SELECT poi_id, {seed.TravelerId}, '2026-12-20', '2026-12-22', 2, N'Traveler', N'traveler@example.test',
                NEWID(), REPLICATE('a', 64), SYSUTCDATETIME(), 'Sent'
            FROM commercial.Services WHERE service_id = {seed.ServiceId};
            """);

    private static Task<long> InsertOfferAsync(
        SqlServerTestDatabase database, ServiceProviderRequestSqlServerTests.Seed seed, long inquiryId, string status) =>
        database.ExecuteScalarAsync<long>($"""
            INSERT INTO commercial.ServiceOffers
                (stay_inquiry_id, service_id, provider_user_id, start_datetime, end_datetime, quantity, total_price,
                 status, expires_at, created_at)
            OUTPUT inserted.offer_id
            VALUES ({inquiryId}, {seed.ServiceId}, {seed.ActorId}, '2026-12-20T07:00:00', '2026-12-22T05:00:00', 1, 200000,
                '{status}', '2026-12-10T00:00:00', SYSUTCDATETIME());
            """);

    private static Task InsertAttemptAsync(
        SqlServerTestDatabase database, ServiceProviderRequestSqlServerTests.Seed seed, long channelId,
        long orderCode, string status, long amount) =>
        database.ExecuteNonQueryAsync($"""
            INSERT INTO commercial.ServicePaymentAttempts
                (service_booking_id, order_code, gateway, amount_vnd, status, channel_id, channel_version,
                 created_at, updated_at, expires_at)
            VALUES ({seed.BookingId}, {orderCode}, 'PayOS', {amount}, '{status}', {channelId}, 1,
                SYSUTCDATETIME(), SYSUTCDATETIME(), DATEADD(minute, 15, SYSUTCDATETIME()));
            """);

    private static string MigrationPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), MigrationFileName);

    private static string RollbackPath() =>
        Path.Combine(SqlServerTestDatabase.DefaultMigrationsDirectory(), "rollback", MigrationFileName);
}