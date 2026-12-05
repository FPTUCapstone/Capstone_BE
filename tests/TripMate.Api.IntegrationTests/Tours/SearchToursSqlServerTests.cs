using System.Data.Common;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Tours.Search;
using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Api.IntegrationTests.Tours;

public sealed class SearchToursSqlServerTests
{
    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_BookableOnly_FiltersBeforePaginationAndSelectsLaterValidSchedule()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedVisibilityScenarioAsync(database);
        long poiId;
        await using (var seed = database.CreateDbContext())
        {
            var category = PoiCategory.Create("Booking eligibility", null);
            seed.PoiCategories.Add(category);
            var poi = PointOfInterest.Create(category, "Eligible stop", 15.88m, 108.33m, 101, Now);
            seed.PointsOfInterest.Add(poi);
            await seed.SaveChangesAsync();
            poiId = poi.Id;
        }
        await database.ExecuteNonQueryAsync($"""
            INSERT commerce.TourItineraryItems(tour_id,day_no,sequence_no,poi_id,planned_time,stay_duration_minutes)
            VALUES(9007199254740993,1,1,{poiId},'10:00',60),(108,1,1,{poiId},'10:00',60);
            """);
        await using var context = database.CreateDbContext();
        var handler = CreateHandler(context);
        var first = (await handler.Handle(new SearchToursQuery(PageSize: 1, BookableOnly: true), CancellationToken.None)).Value;
        first.TotalCount.Should().Be(1);
        first.TotalPages.Should().Be(1);
        first.Items.Single().RepresentativeScheduleId.Should().Be("7002");
        first.Items.Single().AvailabilityStatus.Should().Be("available");
        var second = (await handler.Handle(new SearchToursQuery(Page: 2, PageSize: 1, BookableOnly: true), CancellationToken.None)).Value;
        second.TotalCount.Should().Be(1);
        second.Items.Should().BeEmpty();
        var fullDate = (await handler.Handle(new SearchToursQuery(DepartureDate: new DateOnly(2026, 9, 19), BookableOnly: true), CancellationToken.None)).Value;
        fullDate.TotalCount.Should().Be(0);
        await database.ExecuteNonQueryAsync("UPDATE commerce.TourItineraryItems SET planned_time = NULL;");
        var invalid = (await handler.Handle(new SearchToursQuery(BookableOnly: true), CancellationToken.None)).Value;
        invalid.TotalCount.Should().Be(0);
    }

    private static readonly DateTimeOffset Now = new(
        2026,
        9,
        18,
        0,
        0,
        0,
        TimeSpan.Zero);

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_Default_EnforcesPublicPredicateAndChoosesAvailableScheduleFirst()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedVisibilityScenarioAsync(database);
        await using var context = database.CreateDbContext();
        var handler = CreateHandler(context);

        var result = await handler.Handle(new SearchToursQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(3);
        result.Value.TotalPages.Should().Be(1);
        result.Value.AsOfUtc.Should().Be(Now.UtcDateTime);
        result.Value.Items.Select(item => item.Title).Should()
            .Equal("Alpha public", "Sold out", "No schedule");

        var first = result.Value.Items[0];
        first.TourId.Should().Be("9007199254740993");
        first.RepresentativeScheduleId.Should().Be("7001");
        first.DepartureAtUtc.Should().Be(
            new DateTime(2026, 9, 19, 1, 0, 0, DateTimeKind.Utc));
        first.AvailabilityStatus.Should().Be("soldOut");
        first.RemainingSlots.Should().Be(0);
        first.BasePrice.Should().Be(1_250_000);
        first.Currency.Should().Be("VND");

        var noSchedule = result.Value.Items[2];
        noSchedule.RepresentativeScheduleId.Should().BeNull();
        noSchedule.DepartureAtUtc.Should().BeNull();
        noSchedule.AvailabilityStatus.Should().Be("noUpcomingSchedule");
        noSchedule.RemainingSlots.Should().BeNull();

        var soldOut = result.Value.Items[1];
        soldOut.RepresentativeScheduleId.Should().Be("7004");
        soldOut.AvailabilityStatus.Should().Be("soldOut");
        soldOut.RemainingSlots.Should().Be(0);

        var dateFiltered = await handler.Handle(
            new SearchToursQuery(DepartureDate: new DateOnly(2026, 9, 20)),
            CancellationToken.None);
        dateFiltered.Value.TotalCount.Should().Be(2);
        dateFiltered.Value.Items.Select(item => item.Title)
            .Should().Equal("Alpha public", "Sold out");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_CombinesLiteralAccentInsensitiveDestinationVietnamDateAndInclusivePriceBounds()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedFilterScenarioAsync(database);
        await using var context = database.CreateDbContext();
        var handler = CreateHandler(context);

        var result = await handler.Handle(
            new SearchToursQuery(
                Destination: "  đà%_nẵng  ",
                DepartureDate: new DateOnly(2026, 9, 20),
                MinPrice: 500_000,
                MaxPrice: 1_000_000,
                Page: 1,
                PageSize: 1),
            CancellationToken.None);

        result.Value.TotalCount.Should().Be(2);
        result.Value.TotalPages.Should().Be(2);
        result.Value.Items.Should().ContainSingle();
        result.Value.Items[0].Title.Should().Be("Literal match");
        result.Value.Items[0].Destinations.Should().Equal("ĐÀ%_Nẵng", "Hội An");
        result.Value.Items[0].BasePrice.Should().Be(500_000);
        result.Value.Items[0].DepartureAtUtc.Should().Be(
            new DateTime(2026, 9, 19, 17, 0, 0, DateTimeKind.Utc));

        var accentInsensitivePage = await handler.Handle(
            new SearchToursQuery(
                Destination: "  đà%_nẵng  ",
                DepartureDate: new DateOnly(2026, 9, 20),
                MinPrice: 500_000,
                MaxPrice: 1_000_000,
                Page: 2,
                PageSize: 1),
            CancellationToken.None);
        accentInsensitivePage.Value.Items.Should().ContainSingle();
        accentInsensitivePage.Value.Items[0].Title.Should().Be("Accent mismatch");

        var injectionAttempt = await handler.Handle(
            new SearchToursQuery(Destination: "%' OR 1=1 --"),
            CancellationToken.None);
        injectionAttempt.Value.TotalCount.Should().Be(0);

        var hoiAn = await handler.Handle(
            new SearchToursQuery(Destination: "Hội An"), CancellationToken.None);
        hoiAn.Value.Items.Select(item => item.Title)
            .Should().Equal("Literal match");
        hoiAn.Value.TotalCount.Should().Be(1);

        var noRegion = await handler.Handle(
            new SearchToursQuery(Destination: "Hải Phòng"), CancellationToken.None);
        noRegion.Value.Items.Should().BeEmpty();

        await database.ExecuteNonQueryAsync(
            "UPDATE commerce.Tours SET destination = N'Hải Phòng' WHERE tour_id = 201;");
        var legacyText = await handler.Handle(
            new SearchToursQuery(Destination: "Hải Phòng"), CancellationToken.None);
        legacyText.Value.TotalCount.Should().Be(0);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_PageBeyondTotal_ReturnsEmptyWithStableCount()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedFilterScenarioAsync(database);
        var gate = new ThumbnailQueryInterceptor();
        await using var context = database.CreateDbContext(gate);
        var handler = CreateHandler(context);

        var result = await handler.Handle(
            new SearchToursQuery(Page: 4, PageSize: 2),
            CancellationToken.None);

        result.Value.Page.Should().Be(4);
        result.Value.TotalCount.Should().Be(4);
        result.Value.TotalPages.Should().Be(2);
        result.Value.Items.Should().BeEmpty();
        gate.MediaQueries.Should().BeEmpty();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_Thumbnail_UsesOnlyActivePrimaryOfPublicTour()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedVisibilityScenarioAsync(database);
        await database.ExecuteNonQueryAsync("""
            INSERT INTO commerce.TourMedia
                (tour_id, cloudinary_public_id, delivery_url, sort_order,
                 is_primary, lifecycle_status, deleted_at, alt_text)
            VALUES
                (9007199254740993, N'tm208/first',
                 N'https://res.cloudinary.com/test/image/upload/first.jpg',
                 1, 0, 'Active', NULL, N'First, not primary'),
                (9007199254740993, N'tm208/cover',
                 N'https://res.cloudinary.com/test/image/upload/cover.jpg',
                 2, 1, 'Active', NULL, N'Approved cover'),
                (102, N'tm208/removed',
                 N'https://res.cloudinary.com/test/image/upload/removed.jpg',
                 1, 1, 'Deleted', '2026-09-17T12:00:00', N'Removed cover'),
                (102, N'tm208/not-promoted',
                 N'https://res.cloudinary.com/test/image/upload/not-promoted.jpg',
                 2, 0, 'Active', NULL, N'Not promoted'),
                (103, N'tm208/unpublished',
                 N'https://res.cloudinary.com/test/image/upload/unpublished.jpg',
                 1, 1, 'Active', NULL, N'Unpublished'),
                (104, N'tm208/draft',
                 N'https://res.cloudinary.com/test/image/upload/draft.jpg',
                 1, 1, 'Active', NULL, N'Draft');

            INSERT INTO catalog.POICategories (name) VALUES (N'TM208 test');
            INSERT INTO catalog.POIs (category_id, name, latitude, longitude)
            SELECT category_id, N'Unrelated POI', 16.0, 108.0
            FROM catalog.POICategories WHERE name = N'TM208 test';
            INSERT INTO catalog.POIPhotos (poi_id, url, sort_order)
            SELECT poi_id, N'https://example.test/poi-not-tour.jpg', 1
            FROM catalog.POIs WHERE name = N'Unrelated POI';
            """);
        await using var context = database.CreateDbContext();
        var result = await CreateHandler(context).Handle(
            new SearchToursQuery(), CancellationToken.None);

        result.Value.TotalCount.Should().Be(3);
        result.Value.Items.Select(item => item.Title).Should()
            .Equal("Alpha public", "Sold out", "No schedule");
        ThumbnailJson(result.Value.Items[0]).GetString().Should().Be(
            "https://res.cloudinary.com/test/image/upload/cover.jpg");
        ThumbnailJson(result.Value.Items[1]).ValueKind.Should().Be(JsonValueKind.Null);
        ThumbnailJson(result.Value.Items[2]).ValueKind.Should().Be(JsonValueKind.Null);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_ThumbnailLookup_IsSingleQueryBoundedToSelectedPage()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedFilterScenarioAsync(database);
        await database.ExecuteNonQueryAsync("""
            INSERT INTO commerce.TourMedia
                (tour_id, cloudinary_public_id, delivery_url, sort_order,
                 is_primary, lifecycle_status, alt_text)
            SELECT tour_id,
                   CONCAT(N'tm208/tour/', tour_id),
                   CONCAT(N'https://res.cloudinary.com/test/image/upload/', tour_id, N'.jpg'),
                   1, 1, 'Active', N'Cover'
            FROM commerce.Tours WHERE tour_id BETWEEN 201 AND 204;
            """);
        var gate = new ThumbnailQueryInterceptor();
        await using var context = database.CreateDbContext(gate);
        var result = await CreateHandler(context).Handle(
            new SearchToursQuery(Page: 2, PageSize: 1), CancellationToken.None);

        result.Value.Page.Should().Be(2);
        result.Value.TotalCount.Should().Be(4);
        result.Value.TotalPages.Should().Be(4);
        result.Value.Items.Should().ContainSingle();
        var item = result.Value.Items[0];
        ThumbnailJson(item).GetString().Should().Be(
            $"https://res.cloudinary.com/test/image/upload/{item.TourId}.jpg");
        gate.MediaQueries.Should().ContainSingle();
        gate.MediaParameterValues.Should().ContainSingle();
        gate.MediaParameterValues[0].Should().Contain(item.TourId);
        gate.MediaQueries[0].Should().NotContain("cloudinary_public_id")
            .And.NotContain("alt_text")
            .And.NotContain("POIPhotos");
    }

    private static JsonElement ThumbnailJson(TourSearchItemDto item) =>
        JsonSerializer.SerializeToElement(
            item,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("thumbnailUrl");

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_OneAvailabilityFailure_KeepsThatTourUnknownAndOtherToursNormal()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedVisibilityScenarioAsync(database);
        await database.ExecuteNonQueryAsync("""
            UPDATE commerce.TourSchedules
            SET status = 'EmergencyStopped'
            WHERE schedule_id = 7004;
            """);
        await using var context = database.CreateDbContext();
        var handler = CreateHandler(context);

        var result = await handler.Handle(new SearchToursQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(3);
        result.Value.Items.Select(item => item.Title).Should()
            .Equal("Alpha public", "No schedule", "Sold out");

        var healthy = result.Value.Items[0];
        healthy.RepresentativeScheduleId.Should().Be("7001");
        healthy.AvailabilityStatus.Should().Be("soldOut");
        healthy.RemainingSlots.Should().Be(0);

        var failed = result.Value.Items[2];
        failed.RepresentativeScheduleId.Should().BeNull();
        failed.DepartureAtUtc.Should().BeNull();
        failed.AvailabilityStatus.Should().Be("unknown");
        failed.RemainingSlots.Should().BeNull();

        var noSchedule = result.Value.Items[1];
        noSchedule.AvailabilityStatus.Should().Be("noUpcomingSchedule");

        await database.ExecuteNonQueryAsync("""
            UPDATE commerce.TourSchedules
            SET status = 'Scheduled'
            WHERE schedule_id = 7004;
            """);
        await using var recoveredContext = database.CreateDbContext();
        var recovered = await CreateHandler(recoveredContext)
            .Handle(new SearchToursQuery(), CancellationToken.None);
        var recoveredTour = recovered.Value.Items.Single(item => item.Title == "Sold out");
        recoveredTour.RepresentativeScheduleId.Should().Be("7004");
        recoveredTour.AvailabilityStatus.Should().Be("soldOut");
        recoveredTour.RemainingSlots.Should().Be(0);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_DepartureDate_PagesAvailabilityUnknownAfterDatedTours()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedVisibilityScenarioAsync(database);
        await database.ExecuteNonQueryAsync("""
            UPDATE commerce.TourSchedules
            SET status = 'EmergencyStopped'
            WHERE schedule_id = 7004;
            """);

        await using var firstContext = database.CreateDbContext();
        var first = await CreateHandler(firstContext).Handle(
            new SearchToursQuery(
                Sort: SearchToursQuery.SortDepartureDate,
                Page: 1,
                PageSize: 1),
            CancellationToken.None);
        await using var secondContext = database.CreateDbContext();
        var second = await CreateHandler(secondContext).Handle(
            new SearchToursQuery(
                Sort: SearchToursQuery.SortDepartureDate,
                Page: 2,
                PageSize: 1),
            CancellationToken.None);
        await using var thirdContext = database.CreateDbContext();
        var third = await CreateHandler(thirdContext).Handle(
            new SearchToursQuery(
                Sort: SearchToursQuery.SortDepartureDate,
                Page: 3,
                PageSize: 1),
            CancellationToken.None);

        first.Value.Items.Should().ContainSingle()
            .Which.Title.Should().Be("Alpha public");
        first.Value.Items[0].DepartureAtUtc.Should().NotBeNull();
        second.Value.Items.Should().ContainSingle()
            .Which.Title.Should().Be("No schedule");
        second.Value.Items[0].DepartureAtUtc.Should().BeNull();
        third.Value.Items.Should().ContainSingle()
            .Which.Title.Should().Be("Sold out");
        third.Value.Items[0].AvailabilityStatus.Should().Be("unknown");
        third.Value.Items[0].RepresentativeScheduleId.Should().BeNull();
        third.Value.Items[0].DepartureAtUtc.Should().BeNull();
        third.Value.Items[0].RemainingSlots.Should().BeNull();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_CompletedSnapshot_RemainsConsistentAndNextSnapshotReflectsTransition()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedVisibilityScenarioAsync(database);
        await using var firstContext = database.CreateDbContext();
        var completedSnapshot = await CreateHandler(firstContext).Handle(
            new SearchToursQuery(
                Sort: SearchToursQuery.SortDepartureDate,
                Page: 2,
                PageSize: 1),
            CancellationToken.None);

        completedSnapshot.Value.Items.Should().ContainSingle()
            .Which.Title.Should().Be("Sold out");
        completedSnapshot.Value.Items[0].DepartureAtUtc.Should().NotBeNull();

        await database.ExecuteNonQueryAsync("""
            UPDATE commerce.TourSchedules
            SET status = 'EmergencyStopped'
            WHERE schedule_id = 7004;
            """);

        completedSnapshot.Value.Items[0].Title.Should().Be("Sold out");
        completedSnapshot.Value.Items[0].DepartureAtUtc.Should().NotBeNull();

        await using var nextContext = database.CreateDbContext();
        var nextSnapshot = await CreateHandler(nextContext).Handle(
            new SearchToursQuery(
                Sort: SearchToursQuery.SortDepartureDate,
                Page: 2,
                PageSize: 1),
            CancellationToken.None);
        nextSnapshot.Value.Items.Should().ContainSingle()
            .Which.Title.Should().Be("No schedule");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_HistoricalCompletedSchedule_RemainsDateFilterEligibleAndNonBookable()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedVisibilityScenarioAsync(database);
        await database.ExecuteNonQueryAsync("""
            UPDATE commerce.TourSchedules
            SET status = 'Completed'
            WHERE schedule_id = 7001;
            """);
        await using var context = database.CreateDbContext();

        var result = await CreateHandler(context).Handle(
            new SearchToursQuery(
                Destination: "Đà Nẵng",
                DepartureDate: new DateOnly(2026, 9, 19),
                Sort: SearchToursQuery.SortDepartureDate),
            CancellationToken.None);

        result.Value.TotalCount.Should().Be(1);
        result.Value.Items.Should().ContainSingle();
        result.Value.Items[0].Title.Should().Be("Alpha public");
        result.Value.Items[0].AvailabilityStatus.Should().Be("unknown");
        result.Value.Items[0].RepresentativeScheduleId.Should().BeNull();
        result.Value.Items[0].DepartureAtUtc.Should().BeNull();
        result.Value.Items[0].RemainingSlots.Should().BeNull();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_AvailabilityProviderFailure_PropagatesAsGlobalSearchFailure()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedVisibilityScenarioAsync(database);
        var interceptor = new FailAvailabilityQueryInterceptor();
        await using var context = database.CreateDbContext(interceptor);
        var handler = CreateHandler(context);

        Func<Task> action = async () =>
            await handler.Handle(new SearchToursQuery(), CancellationToken.None);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Simulated global availability provider failure.");
        interceptor.FailureCount.Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_CorruptCapacity_DefenseInDepthFailsClosedWithoutBookableSchedule()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedVisibilityScenarioAsync(database);
        await database.ExecuteNonQueryAsync("""
            ALTER TABLE commerce.TourSchedules
                NOCHECK CONSTRAINT CK_TourSchedules_CapacityWithinLimit;
            UPDATE commerce.TourSchedules
            SET reserved_capacity = total_capacity + 1
            WHERE tour_id = 108;
            """);
        await using var context = database.CreateDbContext();
        var handler = CreateHandler(context);

        var result = await handler.Handle(
            new SearchToursQuery(Destination: "Huế"),
            CancellationToken.None);

        result.Value.Items.Should().ContainSingle();
        var item = result.Value.Items[0];
        item.AvailabilityStatus.Should().Be("unknown");
        item.RepresentativeScheduleId.Should().BeNull();
        item.DepartureAtUtc.Should().BeNull();
        item.RemainingSlots.Should().BeNull();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_SerializableSnapshot_PreventsPublicationChangeBetweenCountAndPage()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedFilterScenarioAsync(database);
        var gate = new PauseAfterCountInterceptor();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(database.ConnectionString)
            .AddInterceptors(gate)
            .Options;
        await using var context = new ApplicationDbContext(options);
        var handler = CreateHandler(context);

        var searchTask = handler.Handle(
            new SearchToursQuery(
                DepartureDate: new DateOnly(2026, 9, 20),
                PageSize: 10),
            CancellationToken.None);

        await gate.CountCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        SqlException lockException;
        try
        {
            lockException = await AttemptBlockedPublicationChangeAsync(database.ConnectionString);
        }
        finally
        {
            gate.ReleasePageQuery.TrySetResult();
        }

        lockException.Number.Should().Be(1222);
        var result = await searchTask.WaitAsync(TimeSpan.FromSeconds(10));
        result.Value.TotalCount.Should().Be(3);
        result.Value.Items.Should().HaveCount(3);
        gate.ReaderCommandCount.Should().Be(4);
        gate.PageSql.Should().Contain("ORDER BY");
        gate.AvailabilityExecutedInsideTransaction.Should().BeTrue();

        await database.ExecuteNonQueryAsync(
            "UPDATE commerce.Tours SET status = 'Inactive' WHERE tour_id = 201;");
        await using var afterContext = database.CreateDbContext();
        var afterHandler = CreateHandler(afterContext);
        var after = await afterHandler.Handle(
            new SearchToursQuery(DepartureDate: new DateOnly(2026, 9, 20)),
            CancellationToken.None);
        after.Value.TotalCount.Should().Be(2);
    }

    private static SearchToursQueryHandler CreateHandler(IApplicationDbContext context) =>
        new(
            context,
            new FixedClock(Now),
            NullLogger<SearchToursQueryHandler>.Instance);

    private static async Task SeedVisibilityScenarioAsync(SqlServerTestDatabase database)
    {
        await database.ExecuteNonQueryAsync("""
            SET IDENTITY_INSERT dbo.Users ON;
            INSERT INTO dbo.Users (user_id, role, email, full_name, status)
            VALUES
                (101, 'TourOperator', N'active@example.test', N'Active operator', 'Active'),
                (102, 'TourOperator', N'locked@example.test', N'Locked operator', 'Locked'),
                (103, 'TourOperator', N'pending@example.test', N'Pending operator', 'Active');
            SET IDENTITY_INSERT dbo.Users OFF;

            INSERT INTO dbo.OperatorProfiles
                (user_id, company_name, tax_code, business_license_no, approval_status)
            VALUES
                (101, N'Visible Travel', N'TAX-101', N'LIC-101', 'Approved'),
                (102, N'Locked Travel', N'TAX-102', N'LIC-102', 'Approved'),
                (103, N'Pending Travel', N'TAX-103', N'LIC-103', 'PendingApproval');

            SET IDENTITY_INSERT commerce.Tours ON;
            INSERT INTO commerce.Tours
                (tour_id, operator_user_id, title, destination, base_price,
                 duration_days, status, published_at)
            VALUES
                (9007199254740993, 101, N'Alpha public', N'Đà Nẵng', 1250000, 3,
                 'Approved', '2026-09-17T00:00:00'),
                (102, 101, N'No schedule', NULL, 900000, 2,
                 'Approved', '2026-09-17T00:00:00'),
                (103, 101, N'No publication', N'Huế', 900000, 2,
                 'Approved', NULL),
                (104, 101, N'Draft tour', N'Huế', 900000, 2,
                 'Draft', '2026-09-17T00:00:00'),
                (105, 102, N'Locked owner', N'Huế', 900000, 2,
                 'Approved', '2026-09-17T00:00:00'),
                (106, 103, N'Pending owner', N'Huế', 900000, 2,
                 'Approved', '2026-09-17T00:00:00'),
                (107, 101, N'Future publication', N'Huế', 900000, 2,
                 'Approved', '2026-09-19T00:00:00'),
                (108, 101, N'Sold out', N'Huế', 700000, 1,
                 'Approved', '2026-09-17T00:00:00');
            SET IDENTITY_INSERT commerce.Tours OFF;

            INSERT INTO catalog.Destinations (name) VALUES (N'Đà Nẵng'), (N'Huế');
            INSERT INTO commerce.TourDestinations (tour_id, destination_id, sequence_no)
            SELECT 9007199254740993, destination_id, 1
            FROM catalog.Destinations WHERE name = N'Đà Nẵng';
            INSERT INTO commerce.TourDestinations (tour_id, destination_id, sequence_no)
            SELECT tour_id, destination_id, 1
            FROM commerce.Tours CROSS JOIN catalog.Destinations
            WHERE tour_id IN (103, 104, 105, 106, 107, 108) AND name = N'Huế';

            SET IDENTITY_INSERT commerce.TourSchedules ON;
            INSERT INTO commerce.TourSchedules
                (schedule_id, tour_id, start_datetime, end_datetime,
                 total_capacity, reserved_capacity, status)
            VALUES
                (7001, 9007199254740993, '2026-09-19T01:00:00', '2026-09-22T01:00:00',
                 10, 10, 'Scheduled'),
                (7002, 9007199254740993, '2026-09-20T02:00:00', '2026-09-23T02:00:00',
                 10, 2, 'Scheduled'),
                (7003, 9007199254740993, '2026-09-18T01:00:00', '2026-09-21T01:00:00',
                 10, 0, 'Cancelled'),
                (7004, 108, '2026-09-19T02:00:00', '2026-09-20T02:00:00',
                 8, 8, 'Scheduled'),
                (7005, 108, '2026-09-20T02:00:00', '2026-09-21T02:00:00',
                 8, 8, 'Scheduled');
            SET IDENTITY_INSERT commerce.TourSchedules OFF;
            """);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_DateFilterWithoutBookableOnly_ExcludesADepartureAlreadyInThePast()
    {
        // TM-70 finding P1-TM70-1: hasDates alone (bookableOnly=false, the Web/Mobile default)
        // must still exclude a schedule whose StartAtUtc already passed "now" — even when that
        // StartAtUtc still falls inside the caller's own [StartDate, EndDate] window.
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await database.ExecuteNonQueryAsync("""
            SET IDENTITY_INSERT dbo.Users ON;
            INSERT INTO dbo.Users (user_id, role, email, full_name, status)
            VALUES (301, 'TourOperator', N'pasttest@example.test', N'Past-date operator', 'Active');
            SET IDENTITY_INSERT dbo.Users OFF;

            INSERT INTO dbo.OperatorProfiles
                (user_id, company_name, tax_code, business_license_no, approval_status)
            VALUES (301, N'Past Date Tours', N'TAX-301', N'LIC-301', 'Approved');

            SET IDENTITY_INSERT commerce.Tours ON;
            INSERT INTO commerce.Tours
                (tour_id, operator_user_id, title, destination, base_price,
                 duration_days, status, published_at)
            VALUES
                (301, 301, N'Already departed', N'Past Town', 500000, 1,
                 'Approved', '2026-09-01T00:00:00');
            SET IDENTITY_INSERT commerce.Tours OFF;

            INSERT INTO commerce.TourSchedules
                (tour_id, start_datetime, end_datetime,
                 total_capacity, reserved_capacity, status)
            VALUES
                -- Inside the [2026-09-10, 2026-09-16] filter window the test queries below, but
                -- already before FixedClock's Now (2026-09-18) — this is the past departure.
                (301, '2026-09-12T08:00:00', '2026-09-12T18:00:00', 5, 0, 'Scheduled');
            """);

        await using var context = database.CreateDbContext();
        var handler = CreateHandler(context);

        var result = (await handler.Handle(new SearchToursQuery(
            StartDate: new DateOnly(2026, 9, 10),
            EndDate: new DateOnly(2026, 9, 16),
            BookableOnly: false), CancellationToken.None)).Value;

        result.TotalCount.Should().Be(0);
        result.Items.Should().BeEmpty();
    }

    private static async Task SeedFilterScenarioAsync(SqlServerTestDatabase database)
    {
        await database.ExecuteNonQueryAsync("""
            SET IDENTITY_INSERT dbo.Users ON;
            INSERT INTO dbo.Users (user_id, role, email, full_name, status)
            VALUES (201, 'TourOperator', N'filter@example.test', N'Filter operator', 'Active');
            SET IDENTITY_INSERT dbo.Users OFF;

            INSERT INTO dbo.OperatorProfiles
                (user_id, company_name, tax_code, business_license_no, approval_status)
            VALUES (201, N'Filter Travel', N'TAX-201', N'LIC-201', 'Approved');

            SET IDENTITY_INSERT commerce.Tours ON;
            INSERT INTO commerce.Tours
                (tour_id, operator_user_id, title, destination, base_price,
                 duration_days, status, published_at)
            VALUES
                (201, 201, N'Literal match', N'ĐÀ%_Nẵng', 500000, 1,
                 'Approved', '2026-09-17T00:00:00'),
                (202, 201, N'Accent mismatch', N'Da%_Nang', 500000, 1,
                 'Approved', '2026-09-17T00:00:00'),
                (203, 201, N'Above price', N'Đà%_Nẵng', 1000001, 1,
                 'Approved', '2026-09-17T00:00:00'),
                (204, 201, N'Upper boundary excluded', N'Đà%_Nẵng', 750000, 1,
                 'Approved', '2026-09-17T00:00:00');
            SET IDENTITY_INSERT commerce.Tours OFF;

            INSERT INTO catalog.Destinations (name)
            VALUES (N'ĐÀ%_Nẵng'), (N'Hội An'), (N'Da%_Nang');
            INSERT INTO commerce.TourDestinations (tour_id, destination_id, sequence_no)
            SELECT 201, destination_id, 1 FROM catalog.Destinations WHERE name = N'ĐÀ%_Nẵng';
            INSERT INTO commerce.TourDestinations (tour_id, destination_id, sequence_no)
            SELECT 201, destination_id, 2 FROM catalog.Destinations WHERE name = N'Hội An';
            INSERT INTO commerce.TourDestinations (tour_id, destination_id, sequence_no)
            SELECT 202, destination_id, 1 FROM catalog.Destinations WHERE name = N'Da%_Nang';
            INSERT INTO commerce.TourDestinations (tour_id, destination_id, sequence_no)
            SELECT tour_id, destination_id, 1
            FROM commerce.Tours CROSS JOIN catalog.Destinations
            WHERE tour_id IN (203, 204) AND name = N'Đà%_Nẵng';

            INSERT INTO commerce.TourSchedules
                (tour_id, start_datetime, end_datetime,
                 total_capacity, reserved_capacity, status)
            VALUES
                (201, '2026-09-19T17:00:00', '2026-09-20T17:00:00', 5, 0, 'Scheduled'),
                (202, '2026-09-19T18:00:00', '2026-09-20T18:00:00', 5, 0, 'Scheduled'),
                (203, '2026-09-19T19:00:00', '2026-09-20T19:00:00', 5, 0, 'Scheduled'),
                (204, '2026-09-20T17:00:00', '2026-09-21T17:00:00', 5, 0, 'Scheduled');
            """);
    }

    private static async Task<SqlException> AttemptBlockedPublicationChangeAsync(
        string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SET LOCK_TIMEOUT 1500;
            UPDATE commerce.Tours SET status = 'Inactive' WHERE tour_id = 201;
            """;

        Func<Task> action = async () => await command.ExecuteNonQueryAsync();
        var assertion = await action.Should().ThrowAsync<SqlException>();
        assertion.Which.Message.Should().Contain("Lock request time out period exceeded");
        return assertion.Which;
    }

    private sealed class PauseAfterCountInterceptor : DbCommandInterceptor
    {
        private int _readerCommandCount;
        private int _availabilityExecutedInsideTransaction;
        private string? _pageSql;

        public TaskCompletionSource CountCompleted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleasePageQuery { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public int ReaderCommandCount => Volatile.Read(ref _readerCommandCount);

        public string? PageSql => _pageSql;

        public bool AvailabilityExecutedInsideTransaction =>
            Volatile.Read(ref _availabilityExecutedInsideTransaction) == 1;

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _readerCommandCount);

            if (command.CommandText.Contains(
                    SearchToursQueryHandler.AvailabilitySnapshotQueryTag,
                    StringComparison.Ordinal)
                && command.Transaction is not null)
            {
                Interlocked.Exchange(ref _availabilityExecutedInsideTransaction, 1);
            }

            if (_pageSql is null
                && command.CommandText.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase))
            {
                _pageSql = command.CommandText;
            }

            if (command.CommandText.Contains("COUNT_BIG", StringComparison.OrdinalIgnoreCase))
            {
                CountCompleted.TrySetResult();
                await ReleasePageQuery.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }

    private sealed class ThumbnailQueryInterceptor : DbCommandInterceptor
    {
        public List<string> MediaQueries { get; } = [];

        public List<string> MediaParameterValues { get; } = [];

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("TourMedia", StringComparison.Ordinal))
            {
                MediaQueries.Add(command.CommandText);
                MediaParameterValues.AddRange(command.Parameters.Cast<DbParameter>()
                    .Select(parameter => parameter.Value?.ToString() ?? string.Empty));
            }

            return new ValueTask<DbDataReader>(result);
        }
    }

    private sealed class FailAvailabilityQueryInterceptor : DbCommandInterceptor
    {
        private int _failureCount;

        public int FailureCount => Volatile.Read(ref _failureCount);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(
                    SearchToursQueryHandler.AvailabilitySnapshotQueryTag,
                    StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _failureCount);
                throw new InvalidOperationException(
                    "Simulated global availability provider failure.");
            }

            return new ValueTask<InterceptionResult<DbDataReader>>(result);
        }
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }
}