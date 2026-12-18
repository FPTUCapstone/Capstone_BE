using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Approve;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Common;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Create;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Operator.Tours.PendingChanges;

public sealed class ApprovePendingChangeCommandHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Handle_WhenActorIsNotStaff_ReturnsAdminAccessRequired()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour);
        var handler = BuildHandler(db, role: nameof(UserRole.TourOperator));

        var result = await handler.Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("operator_tour.admin_access_required");
    }

    [Fact]
    public async Task Handle_WhenChangeSetNotFound_ReturnsPendingChangeNotFound()
    {
        await using var db = TestDbContext.Create();
        var handler = BuildHandler(db);

        var result = await handler.Handle(new ApprovePendingChangeCommand(999), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("operator_tour.pending_change_not_found");
    }

    [Fact]
    public async Task Handle_WhenNotPendingReview_ReturnsInvalidStateWithMsg133()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var createHandler = new CreatePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now });
        var created = await createHandler.Handle(new CreatePendingChangeCommand(tour.Id), CancellationToken.None);
        var handler = BuildHandler(db);

        var result = await handler.Handle(new ApprovePendingChangeCommand(created.Value.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("operator_tour.invalid_state");
        result.ErrorMessage.Should().Contain("MSG133");
    }

    [Fact]
    public async Task Handle_WhenProposedCapacityIsBelowSoldSlots_ReturnsScheduleHasActiveBookings()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var liveSchedule = tour.Schedules.Single();
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour);
        liveSchedule.ReserveCapacity(8);
        var loweredSchedule = new PendingChangeScheduleItem(
            liveSchedule.Id, liveSchedule.StartAtUtc, liveSchedule.EndAtUtc, liveSchedule.MeetingPoint,
            TotalCapacity: 5, AdultPrice: liveSchedule.AdultPrice);
        typeof(TourPendingChangeSet).GetProperty(nameof(TourPendingChangeSet.SchedulesJson))!
            .SetValue(changeSet, PendingChangePayload.SerializeSchedules([loweredSchedule]));
        await db.SaveChangesAsync();
        var handler = BuildHandler(db);

        var result = await handler.Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("operator_tour.schedule_has_active_bookings");
    }

    [Fact]
    public async Task Handle_WhenSoldScheduleWasMovedInStoredDraft_ReturnsScheduleTimeLocked()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var liveSchedule = tour.Schedules.Single();
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour);
        liveSchedule.ReserveCapacity(2);
        var moved = new PendingChangeScheduleItem(
            liveSchedule.Id, liveSchedule.StartAtUtc.AddDays(2), liveSchedule.EndAtUtc.AddDays(2),
            liveSchedule.MeetingPoint, TotalCapacity: 10, AdultPrice: liveSchedule.AdultPrice);
        typeof(TourPendingChangeSet).GetProperty(nameof(TourPendingChangeSet.SchedulesJson))!
            .SetValue(changeSet, PendingChangePayload.SerializeSchedules([moved]));
        await db.SaveChangesAsync();

        var result = await BuildHandler(db).Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(OperatorTourErrorCodes.ScheduleTimeLockedBySoldSlots);
        db.ChangeTracker.Clear();
        (await db.TourSchedules.FindAsync(liveSchedule.Id))!.StartAtUtc.Should().Be(liveSchedule.StartAtUtc);
    }

    [Fact]
    public async Task Handle_WhenSoldScheduleMeetingPointChanges_NotifiesTravelersHoldingSeats()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var liveSchedule = tour.Schedules.Single();
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour);
        liveSchedule.ReserveCapacity(2);
        var confirmed = Booking.Create(700, liveSchedule.Id, 2, 200_000m, BookingStatus.Confirmed, PaymentStatus.Paid);
        typeof(Booking).GetProperty(nameof(Booking.BookingCode))!.SetValue(confirmed, "BK-20261125-00001");
        var cancelled = Booking.Create(701, liveSchedule.Id, 1, 100_000m, BookingStatus.Cancelled, PaymentStatus.Refunded);
        typeof(Booking).GetProperty(nameof(Booking.BookingCode))!.SetValue(cancelled, "BK-20261125-00002");
        db.Bookings.AddRange(confirmed, cancelled);
        var relocated = new PendingChangeScheduleItem(
            liveSchedule.Id, liveSchedule.StartAtUtc, liveSchedule.EndAtUtc, "Cổng chính chợ Hàn",
            TotalCapacity: 10, AdultPrice: liveSchedule.AdultPrice);
        typeof(TourPendingChangeSet).GetProperty(nameof(TourPendingChangeSet.SchedulesJson))!
            .SetValue(changeSet, PendingChangePayload.SerializeSchedules([relocated]));
        await db.SaveChangesAsync();

        var result = await BuildHandler(db).Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var notice = db.Notifications.Should().ContainSingle(item =>
            item.Type == Notification.TourMeetingPointChangedType).Subject;
        notice.UserId.Should().Be(700);
        notice.RelatedEntityId.Should().Be(confirmed.Id);
        notice.Body.Should().Contain("Cổng chính chợ Hàn").And.Contain("BK-20261125-00001");
    }

    [Theory]
    [InlineData(TourStatus.Approved)]
    [InlineData(TourStatus.Published)]
    public async Task Handle_OnSuccess_AppliesChangesAndLeavesTourStatusUnchanged(TourStatus status)
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db, publish: status == TourStatus.Published);
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour, title: "Approved title");
        var handler = BuildHandler(db);

        var result = await handler.Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TourStatus.Should().Be(status.ToString());
        var reloadedTour = await db.Tours.FindAsync(tour.Id);
        reloadedTour!.Status.Should().Be(status);
        reloadedTour.Title.Should().Be("Approved title");
        var reloadedChangeSet = await db.TourPendingChangeSets.FindAsync(changeSet.Id);
        reloadedChangeSet!.Status.Should().Be(TourPendingChangeStatus.Applied);
    }

    [Fact]
    public async Task Handle_OnSuccess_SendsOneInAppNotificationToTheSubmittingOperator()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour, title: "Updated Coastal Tour");
        var handler = BuildHandler(db);

        await handler.Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        var notification = db.Notifications.Should().ContainSingle(item =>
            item.UserId == actor.Id
            && item.Type == Notification.TourPendingChangeApprovedType).Subject;
        notification.Title.Should().Be(Notification.TourPendingChangeApprovedTitle);
        notification.Body.Should().NotBeNullOrWhiteSpace();
        notification.Body.Should().Contain("Updated Coastal Tour");
    }

    [Fact]
    public async Task Handle_WhenTheNotificationStepFails_StillReturnsSuccess_AndDetachesTheFailedEntity()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour);
        var handler = BuildHandler(db);
        int callsBeforeHandle = db.SaveChangesAsyncCallCount;
        // Inside the transaction: Phase 1 (delete old children) + Phase 2 (apply + audit) = 2
        // saves; the notification attempt after commit is the 3rd save from this point.
        db.SaveChangesAttemptFailureFactory = attempt => attempt == callsBeforeHandle + 3
            ? new InvalidOperationException("Simulated notification save failure.")
            : null;

        var result = await handler.Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue("the decision already committed before the notification step failed");
        db.Notifications.Should().BeEmpty("the failed Notification row was never committed");

        db.SaveChangesAttemptFailureFactory = null;
        var furtherSave = async () => await db.SaveChangesAsync(CancellationToken.None);
        await furtherSave.Should().NotThrowAsync(
            "the failed Notification entity must be detached, not retried by a later unrelated save");
    }

    [Fact]
    public async Task Handle_WhenDraftOmitsAFutureZeroSoldSchedule_DeletesItAndKeepsTheRest()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db, extraFutureSchedule: true);
        var keptId = tour.Schedules.OrderBy(schedule => schedule.Id).First().Id;
        var omittedId = tour.Schedules.OrderBy(schedule => schedule.Id).Last().Id;
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour, omitScheduleId: omittedId);
        var handler = BuildHandler(db);

        var result = await handler.Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        db.ChangeTracker.Clear();
        var remaining = db.TourSchedules.Where(schedule => schedule.TourId == tour.Id).Select(schedule => schedule.Id).ToList();
        remaining.Should().BeEquivalentTo([keptId]);
    }

    [Theory]
    [InlineData("TourDepartureCreateOperation")]
    [InlineData("Booking")]
    [InlineData("WeatherSafetyReview")]
    [InlineData("EmergencyTourCancellationOperation")]
    public async Task Handle_WhenAnOmittedFutureScheduleIsStillReferenced_KeepsItAndStillApproves(string referencedBy)
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db, extraFutureSchedule: true);
        var ordered = tour.Schedules.OrderBy(schedule => schedule.Id).ToList();
        var omitted = ordered.Last();
        switch (referencedBy)
        {
            case "TourDepartureCreateOperation":
                db.TourDepartureCreateOperations.Add(TourDepartureCreateOperation.Create(
                    actor.Id, tour, Guid.NewGuid(), new string('a', 64), omitted, Now));
                break;
            case "Booking":
                db.Bookings.Add(Booking.Create(actor.Id, omitted.Id, 1, 100_000m,
                    BookingStatus.Cancelled, PaymentStatus.Unpaid));
                break;
            case "WeatherSafetyReview":
                db.WeatherSafetyReviews.Add(WeatherSafetyReview.CreateHold(
                    omitted.Id, "provider", "event-1", Now, Now.AddHours(2)));
                break;
            default:
                db.EmergencyTourCancellationOperations.Add(EmergencyTourCancellationOperation.Create(
                    omitted.Id, actor.Id, Guid.NewGuid(), "hash", EmergencyTourCancellationOperation.CancelBeforeDepartureAction,
                    "Weather", "Storm warning", null, null, null, 0, Now));
                break;
        }
        await db.SaveChangesAsync();
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour, omitScheduleId: omitted.Id);
        var handler = BuildHandler(db);

        var result = await handler.Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        db.ChangeTracker.Clear();
        db.TourSchedules.Where(schedule => schedule.TourId == tour.Id).Select(schedule => schedule.Id).ToList()
            .Should().BeEquivalentTo(ordered.Select(schedule => schedule.Id));
    }

    [Fact]
    public async Task Handle_WhenAnOmittedScheduleHasSoldSlots_KeepsIt()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db, extraFutureSchedule: true);
        var ordered = tour.Schedules.OrderBy(schedule => schedule.Id).ToList();
        var omitted = ordered.Last();
        omitted.ReserveCapacity(2);
        await db.SaveChangesAsync();
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour, omitScheduleId: omitted.Id);

        var result = await BuildHandler(db).Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        db.ChangeTracker.Clear();
        db.TourSchedules.Count(schedule => schedule.TourId == tour.Id).Should().Be(2);
    }

    [Fact]
    public async Task Handle_WhenAnOmittedScheduleAlreadyDeparted_KeepsIt()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db, extraFutureSchedule: true);
        var ordered = tour.Schedules.OrderBy(schedule => schedule.Id).ToList();
        var departed = ordered.First();
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour, omitScheduleId: departed.Id);

        // Staff approves 7 days later: the first schedule (day +5) is now in the past.
        var result = await BuildHandler(db, clockOffset: TimeSpan.FromDays(7))
            .Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        db.ChangeTracker.Clear();
        db.TourSchedules.Count(schedule => schedule.TourId == tour.Id).Should().Be(2);
    }

    [Fact]
    public async Task Handle_WhenAMatchedScheduleCrossedIntoThePastBeforeApproval_PreservesPastScheduleFields()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db, extraFutureSchedule: true);
        var ordered = tour.Schedules.OrderBy(schedule => schedule.Id).ToList();
        var pastSchedule = ordered.First();
        var futureSchedule = ordered.Last();
        var originalPastStart = pastSchedule.StartAtUtc;
        var originalPastCapacity = pastSchedule.TotalCapacity;
        var originalPastPrice = pastSchedule.AdultPrice;

        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour);
        var updatedSchedules = new[]
        {
            new PendingChangeScheduleItem(
                pastSchedule.Id, Now.AddDays(20), Now.AddDays(21), "Should not apply",
                TotalCapacity: 50, AdultPrice: 999_000m),
            new PendingChangeScheduleItem(
                futureSchedule.Id, futureSchedule.StartAtUtc, futureSchedule.EndAtUtc, "Updated future gate",
                TotalCapacity: 25, AdultPrice: 250_000m),
        };
        typeof(TourPendingChangeSet).GetProperty(nameof(TourPendingChangeSet.SchedulesJson))!
            .SetValue(changeSet, PendingChangePayload.SerializeSchedules(updatedSchedules));
        await db.SaveChangesAsync();

        // Staff approves 7 days later: the first schedule (day +5) is now in the past, while the
        // second schedule (day +9) is still in the future.
        var result = await BuildHandler(db, clockOffset: TimeSpan.FromDays(7))
            .Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        db.ChangeTracker.Clear();
        var reloadedPast = (await db.TourSchedules.FindAsync(pastSchedule.Id))!;
        reloadedPast.StartAtUtc.Should().Be(originalPastStart);
        reloadedPast.TotalCapacity.Should().Be(originalPastCapacity);
        reloadedPast.AdultPrice.Should().Be(originalPastPrice);
        reloadedPast.MeetingPoint.Should().BeNull();

        var reloadedFuture = (await db.TourSchedules.FindAsync(futureSchedule.Id))!;
        reloadedFuture.TotalCapacity.Should().Be(25);
        reloadedFuture.AdultPrice.Should().Be(250_000m);
        reloadedFuture.MeetingPoint.Should().Be("Updated future gate");
    }

    [Fact]
    public async Task Handle_WhenTheStoredDraftHasNoItineraryItems_FailsWithoutChangingAnything()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var changeSet = await CreateSubmittedDraftAsync(db, actor, tour, title: "Should not apply");
        typeof(TourPendingChangeSet).GetProperty(nameof(TourPendingChangeSet.ItineraryItemsJson))!
            .SetValue(changeSet, "[]");
        await db.SaveChangesAsync();

        var result = await BuildHandler(db).Handle(new ApprovePendingChangeCommand(changeSet.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("operator_tour.pending_change_review_prerequisites_missing");
        db.ChangeTracker.Clear();
        (await db.TourPendingChangeSets.FindAsync(changeSet.Id))!.Status.Should().Be(TourPendingChangeStatus.PendingReview);
        (await db.Tours.FindAsync(tour.Id))!.Title.Should().Be("Seed tour");
        db.AuditLogs.Should().NotContain(log => log.ActionType == AuditActionTypes.TourPendingChangeApproved);
    }

    private static ApprovePendingChangeCommandHandler BuildHandler(
        TestDbContext db, string role = nameof(UserRole.Staff), long actingUserId = 500, TimeSpan? clockOffset = null)
    {
        if (role == nameof(UserRole.Staff) && db.Users.Find(actingUserId) is null)
        {
            db.Users.Add(new User
            {
                Id = actingUserId,
                Email = $"{actingUserId}@staff.test.local",
                FullName = "Staff Reviewer",
                Role = UserRole.Staff,
                Status = AccountStatus.Active,
            });
            db.SaveChanges();
        }

        return new(db, new FakeCurrentUserService { UserId = actingUserId, Role = role },
            new FakeDateTimeProvider { UtcNow = Now.AddHours(3) + (clockOffset ?? TimeSpan.Zero) },
            NullLogger<ApprovePendingChangeCommandHandler>.Instance);
    }

    private static async Task<(User Actor, Tour Tour)> SeedApprovedTourAsync(
        TestDbContext db, bool publish = false, bool extraFutureSchedule = false)
    {
        await TourAuthoringTestData.SeedReferenceDataAsync(db);
        var user = new User
        {
            Id = 1,
            Email = "1@test.local",
            FullName = "Operator",
            Role = UserRole.TourOperator,
            Status = AccountStatus.Active,
        };
        db.Users.Add(user);
        db.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = 1,
            User = user,
            CompanyName = "Tour Co",
            TaxCode = "Tax1",
            BusinessLicenseNo = "Lic1",
            ApprovalStatus = OperatorApprovalStatus.Approved,
        });
        var poi = (PointOfInterest)Activator.CreateInstance(typeof(PointOfInterest), nonPublic: true)!;
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Id))!.SetValue(poi, 88L);
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Status))!
            .SetValue(poi, PointOfInterestStatus.Active);
        db.PointsOfInterest.Add(poi);
        await db.SaveChangesAsync();

        var tour = Tour.CreateDraft(
            1, null, "Seed tour", "Seed description", 100_000m, 1,
            destinationIds: [TourAuthoringTestData.DestinationId], destinationSummary: "Da Nang",
            cancellationPolicy: TourAuthoringTestData.NewPolicy(),
            itineraryItems: [TourItineraryItem.Create(1, 1, 88, null, 60, null)],
            schedules: extraFutureSchedule
                ? [TourSchedule.Create(Now.AddDays(5), Now.AddDays(6), null, 10, Now, adultPrice: 100_000m),
                   TourSchedule.Create(Now.AddDays(9), Now.AddDays(10), null, 10, Now, adultPrice: 100_000m)]
                : [TourSchedule.Create(Now.AddDays(5), Now.AddDays(6), null, 10, Now, adultPrice: 100_000m)],
            nowUtc: Now);
        db.Tours.Add(tour);
        tour.SubmitForReview(Now);
        tour.Approve(99, Now);
        if (publish)
        {
            tour.Publish(99, Now);
        }
        await db.SaveChangesAsync();
        return (user, tour);
    }

    private static async Task<TourPendingChangeSet> CreateSubmittedDraftAsync(
        TestDbContext db, User actor, Tour tour, string? title = null, long? omitScheduleId = null)
    {
        var createHandler = new CreatePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now });
        var created = await createHandler.Handle(new CreatePendingChangeCommand(tour.Id), CancellationToken.None);
        var changeSet = await db.TourPendingChangeSets.FindAsync(created.Value.Id) ?? throw new InvalidOperationException();
        if (omitScheduleId is { } omitted)
        {
            var kept = PendingChangePayload.DeserializeSchedules(changeSet.SchedulesJson)
                .Where(schedule => schedule.ScheduleId != omitted).ToList();
            typeof(TourPendingChangeSet).GetProperty(nameof(TourPendingChangeSet.SchedulesJson))!
                .SetValue(changeSet, PendingChangePayload.SerializeSchedules(kept));
        }
        if (title is not null)
        {
            changeSet.SaveDraft(
                changeSet.CategoryId, title, changeSet.Description, changeSet.BasePrice, changeSet.DurationDays,
                changeSet.Inclusions, changeSet.Exclusions, changeSet.Highlights, changeSet.TravellerRequirements,
                changeSet.TimeZoneId, changeSet.DestinationIdsJson, changeSet.DestinationSummary,
                changeSet.CancellationPolicyTemplateId, changeSet.ItineraryItemsJson, changeSet.SchedulesJson,
                Now.AddHours(1));
        }
        changeSet.Submit(Now.AddHours(2));
        await db.SaveChangesAsync();
        return changeSet;
    }
}