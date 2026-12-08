using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Itineraries.PreTripCheck;
using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

public sealed class PreTripCheckScannerTests
{
    private const long OwnerId = 7;

    // 09/12/2026 19:15 local (UTC+7).
    private static readonly DateTimeOffset EveningScan = new(2026, 12, 9, 12, 15, 0, TimeSpan.Zero);

    // 10/12/2026 09:00 local.
    private static readonly DateTimeOffset TomorrowMorning = new(2026, 12, 10, 2, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Tomorrow = new(2026, 12, 10);

    [Fact]
    public async Task Scan_BeforeTheWindowOpens_DoesNothing()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        await AddManualAsync(db, TomorrowMorning);
        var evaluator = new StubEvaluator(Warning);

        // 18:59 local.
        var checkedCount = await CreateScanner(db, evaluator, EveningScan.AddMinutes(-16)).ScanAsync(CancellationToken.None);

        checkedCount.Should().Be(0);
        evaluator.Calls.Should().BeEmpty();
        (await db.ItineraryPreTripChecks.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Scan_WhenDisabled_DoesNothing()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        await AddManualAsync(db, TomorrowMorning);
        var evaluator = new StubEvaluator(Warning);

        await CreateScanner(db, evaluator, EveningScan, enabled: false).ScanAsync(CancellationToken.None);

        evaluator.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Scan_Warning_RecordsTheCheckAndQueuesOneInAppAndOnePushNotice()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        var itinerary = await AddManualAsync(db, TomorrowMorning);

        var checkedCount = await CreateScanner(db, new StubEvaluator(Warning), EveningScan).ScanAsync(CancellationToken.None);

        checkedCount.Should().Be(1);
        var check = await db.ItineraryPreTripChecks.SingleAsync();
        check.ChainKey.Should().Be($"IT:{itinerary.Id}");
        check.ItineraryId.Should().Be(itinerary.Id);
        check.LocalDate.Should().Be(Tomorrow);
        check.Outcome.Should().Be(ItineraryPreTripCheck.WarningOutcome);
        check.WarningCount.Should().Be(1);
        check.CheckedAtUtc.Should().Be(EveningScan);
        var notifications = await db.Notifications.OrderBy(item => item.Channel).ToListAsync();
        notifications.Select(item => item.Channel).Should().Equal(NotificationChannel.Push, NotificationChannel.InApp);
        check.NotificationId.Should().Be(notifications.Single(item => item.Channel == NotificationChannel.InApp).Id);
        // The in-memory test model has no AlertDeliveryWork -> Notification foreign key; the SQL Server test checks it.
        var work = await db.AlertDeliveryWork.SingleAsync();
        work.Notification.Channel.Should().Be(NotificationChannel.Push);
        work.NextAttemptAtUtc.Should().Be(EveningScan);
    }

    [Fact]
    public async Task Scan_NoRisk_RecordsTheCheckWithoutANotice()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        await AddManualAsync(db, TomorrowMorning);

        await CreateScanner(db, new StubEvaluator(NoRisk), EveningScan).ScanAsync(CancellationToken.None);

        (await db.ItineraryPreTripChecks.SingleAsync()).Outcome.Should().Be(ItineraryPreTripCheck.NoRiskOutcome);
        (await db.Notifications.CountAsync()).Should().Be(0);
        (await db.AlertDeliveryWork.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Scan_Twice_ChecksAndNotifiesOnce()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        await AddManualAsync(db, TomorrowMorning);
        var evaluator = new StubEvaluator(Warning);

        await CreateScanner(db, evaluator, EveningScan).ScanAsync(CancellationToken.None);
        await CreateScanner(db, evaluator, EveningScan.AddMinutes(15)).ScanAsync(CancellationToken.None);

        evaluator.Calls.Should().HaveCount(1);
        (await db.Notifications.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Scan_AfterTheItineraryWasAdjusted_DoesNotNotifyTheChainAgain()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        var request = await AddRequestAsync(db);
        await AddCspAsync(db, request, version: 1, TomorrowMorning);
        var evaluator = new StubEvaluator(Warning);
        await CreateScanner(db, evaluator, EveningScan).ScanAsync(CancellationToken.None);

        // The Traveler swaps a stop: a new version of the same chain.
        var adjusted = await AddCspAsync(db, request, version: 2, TomorrowMorning);
        await CreateScanner(db, evaluator, EveningScan.AddMinutes(15)).ScanAsync(CancellationToken.None);

        evaluator.Calls.Should().HaveCount(1);
        (await db.ItineraryPreTripChecks.SingleAsync()).ChainKey.Should().Be($"SR:{request.Id}");
        adjusted.Version.Should().Be(2);
    }

    [Fact]
    public async Task Scan_OnlyTheCurrentVersionOfAChainIsChecked()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        var request = await AddRequestAsync(db);
        await AddCspAsync(db, request, version: 1, TomorrowMorning);
        var current = await AddCspAsync(db, request, version: 2, TomorrowMorning);
        var evaluator = new StubEvaluator(Warning);

        await CreateScanner(db, evaluator, EveningScan).ScanAsync(CancellationToken.None);

        evaluator.Calls.Should().Equal(current.Id);
    }

    [Fact]
    public async Task Scan_IgnoresItinerariesOutOfScope()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        await AddManualAsync(db, TomorrowMorning, Itinerary.DraftStatus);
        await AddManualAsync(db, TomorrowMorning, Itinerary.CancelledStatus);
        await AddManualAsync(db, TomorrowMorning, Itinerary.CompletedStatus);
        await AddManualAsync(db, TomorrowMorning.AddDays(1));
        await AddManualAsync(db, TomorrowMorning.AddDays(-1));
        await AddBookedTourAsync(db, TomorrowMorning);
        var request = await AddRequestAsync(db);
        await AddCspAsync(db, request, version: 1, TomorrowMorning);
        // The chain's current version is still a draft (regenerated, not accepted): not checked.
        await AddCspAsync(db, request, version: 2, TomorrowMorning, accept: false);
        var evaluator = new StubEvaluator(Warning);

        await CreateScanner(db, evaluator, EveningScan).ScanAsync(CancellationToken.None);

        evaluator.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Scan_TwoItinerariesForTheSameDay_AreCheckedSeparately()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        var first = await AddManualAsync(db, TomorrowMorning);
        var second = await AddManualAsync(db, TomorrowMorning.AddHours(6));
        var evaluator = new StubEvaluator(Warning);

        await CreateScanner(db, evaluator, EveningScan).ScanAsync(CancellationToken.None);

        evaluator.Calls.Should().Equal(first.Id, second.Id);
        (await db.Notifications.CountAsync()).Should().Be(4);
    }

    [Fact]
    public async Task Scan_LockedOwner_IsSkipped()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db, AccountStatus.Locked);
        await AddManualAsync(db, TomorrowMorning);
        var evaluator = new StubEvaluator(Warning);

        await CreateScanner(db, evaluator, EveningScan).ScanAsync(CancellationToken.None);

        evaluator.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Scan_WeatherUnavailableWithoutClosure_RetriesUntilTheLastScanOfTheWindow()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        await AddManualAsync(db, TomorrowMorning);
        var evaluator = new StubEvaluator(id => new PreTripCheckResult(id, "2026-12-10", false, [], []));

        await CreateScanner(db, evaluator, EveningScan).ScanAsync(CancellationToken.None);
        (await db.ItineraryPreTripChecks.CountAsync()).Should().Be(0);

        // 23:50 local: the next scan would fall on the trip day, so the outcome is recorded now.
        await CreateScanner(db, evaluator, new DateTimeOffset(2026, 12, 9, 16, 50, 0, TimeSpan.Zero))
            .ScanAsync(CancellationToken.None);

        evaluator.Calls.Should().HaveCount(2);
        (await db.ItineraryPreTripChecks.SingleAsync()).Outcome.Should().Be(ItineraryPreTripCheck.WeatherUnavailableOutcome);
        (await db.Notifications.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Scan_MoreThanTheCap_ChecksTheNearestFirstArrivalsFirst()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        var latest = await AddManualAsync(db, TomorrowMorning.AddHours(5));
        for (var index = 0; index < PreTripCheckOptions.MaxItinerariesPerScan; index++)
        {
            await AddManualAsync(db, TomorrowMorning.AddMinutes(index));
        }

        var evaluator = new StubEvaluator(NoRisk);

        var checkedCount = await CreateScanner(db, evaluator, EveningScan).ScanAsync(CancellationToken.None);

        checkedCount.Should().Be(PreTripCheckOptions.MaxItinerariesPerScan);
        evaluator.Calls.Should().NotContain(latest.Id);
        await CreateScanner(db, evaluator, EveningScan.AddMinutes(15)).ScanAsync(CancellationToken.None);
        evaluator.Calls.Last().Should().Be(latest.Id);
    }

    [Fact]
    public async Task Scan_AnEvaluationFailure_DoesNotStopTheOthers()
    {
        await using var db = CreateDbContext();
        await SeedOwnerAsync(db);
        var broken = await AddManualAsync(db, TomorrowMorning);
        var fine = await AddManualAsync(db, TomorrowMorning.AddHours(1));
        var evaluator = new StubEvaluator(id => id == broken.Id
            ? throw new InvalidOperationException("boom")
            : Warning(id));

        var checkedCount = await CreateScanner(db, evaluator, EveningScan).ScanAsync(CancellationToken.None);

        checkedCount.Should().Be(1);
        (await db.ItineraryPreTripChecks.SingleAsync()).ItineraryId.Should().Be(fine.Id);
    }

    private static PreTripCheckResult Warning(long itineraryId) =>
        new(itineraryId, "2026-12-10", true, [new PreTripStopRiskDto(1, 1, "POI", [PreTripRiskRules.Storm()])], []);

    private static PreTripCheckResult NoRisk(long itineraryId) => new(itineraryId, "2026-12-10", true, [], []);

    private static TestDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<TestDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static PreTripCheckScanner CreateScanner(
        TestDbContext db, StubEvaluator evaluator, DateTimeOffset now, bool enabled = true) =>
        new(db, evaluator, new FixedClock(now),
            Options.Create(new PreTripCheckOptions { Enabled = enabled }),
            NullLogger<PreTripCheckScanner>.Instance);

    private static async Task SeedOwnerAsync(TestDbContext db, AccountStatus status = AccountStatus.Active)
    {
        db.Users.Add(new User
        {
            Id = OwnerId,
            Email = "pre-trip-owner@example.com",
            FullName = "Pre-trip Owner",
            Role = UserRole.Traveler,
            Status = status,
            CreatedAtUtc = EveningScan,
            UpdatedAtUtc = EveningScan,
        });
        var category = PoiCategory.Create("PreTrip", null);
        db.PoiCategories.Add(category);
        await db.SaveChangesAsync();
        db.PointsOfInterest.Add(PointOfInterest.Create(category, "POI", 16.05m, 108.2m, OwnerId, EveningScan));
        await db.SaveChangesAsync();
    }

    private static async Task<Itinerary> AddManualAsync(
        TestDbContext db, DateTimeOffset firstArrival, string status = Itinerary.ActiveStatus)
    {
        var itinerary = Itinerary.CreateManual(OwnerId, "Manual", status, EveningScan);
        return await AddVisitAndSaveAsync(db, itinerary, firstArrival);
    }

    private static async Task<Itinerary> AddBookedTourAsync(TestDbContext db, DateTimeOffset firstArrival)
    {
        var itinerary = Itinerary.CreateBookedTour(OwnerId, "Tour", 1, 1, EveningScan);
        return await AddVisitAndSaveAsync(db, itinerary, firstArrival);
    }

    private static async Task<Itinerary> AddCspAsync(
        TestDbContext db, SchedulingRequest request, int version, DateTimeOffset firstArrival, bool accept = true)
    {
        var itinerary = Itinerary.CreateCspGenerated(
            request, "CSP", firstArrival, firstArrival.AddHours(4), version);
        if (accept)
        {
            itinerary.Accept(EveningScan);
        }

        return await AddVisitAndSaveAsync(db, itinerary, firstArrival);
    }

    private static async Task<Itinerary> AddVisitAndSaveAsync(
        TestDbContext db, Itinerary itinerary, DateTimeOffset firstArrival)
    {
        var poiId = await db.PointsOfInterest.Select(poi => poi.Id).FirstAsync();
        itinerary.AddItem(ItineraryItem.CreateRest(1, firstArrival.AddHours(-1), firstArrival, "Before"));
        itinerary.AddItem(ItineraryItem.CreateVisit(2, poiId, firstArrival, firstArrival.AddHours(1), false, 0m, null));
        db.Itineraries.Add(itinerary);
        await db.SaveChangesAsync();
        return itinerary;
    }

    private static async Task<SchedulingRequest> AddRequestAsync(TestDbContext db)
    {
        var request = SchedulingRequest.Create(
            OwnerId,
            Guid.NewGuid(),
            new string('a', SchedulingRequest.RequestHashLength),
            TomorrowMorning,
            "Asia/Ho_Chi_Minh",
            16.0544m,
            108.2022m,
            16.0471m,
            108.2068m,
            null,
            true,
            480,
            TransportMode.Motorbike,
            10m,
            800_000m,
            "[]",
            RestPreference.None,
            EveningScan);
        db.SchedulingRequests.Add(request);
        await db.SaveChangesAsync();
        return request;
    }

    private sealed class StubEvaluator(Func<long, PreTripCheckResult?> evaluate) : IPreTripCheckEvaluator
    {
        public List<long> Calls { get; } = [];

        public Task<PreTripCheckResult?> EvaluateAsync(long itineraryId, CancellationToken cancellationToken)
        {
            Calls.Add(itineraryId);
            return Task.FromResult(evaluate(itineraryId));
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => now;
    }
}