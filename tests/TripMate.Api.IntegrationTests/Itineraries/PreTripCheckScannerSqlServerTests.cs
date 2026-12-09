using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Itineraries.PreTripCheck;
using TripMate.Application.Features.TripAlerts.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.TripAlerts;

namespace TripMate.Api.IntegrationTests.Itineraries;

/// <summary>TM-234 acceptance 1: two job instances scanning at once send one notice, on a real SQL Server.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class PreTripCheckScannerSqlServerTests
{
    // 09/12/2026 19:15 local; the trip starts 10/12/2026 09:00 local.
    private static readonly DateTimeOffset EveningScan = new(2026, 12, 9, 12, 15, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset TomorrowMorning = new(2026, 12, 10, 2, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TwoConcurrentScans_RecordOneCheckAndQueueOnePush()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var itineraryId = await SeedAsync(database);

        await using var firstContext = database.CreateDbContext();
        await using var secondContext = database.CreateDbContext();
        // Both evaluations wait for each other, so both scans pass the "not checked yet" filter before saving.
        var barrier = new Barrier(2);
        var results = await Task.WhenAll(
            Task.Run(() => CreateScanner(firstContext, barrier).ScanAsync(CancellationToken.None)),
            Task.Run(() => CreateScanner(secondContext, barrier).ScanAsync(CancellationToken.None)));

        results.Sum().Should().Be(1);
        await using var context = database.CreateDbContext();
        var check = await context.ItineraryPreTripChecks.SingleAsync();
        check.ItineraryId.Should().Be(itineraryId);
        check.LocalDate.Should().Be(new DateOnly(2026, 12, 10));
        check.Outcome.Should().Be(ItineraryPreTripCheck.WarningOutcome);
        var notifications = await context.Notifications.Where(item => item.Type == Notification.PreTripCheckType).ToListAsync();
        notifications.Select(item => item.Channel).Should().BeEquivalentTo([NotificationChannel.InApp, NotificationChannel.Push]);
        check.NotificationId.Should().Be(notifications.Single(item => item.Channel == NotificationChannel.InApp).Id);
        var work = await context.AlertDeliveryWork.SingleAsync();
        work.NotificationId.Should().Be(notifications.Single(item => item.Channel == NotificationChannel.Push).Id);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ThePushRow_IsClaimedWithTheItineraryAndDate()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var itineraryId = await SeedAsync(database, deviceToken: "protected-pre-trip");
        await using (var context = database.CreateDbContext())
        {
            (await CreateScanner(context, new Barrier(1)).ScanAsync(CancellationToken.None)).Should().Be(1);
        }

        await using var queueContext = database.CreateDbContext();
        var queue = new AlertDeliveryQueue(queueContext, new FixedClock(EveningScan), Options.Create(new TripAlertOptions()));
        var claim = await queue.ClaimNextAsync(CancellationToken.None);

        claim.Should().NotBeNull();
        claim!.Title.Should().Be(PreTripCheckNotifications.WarningTitle);
        claim.ProtectedDeviceTokens.Should().Equal("protected-pre-trip");
        claim.Data.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["type"] = Notification.PreTripCheckType,
            ["itineraryId"] = $"{itineraryId}",
            ["date"] = "2026-12-10",
        });
        await queue.CompleteAsync(claim, new TripAlertPushResult(true, []), CancellationToken.None);
        (await queue.ClaimNextAsync(CancellationToken.None)).Should().BeNull();
    }

    private static PreTripCheckScanner CreateScanner(IApplicationDbContext context, Barrier barrier) =>
        new(context, new BarrierEvaluator(barrier), new FixedClock(EveningScan),
            Options.Create(new PreTripCheckOptions { Enabled = true }),
            NullLogger<PreTripCheckScanner>.Instance);

    private static async Task<long> SeedAsync(SqlServerTestDatabase database, string? deviceToken = null)
    {
        await using var context = database.CreateDbContext();
        var traveler = new User
        {
            Email = "tm234-scan@example.com",
            FullName = "TM-234 Scan Traveler",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
            CreatedAtUtc = EveningScan,
            UpdatedAtUtc = EveningScan,
        };
        context.Users.Add(traveler);
        if (deviceToken is not null)
        {
            context.PushDeviceTokens.Add(
                PushDeviceToken.Register(traveler, Guid.NewGuid(), deviceToken, new string('b', 64), EveningScan));
        }

        await context.SaveChangesAsync();
        var userId = await context.Users.Select(user => user.Id).SingleAsync();
        var category = PoiCategory.Create("Beach", null);
        context.PoiCategories.Add(category);
        await context.SaveChangesAsync();
        var poi = PointOfInterest.Create(category, "My Khe", 16.05m, 108.25m, userId, EveningScan);
        context.PointsOfInterest.Add(poi);
        await context.SaveChangesAsync();
        var itinerary = Itinerary.CreateManual(userId, "Tomorrow", Itinerary.ActiveStatus, EveningScan);
        itinerary.AddItem(ItineraryItem.CreateVisit(1, poi.Id, TomorrowMorning, TomorrowMorning.AddHours(2), false, 0m, null));
        context.Itineraries.Add(itinerary);
        await context.SaveChangesAsync();
        return itinerary.Id;
    }

    private sealed class BarrierEvaluator(Barrier barrier) : IPreTripCheckEvaluator
    {
        public Task<PreTripCheckResult?> EvaluateAsync(long itineraryId, CancellationToken cancellationToken)
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(30), cancellationToken);
            return Task.FromResult<PreTripCheckResult?>(new PreTripCheckResult(
                itineraryId, "2026-12-10", true,
                [new PreTripStopRiskDto(1, 1, "My Khe", [PreTripRiskRules.Storm()])], []));
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => now;
    }
}