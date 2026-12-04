using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Common;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Create;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Get;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Tours;

/// <summary>
/// QA-P0-TM82-TM106-TM110 (spec §1, plan Task A1): reproduces the Approve-time crash when a
/// pending-change drops a future, unsold TourSchedule that is still referenced by a historical
/// NO ACTION record. Runs the real HTTP endpoints against a real SQL Server database — the bug
/// only manifests once EF Core's change tracker and the real FK constraints are both involved; a
/// mocked IApplicationDbContext (as used by ApprovePendingChangeCommandHandlerTests) never
/// touches either.
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class ApprovePendingChangeScheduleRemovalSqlServerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Approve_RemovesFutureUnsoldScheduleOmittedFromDraft_Succeeds()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedApprovedTourWithTwoFutureSchedulesAsync(database);
        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var operatorClient = factory.CreateAuthenticatedClient(seed.OperatorUserId, UserRole.TourOperator);
        using var staffClient = factory.CreateAuthenticatedClient(seed.StaffUserId, UserRole.Staff);

        var pendingChangeId = await CreateAndSubmitDraftDroppingScheduleAsync(
            operatorClient, seed.TourId, keepScheduleId: seed.ScheduleIdToKeep);

        var approveResponse = await staffClient.PostAsync(
            $"/api/v1/admin/tours/pending-changes/{pendingChangeId}/approve", content: null);

        approveResponse.StatusCode.Should().Be(HttpStatusCode.OK,
            "dropping a future, unsold schedule with no historical references must succeed, not crash");

        await using var verification = database.CreateDbContext();
        var remainingScheduleIds = await verification.TourSchedules
            .Where(s => s.TourId == seed.TourId).Select(s => s.Id).ToListAsync();
        remainingScheduleIds.Should().ContainSingle().Which.Should().Be(seed.ScheduleIdToKeep);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Approve_RemovingScheduleStillReferencedByBooking_FailsWithHistoricalReferencesCode()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedApprovedTourWithTwoFutureSchedulesAsync(database);

        await using (var seedBookingContext = database.CreateDbContext())
        {
            var booking = Booking.Create(
                seed.TravelerUserId, seed.ScheduleIdToDrop, quantity: 1,
                totalAmount: 1_500_000m, BookingStatus.Cancelled, PaymentStatus.Unpaid);
            seedBookingContext.Bookings.Add(booking);
            await seedBookingContext.SaveChangesAsync();
        }

        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var operatorClient = factory.CreateAuthenticatedClient(seed.OperatorUserId, UserRole.TourOperator);
        using var staffClient = factory.CreateAuthenticatedClient(seed.StaffUserId, UserRole.Staff);

        var pendingChangeId = await CreateAndSubmitDraftDroppingScheduleAsync(
            operatorClient, seed.TourId, keepScheduleId: seed.ScheduleIdToKeep);

        var approveResponse = await staffClient.PostAsync(
            $"/api/v1/admin/tours/pending-changes/{pendingChangeId}/approve", content: null);

        approveResponse.StatusCode.Should().Be(HttpStatusCode.Conflict,
            "a schedule referenced by a historical Booking must never be silently deleted");
        var problem = await approveResponse.Content.ReadFromJsonAsync<ProblemDetailsPayload>();
        problem!.Extensions!["errorCode"]!.ToString().Should()
            .Be("operator_tour.schedule_has_historical_references");

        await using var verification = database.CreateDbContext();
        var remainingScheduleIds = await verification.TourSchedules
            .Where(s => s.TourId == seed.TourId).Select(s => s.Id).ToListAsync();
        remainingScheduleIds.Should().HaveCount(2, "the refused approval must not mutate any schedule");
    }

    private sealed record ProblemDetailsPayload(
        string? Type, string? Title, int? Status, string? Detail,
        Dictionary<string, object>? Extensions);

    private static async Task<long> CreateAndSubmitDraftDroppingScheduleAsync(
        HttpClient operatorClient, long tourId, long keepScheduleId)
    {
        var createResponse = await operatorClient.PostAsync($"/api/v1/operator/tours/{tourId}/pending-changes", content: null);
        createResponse.IsSuccessStatusCode.Should().BeTrue();
        var created = await createResponse.Content.ReadFromJsonAsync<PendingChangeResponse>();
        var pendingChangeId = created!.Id;

        var currentResponse = await operatorClient.GetAsync($"/api/v1/operator/tours/{tourId}/pending-changes/current");
        currentResponse.IsSuccessStatusCode.Should().BeTrue();
        var current = await currentResponse.Content.ReadFromJsonAsync<GetCurrentPendingChangeResponse>();
        var keptSchedule = current!.Schedules.Single(s => s.ScheduleId == keepScheduleId);

        var saveBody = new
        {
            categoryId = current.CategoryId,
            title = current.Title,
            description = current.Description,
            basePrice = current.BasePrice,
            durationDays = current.DurationDays,
            destinationIds = current.DestinationIds,
            cancellationPolicyTemplateId = current.CancellationPolicyTemplateId,
            inclusions = current.Inclusions,
            exclusions = current.Exclusions,
            itineraryItems = current.ItineraryItems,
            schedules = new[] { keptSchedule },
            timeZoneId = current.TimeZoneId,
            highlights = current.Highlights,
            travellerRequirements = current.TravellerRequirements,
            transportMode = current.TransportMode,
        };
        var saveResponse = await operatorClient.PutAsJsonAsync(
            $"/api/v1/operator/tours/{tourId}/pending-changes/{pendingChangeId}", saveBody);
        saveResponse.IsSuccessStatusCode.Should().BeTrue(
            await saveResponse.Content.ReadAsStringAsync());

        var submitResponse = await operatorClient.PostAsync(
            $"/api/v1/operator/tours/{tourId}/pending-changes/{pendingChangeId}/submit", content: null);
        submitResponse.IsSuccessStatusCode.Should().BeTrue(
            await submitResponse.Content.ReadAsStringAsync());

        return pendingChangeId;
    }

    private sealed record SeedResult(
        long StaffUserId, long OperatorUserId, long TravelerUserId,
        long TourId, long ScheduleIdToKeep, long ScheduleIdToDrop);

    private static async Task<SeedResult> SeedApprovedTourWithTwoFutureSchedulesAsync(SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var staff = new User
        {
            Role = UserRole.Staff, Email = $"staff-{suffix}@tripmate.test", FullName = "Staff",
            Status = AccountStatus.Active, CreatedAtUtc = Now, UpdatedAtUtc = Now,
        };
        var operatorUser = new User
        {
            Role = UserRole.TourOperator, Email = $"op-{suffix}@tripmate.test", FullName = "Operator",
            Status = AccountStatus.Active, CreatedAtUtc = Now, UpdatedAtUtc = Now,
        };
        var traveler = new User
        {
            Role = UserRole.Traveler, Email = $"traveler-{suffix}@tripmate.test", FullName = "Traveler",
            Status = AccountStatus.Active, CreatedAtUtc = Now, UpdatedAtUtc = Now,
        };
        context.Users.AddRange(staff, operatorUser, traveler);
        await context.SaveChangesAsync();

        context.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = operatorUser.Id, CompanyName = "SQL Tours", TaxCode = $"TX-{suffix}",
            BusinessLicenseNo = $"BL-{suffix}", ApprovalStatus = OperatorApprovalStatus.Approved,
            CreatedAtUtc = Now, UpdatedAtUtc = Now,
        });

        var category = PoiCategory.Create("Heritage Site", null);
        context.PoiCategories.Add(category);
        var poi = PointOfInterest.Create(category, "Ancient Town", 15.88m, 108.33m, operatorUser.Id, Now);
        context.PointsOfInterest.Add(poi);

        var destination = (Destination)Activator.CreateInstance(typeof(Destination), nonPublic: true)!;
        typeof(Destination).GetProperty(nameof(Destination.Name))!.SetValue(destination, "Hoi An");
        context.Destinations.Add(destination);

        var policy = CancellationPolicyTemplate.Create("Standard Policy", null, Now,
            [CancellationPolicyTemplateRule.Create(30, 0), CancellationPolicyTemplateRule.Create(0, 100)]);
        context.CancellationPolicyTemplates.Add(policy);
        await context.SaveChangesAsync();

        var tour = Tour.CreateDraft(
            operatorUser.Id, categoryId: null, $"SQL P0 Tour {suffix}",
            "Tour used to reproduce the Approve-time schedule removal crash.", 1_500_000m, durationDays: 1,
            destinationIds: [destination.Id], destinationSummary: "Hoi An", policy,
            [TourItineraryItem.Create(1, 1, poi.Id, new TimeOnly(8, 0), 120, null)],
            [
                TourSchedule.Create(
                    Now.Date.AddDays(10).AddHours(8), Now.Date.AddDays(10).AddHours(20),
                    "Hoi An Gate", 10, Now, adultPrice: 1_500_000m),
                TourSchedule.Create(
                    Now.Date.AddDays(20).AddHours(8), Now.Date.AddDays(20).AddHours(20),
                    "Hoi An Gate", 10, Now, adultPrice: 1_500_000m),
            ],
            Now);
        context.Tours.Add(tour);
        tour.SubmitForReview(Now);
        tour.Approve(staff.Id, Now);
        await context.SaveChangesAsync();

        var schedules = await context.TourSchedules
            .Where(s => s.TourId == tour.Id).OrderBy(s => s.StartAtUtc).ToListAsync();
        return new SeedResult(
            staff.Id, operatorUser.Id, traveler.Id, tour.Id,
            ScheduleIdToKeep: schedules[0].Id, ScheduleIdToDrop: schedules[1].Id);
    }
}
