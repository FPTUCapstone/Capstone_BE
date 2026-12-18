using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.Bookings.DirectRefunds.Overdue;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.DirectPayment;

/// <summary>TM-246 (BR-216, BR-217): overdue refund transfers through HTTP and on SQL Server.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class OverdueRefundTransferEndpointTests
{
    private const string SummaryRoute = "/api/v1/operator/direct-refunds/overdue-summary";

    [Fact]
    public async Task Summary_Anonymous_ReturnsUnauthorized()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        (await client.GetAsync(SummaryRoute)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(UserRole.Staff)]
    [InlineData(UserRole.Traveler)]
    public async Task Summary_NonOperator_ReturnsForbidden(UserRole role)
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(1, role);

        (await client.GetAsync(SummaryRoute)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task SqlServer_ThreeOverdueTransfers_SuspendBookingsLockTheOperatorAndNeedAnAdministratorToUnlock()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var deadline = DateTimeOffset.UtcNow.AddHours(-1);
        long operatorId, travelerId, staffId, administratorId, scheduleId;
        await using (var db = database.CreateDbContext())
        {
            static User NewUser(UserRole role) => new()
            {
                Email = $"{Guid.NewGuid():N}@tm246.test",
                FullName = $"TM246 {role}",
                Role = role,
                Status = AccountStatus.Active,
            };
            User tourOperator = NewUser(UserRole.TourOperator), traveler = NewUser(UserRole.Traveler),
                staff = NewUser(UserRole.Staff), administrator = NewUser(UserRole.Administrator);
            db.Users.AddRange(tourOperator, traveler, staff, administrator);
            await db.SaveChangesAsync();
            (operatorId, travelerId, staffId, administratorId) = (tourOperator.Id, traveler.Id, staff.Id, administrator.Id);

            db.OperatorProfiles.Add(new OperatorProfile
            {
                UserId = operatorId,
                CompanyName = "TM246 Co",
                TaxCode = $"T{operatorId}",
                BusinessLicenseNo = $"L{operatorId}",
                ApprovalStatus = OperatorApprovalStatus.Approved,
                CommissionRate = 10m,
            });
            var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
            Set(tour, nameof(Tour.OperatorUserId), operatorId);
            Set(tour, nameof(Tour.Title), "TM246 tour");
            Set(tour, nameof(Tour.DurationDays), 1);
            Set(tour, nameof(Tour.BasePrice), 500_000m);
            Set(tour, nameof(Tour.Status), TourStatus.Published);
            db.Tours.Add(tour);
            await db.SaveChangesAsync();
            var now = DateTimeOffset.UtcNow;
            var schedule = TourSchedule.Create(now.AddDays(20), now.AddDays(20).AddHours(4), "Da Nang", 10, now);
            Set(schedule, nameof(TourSchedule.TourId), tour.Id);
            db.TourSchedules.Add(schedule);
            await db.SaveChangesAsync();
            scheduleId = schedule.Id;

            for (var index = 0; index < 3; index++)
            {
                var booking = Booking.Create($"BK-TM246-{index}", travelerId, scheduleId, null, 500_000m, 0m, 500_000m,
                    [BookingParticipant.Create("TM246 traveler", ParticipantType.Adult, null, null, null, null, null)],
                    now, now.AddMinutes(15));
                db.Bookings.Add(booking);
                await db.SaveChangesAsync();
                var refund = DirectRefundCase.Create(booking.Id, DirectRefundCase.SourcePolicyCancellation, 500_000, 500_000, now);
                refund.ConfirmRecipient("VCB", "1234", "Traveler", deadline - DirectRefundCase.TransferWindow);
                db.DirectRefundCases.Add(refund);
            }
            await db.SaveChangesAsync();
        }

        using var operatorClient = factory.CreateAuthenticatedClient(operatorId, UserRole.TourOperator);
        using (var summary = await operatorClient.GetAsync(SummaryRoute))
        {
            summary.StatusCode.Should().Be(HttpStatusCode.OK);
            using var body = JsonDocument.Parse(await summary.Content.ReadAsStringAsync());
            body.RootElement.GetProperty("unsettledCount").GetInt32().Should().Be(3);
            body.RootElement.GetProperty("unsettledAmountVnd").GetInt64().Should().Be(1_500_000);
            body.RootElement.GetProperty("newBookingsSuspended").GetBoolean().Should().BeTrue();
        }

        using var travelerClient = factory.CreateAuthenticatedClient(travelerId, UserRole.Traveler);
        using (var quote = await travelerClient.PostAsJsonAsync(
            "/api/v1/traveler/tour-bookings/quote",
            new { tourScheduleId = scheduleId.ToString(), participantCounts = new { adult = 1, child = 0, infant = 0 } }))
        {
            quote.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await quote.Content.ReadAsStringAsync()).Should().Contain("tour_booking.operator_bookings_suspended");
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = ActivatorUtilities.CreateInstance<OverdueRefundTransferLockProcessor>(
                scope.ServiceProvider, new OverdueTransferLockOptions { CountFromUtc = deadline.AddDays(-1) });
            (await processor.LockOverdueOperatorsAsync(default)).Should().Be(1);
            (await processor.LockOverdueOperatorsAsync(default)).Should().Be(0);
        }

        using var staffClient = factory.CreateAuthenticatedClient(staffId, UserRole.Staff);
        using var administratorClient = factory.CreateAuthenticatedClient(administratorId, UserRole.Administrator);
        var unlockRoute = $"/api/v1/admin/users/{operatorId}/unlock";
        var reason = new { reason = "Transfers settled" };
        (await staffClient.PostAsJsonAsync(unlockRoute, reason)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await administratorClient.PostAsJsonAsync(unlockRoute, reason)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        await using (var db = database.CreateDbContext())
        {
            foreach (var refund in await db.DirectRefundCases.ToListAsync())
            {
                refund.MarkTransferReported(DateTimeOffset.UtcNow);
                refund.Complete(DirectRefundCase.MethodTravelerConfirmed, "1.0", DateTimeOffset.UtcNow);
            }
            await db.SaveChangesAsync();
        }

        (await administratorClient.PostAsJsonAsync(unlockRoute, reason)).StatusCode.Should().Be(HttpStatusCode.OK);
        await using var verify = database.CreateDbContext();
        (await verify.Users.SingleAsync(user => user.Id == operatorId)).Status.Should().Be(AccountStatus.Active);
    }

    private static void Set<T>(object instance, string property, T value) =>
        instance.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(instance, value);
}