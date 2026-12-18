using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Application.Features.Operator.Tours.Create;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Common;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Create;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Get;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Save;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Operator.Tours.PendingChanges;

public sealed class SavePendingChangeCommandHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Handle_WhenChangeSetIsPendingReview_ReturnsInvalidState()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var changeSet = await CreateDraftAsync(db, actor, tour);
        changeSet.Submit(Now);
        await db.SaveChangesAsync();
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now });

        var result = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, [new PendingChangeScheduleItem(
                null, Now.AddDays(10), Now.AddDays(11), null, 10)]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("operator_tour.invalid_state");
    }

    [Theory]
    [InlineData(TourPendingChangeStatus.Draft)]
    [InlineData(TourPendingChangeStatus.Rejected)]
    public async Task Handle_WhenChangeSetIsDraftOrRejected_SavesTheProposedFields(
        TourPendingChangeStatus status)
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var changeSet = await CreateDraftAsync(db, actor, tour);
        if (status == TourPendingChangeStatus.Rejected)
        {
            changeSet.Submit(Now);
            changeSet.Reject(99, "Fix pricing", Now);
            await db.SaveChangesAsync();
        }
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now.AddHours(1) });

        var result = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, [new PendingChangeScheduleItem(
                null, Now.AddDays(10), Now.AddDays(11), null, 10)], title: "Saved title"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var reloaded = await db.TourPendingChangeSets.FindAsync(changeSet.Id);
        reloaded!.Title.Should().Be("Saved title");
        reloaded.UpdatedAtUtc.Should().Be(Now.AddHours(1));
    }

    [Fact]
    public async Task Handle_WhenProposedScheduleCapacityIsBelowSoldSlots_ReturnsScheduleHasActiveBookings()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var liveSchedule = tour.Schedules.Single();
        liveSchedule.ReserveCapacity(5);
        await db.SaveChangesAsync();
        var changeSet = await CreateDraftAsync(db, actor, tour);
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now.AddHours(1) });

        var result = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, [new PendingChangeScheduleItem(
                liveSchedule.Id, Now.AddDays(20), Now.AddDays(21), null, 4)]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("operator_tour.schedule_has_active_bookings");
    }

    [Fact]
    public async Task Handle_WhenProposedScheduleCapacityEqualsSoldSlots_Succeeds()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var liveSchedule = tour.Schedules.Single();
        liveSchedule.ReserveCapacity(5);
        await db.SaveChangesAsync();
        var changeSet = await CreateDraftAsync(db, actor, tour);
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now.AddHours(1) });

        var result = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, [new PendingChangeScheduleItem(
                liveSchedule.Id, liveSchedule.StartAtUtc, liveSchedule.EndAtUtc, null, 5)]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_WhenSoldScheduleDepartureIsMoved_ReturnsScheduleTimeLocked()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var liveSchedule = tour.Schedules.Single();
        liveSchedule.ReserveCapacity(2);
        await db.SaveChangesAsync();
        var changeSet = await CreateDraftAsync(db, actor, tour);
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now.AddHours(1) });

        var result = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, [new PendingChangeScheduleItem(
                liveSchedule.Id, liveSchedule.StartAtUtc.AddDays(1), liveSchedule.EndAtUtc.AddDays(1), null, 10)]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(OperatorTourErrorCodes.ScheduleTimeLockedBySoldSlots);
    }

    [Fact]
    public async Task Handle_WhenSoldScheduleOnlyChangesMeetingPoint_Succeeds()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var liveSchedule = tour.Schedules.Single();
        liveSchedule.ReserveCapacity(2);
        await db.SaveChangesAsync();
        var changeSet = await CreateDraftAsync(db, actor, tour);
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now.AddHours(1) });

        var result = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, [new PendingChangeScheduleItem(
                liveSchedule.Id, liveSchedule.StartAtUtc, liveSchedule.EndAtUtc, "Cổng chợ Hội An", 10)]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_WhenUnsoldScheduleDepartureIsMoved_Succeeds()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var liveSchedule = tour.Schedules.Single();
        var changeSet = await CreateDraftAsync(db, actor, tour);
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now.AddHours(1) });

        var result = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, [new PendingChangeScheduleItem(
                liveSchedule.Id, liveSchedule.StartAtUtc.AddDays(1), liveSchedule.EndAtUtc.AddDays(1), null, 10)]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_WhenScheduleIdBelongsToAnotherTour_ReturnsScheduleNotOwnedByTour()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var (_, otherTour) = await SeedApprovedTourAsync(db, operatorId: 200, categoryKey: 2);
        var foreignScheduleId = otherTour.Schedules.Single().Id;
        var changeSet = await CreateDraftAsync(db, actor, tour);
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now.AddHours(1) });

        var result = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, [new PendingChangeScheduleItem(
                foreignScheduleId, Now.AddDays(20), Now.AddDays(21), null, 10)]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("operator_tour.schedule_not_owned_by_tour");
    }

    [Fact]
    public async Task Handle_WhenAPastDepartureScheduleIsInThePayload_IsNeverRejectedForBr22()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db, scheduleStartOffset: TimeSpan.FromDays(-10));
        var pastSchedule = tour.Schedules.Single();
        var changeSet = await CreateDraftAsync(db, actor, tour);
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now.AddHours(1) });

        var result = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, [new PendingChangeScheduleItem(
                pastSchedule.Id, pastSchedule.StartAtUtc, pastSchedule.EndAtUtc, pastSchedule.MeetingPoint,
                pastSchedule.TotalCapacity, AdultPrice: pastSchedule.AdultPrice)]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_WhenANewOrFutureEditedScheduleHasAnInvalidDate_ReturnsValidationFailure()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var changeSet = await CreateDraftAsync(db, actor, tour);
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now.AddHours(1) });

        var result = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, [new PendingChangeScheduleItem(
                null, Now.AddHours(1).AddDays(-1), Now.AddHours(2), null, 10)]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("operator_tour.invalid_schedule_date");
    }

    [Fact]
    public async Task Handle_AndGetCurrent_PreservesTransportModesAndEvaluatesTravelTimeWarnings()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db);
        var poi1 = (await db.PointsOfInterest.FindAsync(81L))!;
        var poi2 = (PointOfInterest)Activator.CreateInstance(typeof(PointOfInterest), nonPublic: true)!;
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Id))!.SetValue(poi2, 89L);
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Name))!.SetValue(poi2, "Stop B");
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Status))!
            .SetValue(poi2, PointOfInterestStatus.Active);
        db.PointsOfInterest.Add(poi2);
        db.RouteSegments.Add(RouteSegment.Create(poi1, poi2, 35m, 120, TransportMode.Car, null, 1, Guid.NewGuid(), Now));
        await db.SaveChangesAsync();

        var changeSet = await CreateDraftAsync(db, actor, tour);
        var warningService = new TourItineraryWarningService(db);
        var saveHandler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id },
            new FakeDateTimeProvider { UtcNow = Now.AddHours(1) },
            warningService);

        var saveResult = await saveHandler.Handle(
            new SavePendingChangeCommand(
                tour.Id, changeSet.Id, 1, "Saved title", "Description", 200_000m, 1,
                [TourAuthoringTestData.DestinationId], TourAuthoringTestData.PolicyTemplateId, null, null,
                [
                    new CreateTourItineraryItemRequest(1, 1, 81L, new TimeOnly(8, 0), 60, null, null, TransportMode.Car),
                    new CreateTourItineraryItemRequest(1, 2, 89L, new TimeOnly(9, 15), 60, null),
                ],
                [new PendingChangeScheduleItem(null, Now.AddDays(10), Now.AddDays(11), null, 10)],
                TransportMode: TransportMode.Walking),
            CancellationToken.None);

        saveResult.IsSuccess.Should().BeTrue();
        saveResult.Value.Warnings.Should().Contain(w =>
            w.Code == TourItineraryWarningCodes.InsufficientTravelTime
            && w.TransportMode == nameof(TransportMode.Car)
            && w.RequiredTravelMinutes == 120
            && w.AvailableMinutes == 15
            && w.ShortfallMinutes == 105);

        var getHandler = new GetCurrentPendingChangeQueryHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, warningService);
        var getResult = await getHandler.Handle(new GetCurrentPendingChangeQuery(tour.Id), CancellationToken.None);

        getResult.IsSuccess.Should().BeTrue();
        getResult.Value.TransportMode.Should().Be(TransportMode.Walking);
        getResult.Value.ItineraryItems[0].TransportModeToNext.Should().Be(TransportMode.Car);
        getResult.Value.Warnings.Should().Contain(w =>
            w.Code == TourItineraryWarningCodes.InsufficientTravelTime && w.ShortfallMinutes == 105);
    }

    [Fact]
    public async Task Handle_ValidatesCategoryAgainstActiveTourCategoriesNotPoiCategories()
    {
        await using var db = TestDbContext.Create();
        var (actor, tour) = await SeedApprovedTourAsync(db, categoryKey: 44);
        var poiCategory = PoiCategory.Create("Food & Drink", null);
        typeof(PoiCategory).GetProperty(nameof(PoiCategory.Id))!.SetValue(poiCategory, 67);
        db.PoiCategories.Add(poiCategory);
        var inactiveTourCategory = TourCategory.Create("INACTIVE_CAT", "Inactive Category");
        typeof(TourCategory).GetProperty(nameof(TourCategory.Id))!.SetValue(inactiveTourCategory, 45);
        typeof(TourCategory).GetProperty(nameof(TourCategory.IsActive))!.SetValue(inactiveTourCategory, false);
        db.TourCategories.Add(inactiveTourCategory);
        await db.SaveChangesAsync();

        var changeSet = await CreateDraftAsync(db, actor, tour);
        var handler = new SavePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now.AddHours(1) });
        var schedules = new[] { new PendingChangeScheduleItem(null, Now.AddDays(10), Now.AddDays(11), null, 10) };

        var activeTourCatResult = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, schedules, poiId: 124, categoryId: 44), CancellationToken.None);
        var poiOnlyCatResult = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, schedules, poiId: 124, categoryId: 67), CancellationToken.None);
        var inactiveTourCatResult = await handler.Handle(
            BuildCommand(tour.Id, changeSet.Id, schedules, poiId: 124, categoryId: 45), CancellationToken.None);

        activeTourCatResult.IsSuccess.Should().BeTrue();
        poiOnlyCatResult.IsFailure.Should().BeTrue();
        poiOnlyCatResult.ErrorCode.Should().Be(OperatorTourErrorCodes.CategoryNotFound);
        inactiveTourCatResult.IsFailure.Should().BeTrue();
        inactiveTourCatResult.ErrorCode.Should().Be(OperatorTourErrorCodes.CategoryNotFound);
    }

    private static SavePendingChangeCommand BuildCommand(
        long tourId, long changeSetId, IReadOnlyList<PendingChangeScheduleItem> schedules,
        string title = "Title", long poiId = 81, int? categoryId = 1) =>
        new(tourId, changeSetId, categoryId, title, "Description", 200_000m, 1,
            [TourAuthoringTestData.DestinationId], TourAuthoringTestData.PolicyTemplateId, null, null,
            [new CreateTourItineraryItemRequest(1, 1, poiId, null, 60, null)], schedules);

    private static async Task<(User Actor, Tour Tour)> SeedApprovedTourAsync(
        TestDbContext db, long operatorId = 1, int categoryKey = 1,
        TimeSpan? scheduleStartOffset = null)
    {
        await TourAuthoringTestData.SeedReferenceDataAsync(db);
        var user = new User
        {
            Id = operatorId,
            Email = $"{operatorId}@test.local",
            FullName = "Operator",
            Role = UserRole.TourOperator,
            Status = AccountStatus.Active,
        };
        db.Users.Add(user);
        db.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = operatorId,
            User = user,
            CompanyName = "Tour Co",
            TaxCode = $"Tax{operatorId}",
            BusinessLicenseNo = $"Lic{operatorId}",
            ApprovalStatus = OperatorApprovalStatus.Approved,
        });
        var poiId = 80 + categoryKey;
        var poi = (PointOfInterest)Activator.CreateInstance(typeof(PointOfInterest), nonPublic: true)!;
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Id))!.SetValue(poi, (long)poiId);
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Status))!
            .SetValue(poi, PointOfInterestStatus.Active);
        db.PointsOfInterest.Add(poi);

        if (!await db.TourCategories.AnyAsync(category => category.Id == categoryKey))
        {
            var tourCategory = TourCategory.Create($"CAT_{categoryKey}", $"Category {categoryKey}");
            typeof(TourCategory).GetProperty(nameof(TourCategory.Id))!.SetValue(tourCategory, categoryKey);
            db.TourCategories.Add(tourCategory);
        }
        await db.SaveChangesAsync();

        var start = Now.Add(scheduleStartOffset ?? TimeSpan.FromDays(5));
        var tour = Tour.CreateDraft(
            operatorId, null, "Seed tour", "Seed description", 100_000m, 1,
            destinationIds: [TourAuthoringTestData.DestinationId], destinationSummary: "Da Nang",
            cancellationPolicy: TourAuthoringTestData.NewPolicy(),
            itineraryItems: [TourItineraryItem.Create(1, 1, poiId, null, 60, null)],
            schedules: [TourSchedule.Create(start, start.AddDays(1), null, 10, Now, adultPrice: 100_000m)],
            nowUtc: Now);
        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        return (user, tour);
    }

    private static async Task<TourPendingChangeSet> CreateDraftAsync(TestDbContext db, User actor, Tour tour)
    {
        tour.SubmitForReview(Now);
        tour.Approve(99, Now);
        await db.SaveChangesAsync();
        var createHandler = new CreatePendingChangeCommandHandler(db,
            new FakeCurrentUserService { UserId = actor.Id }, new FakeDateTimeProvider { UtcNow = Now });
        var created = await createHandler.Handle(new CreatePendingChangeCommand(tour.Id), CancellationToken.None);
        return await db.TourPendingChangeSets.FindAsync(created.Value.Id) ?? throw new InvalidOperationException();
    }
}