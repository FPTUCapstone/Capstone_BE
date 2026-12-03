using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Services;

namespace TripMate.Api.IntegrationTests.Admin;

/// <summary>UC-60 reject notification (SRS 3.9.7.2, abnormal case 8.a2) on real SQL Server.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class RejectTourNoticeSqlServerTests
{
    private const string Reason = "The itinerary does not match the submitted price.";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rejection_WhenInAppNotificationInsertFails_CommitsAndWorkerRetriesExactlyOnce()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ApproveTourSqlServerTests.SeedPendingTourAsync(database);
        await database.ExecuteNonQueryAsync("""
            ALTER TABLE dbo.Notifications ADD CONSTRAINT CK_Test_TourRejectedUnavailable
                CHECK ([type] <> 'TourRejected');
            """);
        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var staff = factory.CreateAuthenticatedClient(seed.StaffId1, UserRole.Staff);

        var response = await staff.PostAsJsonAsync(
            $"/api/v1/admin/tours/{seed.TourId}/reject", new { reason = Reason });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await using var verification = database.CreateDbContext();
        var tour = await verification.Tours.AsNoTracking().SingleAsync(t => t.Id == seed.TourId);
        tour.Status.Should().Be(TourStatus.Rejected);

        var clock = new DeliveryClock { UtcNow = DateTimeOffset.UtcNow.AddSeconds(1) };
        await DeliverAsync(database, clock);

        var pending = await verification.TourRejectionNotices.AsNoTracking().SingleAsync();
        pending.OperatorUserId.Should().Be(seed.OperatorId);
        pending.NextAttemptAtUtc.Should().BeAfter(clock.UtcNow);
        (await verification.Notifications.AnyAsync(n => n.Type == Notification.TourRejectedType)).Should().BeFalse();
        (await verification.Tours.AsNoTracking().SingleAsync(t => t.Id == seed.TourId))
            .Status.Should().Be(TourStatus.Rejected);

        await database.ExecuteNonQueryAsync(
            "ALTER TABLE dbo.Notifications DROP CONSTRAINT CK_Test_TourRejectedUnavailable;");
        clock.UtcNow = pending.NextAttemptAtUtc.AddSeconds(1);

        // New contexts simulate a worker restart with two replicas polling the same queue.
        await Task.WhenAll(DeliverAsync(database, clock), DeliverAsync(database, clock));
        await DeliverAsync(database, clock);

        (await verification.TourRejectionNotices.AnyAsync()).Should().BeFalse();
        var notification = (await verification.Notifications.AsNoTracking()
            .Where(n => n.Type == Notification.TourRejectedType).ToListAsync()).Should().ContainSingle().Subject;
        notification.UserId.Should().Be(seed.OperatorId);
        notification.Channel.Should().Be(NotificationChannel.InApp);
        notification.Title.Should().Be("Your tour package was rejected");
        notification.Body.Should().Be($"Your tour package \"{tour.Title}\" was rejected. Reason: {Reason}");
        notification.RelatedEntityType.Should().Be(Notification.TourRelatedEntityType);
        notification.RelatedEntityId.Should().Be(seed.TourId);
        (await verification.AuditLogs.CountAsync(a => a.AffectedEntityId == seed.TourId
            && a.ActionType == AuditActionTypes.TourRejected)).Should().Be(1);

        using var operatorClient = factory.CreateAuthenticatedClient(seed.OperatorId, UserRole.TourOperator);
        var inbox = await operatorClient.GetAsync("/api/v1/notifications");
        inbox.StatusCode.Should().Be(HttpStatusCode.OK);
        using var inboxBody = JsonDocument.Parse(await inbox.Content.ReadAsStringAsync());
        inboxBody.RootElement.GetProperty("items").EnumerateArray()
            .Should().ContainSingle(item => item.GetProperty("type").GetString() == Notification.TourRejectedType)
            .Which.GetProperty("body").GetString().Should().Contain(Reason);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Rejection_Twice_BeforeDelivery_NotifiesBothThroughTheRegisteredProcessor()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ApproveTourSqlServerTests.SeedPendingTourAsync(database);
        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var staff = factory.CreateAuthenticatedClient(seed.StaffId1, UserRole.Staff);
        // The longest reason the API accepts must still fit the notification body.
        var longReason = new string('x', Tour.RejectionReasonMaxLength);

        (await staff.PostAsJsonAsync($"/api/v1/admin/tours/{seed.TourId}/reject", new { reason = Reason }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        await using (var resubmission = database.CreateDbContext())
        {
            var tour = await resubmission.Tours.SingleAsync(t => t.Id == seed.TourId);
            tour.SubmitForReview(DateTimeOffset.UtcNow);
            await resubmission.SaveChangesAsync();
        }

        (await staff.PostAsJsonAsync($"/api/v1/admin/tours/{seed.TourId}/reject", new { reason = longReason }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TourRejectionNoticeDeliveryProcessor>()
                .ProcessDueBatchAsync(CancellationToken.None);
        }

        await using var verification = database.CreateDbContext();
        (await verification.TourRejectionNotices.AnyAsync()).Should().BeFalse();
        var bodies = await verification.Notifications.AsNoTracking()
            .Where(n => n.Type == Notification.TourRejectedType && n.UserId == seed.OperatorId)
            .Select(n => n.Body!)
            .ToListAsync();
        bodies.Should().HaveCount(2);
        bodies.Should().ContainSingle(body => body.EndsWith($"Reason: {Reason}"));
        bodies.Should().ContainSingle(body => body.EndsWith($"Reason: {longReason}"));
    }

    private static async Task DeliverAsync(SqlServerTestDatabase database, IDateTimeProvider clock)
    {
        await using var context = database.CreateDbContext();
        var processor = new TourRejectionNoticeDeliveryProcessor(
            context, clock, NullLogger<TourRejectionNoticeDeliveryProcessor>.Instance);
        await processor.ProcessDueBatchAsync(CancellationToken.None);
    }

    private sealed class DeliveryClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }
    }
}