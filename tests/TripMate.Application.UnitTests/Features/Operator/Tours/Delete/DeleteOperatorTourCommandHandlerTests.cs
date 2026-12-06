using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Application.Features.Operator.Tours.Delete;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Operator.Tours.Delete;

public sealed class DeleteOperatorTourCommandHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Handle_RejectedTourWithScheduleDependentRecords_RemovesDepartureOpsWeatherReviewsAndRecommendationLogs()
    {
        await using var db = TestDbContext.Create();
        var operatorUser = await SeedApprovedOperatorAsync(db, 7);
        var (tour, schedule) = await SeedTourAsync(db, operatorUser.Id, TourStatus.Rejected);

        var fingerprint = new string('A', TourDepartureCreateOperation.PayloadFingerprintLength);
        db.TourPackageCreateOperations.Add(TourPackageCreateOperation.Create(
            operatorUser.Id, Guid.NewGuid(), fingerprint, tour, Now));
        db.TourDepartureCreateOperations.Add(TourDepartureCreateOperation.Create(
            operatorUser.Id, tour, Guid.NewGuid(), fingerprint, schedule, Now));
        db.WeatherSafetyReviews.Add(WeatherSafetyReview.CreateHold(
            schedule.Id, "Tomorrow.io", "evt-1", Now, Now.AddHours(2), "Check storm"));
        db.TourRecommendationLogs.Add(TourRecommendationLog.CreateForPersistedSnapshot(
            searchRequestId: 100, tour.Id, 0.85m, 0.50m, Now));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var handler = new DeleteOperatorTourCommandHandler(
            db,
            new FakeCurrentUserService { UserId = operatorUser.Id, Role = nameof(UserRole.TourOperator) },
            new FakeDateTimeProvider { UtcNow = Now });

        var result = await handler.Handle(new DeleteOperatorTourCommand(tour.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await db.Tours.CountAsync()).Should().Be(0);
        (await db.TourSchedules.CountAsync()).Should().Be(0);
        (await db.TourPackageCreateOperations.CountAsync()).Should().Be(0);
        (await db.TourDepartureCreateOperations.CountAsync()).Should().Be(0);
        (await db.WeatherSafetyReviews.CountAsync()).Should().Be(0);
        (await db.TourRecommendationLogs.CountAsync()).Should().Be(0);
        (await db.AuditLogs.CountAsync(a => a.ActionType == AuditActionTypes.TourDeleted && a.AffectedEntityId == tour.Id))
            .Should().Be(1);
    }

    [Fact]
    public async Task Handle_RejectedTourReferencedByBooking_ReturnsInvalidStateWithoutDeleting()
    {
        await using var db = TestDbContext.Create();
        var operatorUser = await SeedApprovedOperatorAsync(db, 8);
        var (tour, schedule) = await SeedTourAsync(db, operatorUser.Id, TourStatus.Rejected);

        var booking = Booking.Create(
            travelerUserId: 999,
            tourScheduleId: schedule.Id,
            quantity: 1,
            totalAmount: 1_000_000m,
            status: BookingStatus.Cancelled,
            paymentStatus: PaymentStatus.Unpaid);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();

        var handler = new DeleteOperatorTourCommandHandler(
            db,
            new FakeCurrentUserService { UserId = operatorUser.Id, Role = nameof(UserRole.TourOperator) },
            new FakeDateTimeProvider { UtcNow = Now });

        var result = await handler.Handle(new DeleteOperatorTourCommand(tour.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(OperatorTourErrorCodes.InvalidState);
        (await db.Tours.CountAsync()).Should().Be(1);
        (await db.TourSchedules.CountAsync()).Should().Be(1);
    }

    private static async Task<User> SeedApprovedOperatorAsync(TestDbContext db, long id)
    {
        var user = new User
        {
            Id = id,
            Email = $"op{id}@uat.test",
            FullName = $"Operator {id}",
            Role = UserRole.TourOperator,
            Status = AccountStatus.Active,
            CreatedAtUtc = Now.AddDays(-30),
            UpdatedAtUtc = Now.AddDays(-30),
        };
        db.Users.Add(user);
        db.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = id,
            User = user,
            CompanyName = "Tour Co",
            TaxCode = $"Tax{id}",
            BusinessLicenseNo = $"Lic{id}",
            ApprovalStatus = OperatorApprovalStatus.Approved,
        });
        await TourAuthoringTestData.SeedReferenceDataAsync(db);
        var poi = (PointOfInterest)Activator.CreateInstance(typeof(PointOfInterest), nonPublic: true)!;
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Id))!.SetValue(poi, 88L);
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Name))!.SetValue(poi, "Bà Nà Hills");
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Status))!.SetValue(poi, PointOfInterestStatus.Active);
        db.PointsOfInterest.Add(poi);
        await db.SaveChangesAsync();
        return user;
    }

    private static async Task<(Tour Tour, TourSchedule Schedule)> SeedTourAsync(
        TestDbContext db,
        long operatorId,
        TourStatus status)
    {
        var policy = await db.CancellationPolicyTemplates.Include(t => t.Rules).FirstAsync();
        var schedule = TourSchedule.Create(Now.AddDays(5), Now.AddDays(6), "Meeting Point", 15, Now.AddDays(-2));
        var tour = Tour.CreateDraft(
            operatorId,
            null,
            "Rejected Tour Delete Check",
            "Description",
            1_000_000m,
            1,
            [TourAuthoringTestData.DestinationId],
            "Da Nang",
            policy,
            [TourItineraryItem.Create(1, 1, 88, new TimeOnly(8, 0), 90, "Visit")],
            [schedule],
            Now.AddDays(-3));

        if (status == TourStatus.Rejected)
        {
            tour.SubmitForReview(Now.AddDays(-2));
            tour.Reject(99, "Needs revision", Now.AddDays(-1));
        }

        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        tour.SetVersionLineage(tour.Id, 1);
        await db.SaveChangesAsync();
        return (tour, schedule);
    }
}