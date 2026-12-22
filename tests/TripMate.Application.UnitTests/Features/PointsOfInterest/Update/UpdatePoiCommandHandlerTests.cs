using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Common.Media;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Detail;
using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Application.Features.PointsOfInterest.Update;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.Features.PointsOfInterest.PoiUpdateTestSeeds;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Update;

public class UpdatePoiCommandHandlerTests
{
    private static readonly DateTimeOffset UpdateNow = Now.AddHours(2);

    [Fact]
    public async Task Handle_PhotoOnlyReplacementRetainsSelectedPhotosAddsNewAndAudits()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Administrator);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var retained = PoiPhoto.Create(poi, "https://example.com/keep.png", "Keep", 0);
        var replaced = PoiPhoto.Create(poi, "https://res.cloudinary.com/tripmate/image/upload/v123/poi-photos/old.png", "Old", 1);
        db.PoiPhotos.AddRange(retained, replaced);
        await db.SaveChangesAsync(default);
        var poiId = poi.Id;
        var command = CommandFrom(poi.ToMasterData(), poiId, poi.UpdatedAtUtc) with
        {
            RetainedPhotoIds = [retained.Id],
            Photos = [NewPhoto()],
        };
        db.ChangeTracker.Clear();
        var storage = new RecordingPoiPhotoStorage();
        var handler = CreateHandler(db, actor.Id, photoInspector: new AcceptingPoiImageInspector(), photoStorage: storage);

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Contain("photos");
        result.Value.Poi.UpdatedAtUtc.Should().Be(UpdateNow);
        result.Value.Poi.Photos.Should().HaveCount(2);
        result.Value.Poi.Photos.Select(photo => photo.Url).Should().Equal(
            "https://example.com/keep.png", "https://example.com/new.png");
        storage.UploadPublicIds.Should().HaveCount(1);
        storage.DeletePublicIds.Should().BeEmpty("persisted media is removed only from the DB until public storage IDs are modeled");
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PoiPhotos.CountAsync(photo => photo.PointOfInterestId == poiId)).Should().Be(2);
        (await verify.AuditLogs.CountAsync()).Should().Be(1);
        var publicDetail = await new GetPoiDetailQueryHandler(
            verify,
            new FakeDateTimeProvider { UtcNow = UpdateNow },
            NullLogger<GetPoiDetailQueryHandler>.Instance)
            .Handle(new GetPoiDetailQuery(poiId), CancellationToken.None);
        publicDetail.IsSuccess.Should().BeTrue();
        publicDetail.Value.Photos.Select(photo => photo.Url).Should().Equal(
            "https://example.com/keep.png", "https://example.com/new.png");
    }

    [Fact]
    public async Task Handle_PhotoUpdateRejectsRetainedPhotoOwnedByAnotherPoi()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var otherPoi = await SeedPoi(db, "Other Beach", category.Id);
        var foreign = PoiPhoto.Create(otherPoi, "https://example.com/foreign.png");
        db.PoiPhotos.Add(foreign);
        await db.SaveChangesAsync(default);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            RetainedPhotoIds = [foreign.Id],
        };
        db.ChangeTracker.Clear();
        var storage = new RecordingPoiPhotoStorage();

        var result = await CreateHandler(db, actor.Id, photoInspector: new AcceptingPoiImageInspector(), photoStorage: storage)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.InvalidPhoto);
        storage.UploadPublicIds.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_PhotoUpdateRejectsMoreThanFourFinalPhotosWithoutUploading()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var existing = Enumerable.Range(0, 4)
            .Select(index => PoiPhoto.Create(poi, $"https://example.com/{index}.png", sortOrder: index)).ToArray();
        db.PoiPhotos.AddRange(existing);
        await db.SaveChangesAsync(default);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            RetainedPhotoIds = existing.Select(photo => photo.Id).ToArray(),
            Photos = [NewPhoto()],
        };
        db.ChangeTracker.Clear();
        var storage = new RecordingPoiPhotoStorage();

        var result = await CreateHandler(db, actor.Id, photoInspector: new AcceptingPoiImageInspector(), photoStorage: storage)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.InvalidPhoto);
        storage.UploadPublicIds.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_PhotoUpdateAllowsReplacingOneOfFiveExistingPhotos()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var existing = Enumerable.Range(0, 5)
            .Select(index => PoiPhoto.Create(poi, $"https://example.com/{index}.png", sortOrder: index)).ToArray();
        db.PoiPhotos.AddRange(existing);
        await db.SaveChangesAsync(default);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            RetainedPhotoIds = existing.Skip(1).Select(photo => photo.Id).ToArray(),
            Photos = [NewPhoto()],
        };
        db.ChangeTracker.Clear();
        var storage = new RecordingPoiPhotoStorage();

        var result = await CreateHandler(db, actor.Id, photoInspector: new AcceptingPoiImageInspector(), photoStorage: storage)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Poi.Photos.Should().HaveCount(5);
        storage.UploadPublicIds.Should().HaveCount(1);
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PoiPhotos.CountAsync(photo => photo.PointOfInterestId == poi.Id)).Should().Be(5);
    }

    [Fact]
    public async Task Handle_PhotoUpdateRejectsSixthPhotoWhenFiveAlreadyExist()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var existing = Enumerable.Range(0, 5)
            .Select(index => PoiPhoto.Create(poi, $"https://example.com/{index}.png", sortOrder: index)).ToArray();
        db.PoiPhotos.AddRange(existing);
        await db.SaveChangesAsync(default);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            RetainedPhotoIds = existing.Select(photo => photo.Id).ToArray(),
            Photos = [NewPhoto()],
        };
        db.ChangeTracker.Clear();
        var storage = new RecordingPoiPhotoStorage();

        var result = await CreateHandler(db, actor.Id, photoInspector: new AcceptingPoiImageInspector(), photoStorage: storage)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.InvalidPhoto);
        storage.UploadPublicIds.Should().BeEmpty();
        (await db.PoiPhotos.CountAsync(photo => photo.PointOfInterestId == poi.Id)).Should().Be(5);
    }

    [Fact]
    public async Task Handle_PhotoUpdateRejectsInvalidImageAndPreservesExistingPhotos()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var old = PoiPhoto.Create(poi, "https://example.com/old.png");
        db.PoiPhotos.Add(old);
        await db.SaveChangesAsync(default);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            RetainedPhotoIds = [old.Id],
            Photos = [NewPhoto()],
        };
        db.ChangeTracker.Clear();
        var storage = new RecordingPoiPhotoStorage();

        var result = await CreateHandler(db, actor.Id, photoInspector: new RejectingPoiImageInspector(), photoStorage: storage)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.InvalidPhoto);
        storage.UploadPublicIds.Should().BeEmpty();
        (await db.PoiPhotos.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_PhotoStorageFailureReturnsUnavailableAndCleansAttemptedUpload()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var old = PoiPhoto.Create(poi, "https://example.com/old.png");
        db.PoiPhotos.Add(old);
        await db.SaveChangesAsync(default);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            RetainedPhotoIds = [old.Id],
            Photos = [NewPhoto()],
        };
        db.ChangeTracker.Clear();
        var storage = new RecordingPoiPhotoStorage { ReturnNullOnUpload = true };

        var result = await CreateHandler(db, actor.Id, photoInspector: new AcceptingPoiImageInspector(), photoStorage: storage)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.PhotoStorageUnavailable);
        storage.UploadPublicIds.Should().HaveCount(1);
        storage.DeletePublicIds.Should().Equal(storage.UploadPublicIds);
        (await db.PoiPhotos.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_StalePhotoUpdateDoesNotUploadOrChangeExistingPhotos()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var old = PoiPhoto.Create(poi, "https://res.cloudinary.com/tripmate/image/upload/v123/poi-photos/old.png");
        db.PoiPhotos.Add(old);
        await db.SaveChangesAsync(default);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc.AddMinutes(-1)) with
        {
            RetainedPhotoIds = [],
            Photos = [NewPhoto()],
        };
        db.ChangeTracker.Clear();
        var storage = new RecordingPoiPhotoStorage();

        var result = await CreateHandler(db, actor.Id, photoInspector: new AcceptingPoiImageInspector(), photoStorage: storage)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.StaleVersion);
        storage.UploadPublicIds.Should().BeEmpty();
        (await db.PoiPhotos.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_PhotoSaveFailureDeletesNewStorageAndPreservesExistingPhoto()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var old = PoiPhoto.Create(poi, "https://example.com/old.png");
        db.PoiPhotos.Add(old);
        await db.SaveChangesAsync(default);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            RetainedPhotoIds = [],
            Photos = [NewPhoto()],
        };
        db.ChangeTracker.Clear();
        var storage = new RecordingPoiPhotoStorage();
        db.SaveChangesAttemptFailureFactory = _ => new InvalidOperationException("save failed");

        var act = () => CreateHandler(db, actor.Id, photoInspector: new AcceptingPoiImageInspector(), photoStorage: storage)
            .Handle(command, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        storage.UploadPublicIds.Should().HaveCount(1);
        storage.DeletePublicIds.Should().Equal(storage.UploadPublicIds);
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PoiPhotos.CountAsync()).Should().Be(1);
        (await verify.PoiPhotos.SingleAsync()).Url.Should().Be("https://example.com/old.png");
        (await verify.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_PhotoCommitFailureKeepsUploadedStorageForUnknownCommitOutcome()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            RetainedPhotoIds = [],
            Photos = [NewPhoto()],
        };
        db.ChangeTracker.Clear();
        var storage = new RecordingPoiPhotoStorage();
        db.SerializableTransactionCompletionFailureFactory = _ => new InvalidOperationException("commit acknowledgement lost");

        var act = () => CreateHandler(db, actor.Id, photoInspector: new AcceptingPoiImageInspector(), photoStorage: storage)
            .Handle(command, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("commit acknowledgement lost");
        storage.UploadPublicIds.Should().HaveCount(1);
        storage.DeletePublicIds.Should().BeEmpty("a commit error can leave SQL committed even though the caller saw an exception");
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PoiPhotos.CountAsync(photo => photo.PointOfInterestId == poi.Id)).Should().Be(1);
        (await verify.PoiPhotos.SingleAsync()).Url.Should().Be("https://example.com/new.png");
        (await verify.AuditLogs.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(UserRole.Staff)]
    [InlineData(UserRole.Administrator)]
    public async Task Handle_StaffAndAdministrator_UpdateAllFieldsAndWriteOneAuditRow(UserRole role)
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, role);
        var beach = await SeedCategory(db, "Beach");
        var museum = await SeedCategory(db, "Museum");
        var tag1 = await SeedTag(db, "family");
        var tag2 = await SeedTag(db, "sunset");
        var tag3 = await SeedTag(db, "quiet");
        var hours = new[]
        {
            PoiOpeningHour.Create(0, new TimeOnly(8, 0), new TimeOnly(18, 0), false),
            PoiOpeningHour.Create(1, new TimeOnly(8, 0), new TimeOnly(18, 0), false),
        };
        var poi = await SeedPoi(db, "My Khe Beach", beach.Id, hours, [tag1.Id, tag2.Id]);
        var poiId = poi.Id;
        var stamp = poi.UpdatedAtUtc;
        db.ChangeTracker.Clear();

        var command = new UpdatePoiCommand(
            "  Museum of Cham Sculpture ",
            museum.Id,
            16.0700004m,
            108.2200006m,
            "  2 Tran Phu  ",
            "  Cham relics  ",
            IndoorOutdoorType.Indoor,
            45,
            true,
            [
                new CreatePoiOpeningHourInput(1, new TimeOnly(9, 0), new TimeOnly(17, 0), false),
                new CreatePoiOpeningHourInput(2, null, null, true),
            ],
            [tag2.Id, tag3.Id],
            stamp)
        {
            PoiId = poiId,
        };
        var poiLock = new StubPoiDeactivationLock();
        var handler = CreateHandler(db, actor.Id, poiLock);
        var savesBefore = db.SaveChangesAsyncCallCount;

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.MessageCode.Should().Be(PoiUpdateMessages.Msg192);
        result.Value.Message.Should().Be(PoiUpdateMessages.Msg192Message);
        string[] allFields =
        [
            PoiMasterDataFields.Address,
            PoiMasterDataFields.AverageVisitDurationMinutes,
            PoiMasterDataFields.CategoryId,
            PoiMasterDataFields.Description,
            PoiMasterDataFields.HasShelter,
            PoiMasterDataFields.IndoorOutdoor,
            PoiMasterDataFields.Latitude,
            PoiMasterDataFields.Longitude,
            PoiMasterDataFields.Name,
            PoiMasterDataFields.OpeningHours,
            PoiMasterDataFields.TagIds,
        ];
        result.Value.ChangedFields.Should().Equal(allFields);
        result.Value.Poi.Name.Should().Be("Museum of Cham Sculpture");
        result.Value.Poi.UpdatedAtUtc.Should().Be(UpdateNow);
        poiLock.AcquiredPoiIds.Should().Equal(poiId);
        db.TransactionExecutionCount.Should().Be(1);
        db.SaveChangesAsyncCallCount.Should().Be(savesBefore + 1, "the POI change and its audit row share one save");

        await using var verify = TestDbContext.Create(dbName);
        var stored = await verify.PointsOfInterest
            .Include(p => p.OpeningHours)
            .Include(p => p.PoiTags)
            .SingleAsync(p => p.Id == poiId);
        stored.Name.Should().Be("Museum of Cham Sculpture");
        stored.CategoryId.Should().Be(museum.Id);
        stored.Latitude.Should().Be(16.070000m);
        stored.Longitude.Should().Be(108.220001m);
        stored.Address.Should().Be("2 Tran Phu");
        stored.Description.Should().Be("Cham relics");
        stored.IndoorOutdoor.Should().Be(IndoorOutdoorType.Indoor);
        stored.AverageVisitDurationMinutes.Should().Be(45);
        stored.HasShelter.Should().BeTrue();
        stored.Status.Should().Be(PointOfInterestStatus.Active);
        stored.UpdatedAtUtc.Should().Be(UpdateNow);
        stored.OpeningHours.OrderBy(h => h.DayOfWeek).Select(h => h.DayOfWeek).Should().Equal((byte)1, (byte)2);
        stored.OpeningHours.Single(h => h.DayOfWeek == 1).OpenTime.Should().Be(new TimeOnly(9, 0));
        stored.OpeningHours.Single(h => h.DayOfWeek == 2).IsClosed.Should().BeTrue();
        stored.PoiTags.Select(m => m.TagId).Order().Should().Equal(new[] { tag2.Id, tag3.Id }.Order());

        var audit = await verify.AuditLogs.SingleAsync();
        audit.ActionType.Should().Be(AuditActionTypes.PoiUpdate);
        audit.AffectedEntity.Should().Be(AuditEntityTypes.PointOfInterest);
        audit.AffectedEntityId.Should().Be(poiId);
        audit.ActorUserId.Should().Be(actor.Id);
        audit.Result.Should().Be(AuditOutcome.Success);
        audit.CreatedAtUtc.Should().Be(UpdateNow);
        using var afterJson = JsonDocument.Parse(audit.AfterData!);
        afterJson.RootElement.GetProperty("changedFields").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal(allFields);
        afterJson.RootElement.GetProperty("acknowledgedReferences").ValueKind.Should().Be(JsonValueKind.Null);
        using var beforeJson = JsonDocument.Parse(audit.BeforeData!);
        beforeJson.RootElement.GetProperty("changes").GetProperty("name").GetString().Should().Be("My Khe Beach");
    }

    [Fact]
    public async Task Handle_ExpectedVersionInAnotherOffset_IsAcceptedAsSameInstant()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc.ToOffset(TimeSpan.FromHours(7)));
        command = command with { Name = "Renamed Beach" };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal(PoiMasterDataFields.Name);
    }

    [Theory]
    [InlineData(UserRole.Traveler, AccountStatus.Active)]
    [InlineData(UserRole.TourOperator, AccountStatus.Active)]
    [InlineData(UserRole.Staff, AccountStatus.Inactive)]
    [InlineData(UserRole.Administrator, AccountStatus.Inactive)]
    public async Task Handle_NonActiveOrWrongRole_ReturnsAccessRequiredAndWritesNothing(
        UserRole role,
        AccountStatus status)
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, role, status);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with { Name = "Renamed Beach" };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ManagedPoiErrors.AccessRequired);
        result.ErrorMessage.Should().Be(PoiDeactivationErrors.Msg126Message);
        await AssertNothingWrittenAsync(db, poi.Id, "My Khe Beach");
    }

    [Theory]
    [InlineData(UserRole.Traveler, AccountStatus.Active)]
    [InlineData(UserRole.TourOperator, AccountStatus.Active)]
    [InlineData(UserRole.Staff, AccountStatus.Locked)]
    [InlineData(UserRole.Staff, AccountStatus.Inactive)]
    [InlineData(UserRole.Administrator, AccountStatus.Locked)]
    [InlineData(UserRole.Administrator, AccountStatus.Inactive)]
    public async Task Handle_NoPermissionAndMissingPoi_ReturnsAccessRequiredNotNotFound(
        UserRole role,
        AccountStatus status)
    {
        // Spec 5.2 evaluation order: the access check comes before the POI lookup, so a caller without
        // permission cannot probe which ids exist.
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, role, status);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var command = CommandFrom(poi.ToMasterData(), poi.Id + 999, poi.UpdatedAtUtc);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ManagedPoiErrors.AccessRequired);
        result.ErrorMessage.Should().Be(PoiDeactivationErrors.Msg126Message);
        await AssertNothingWrittenAsync(db, poi.Id, "My Khe Beach");
    }

    [Fact]
    public async Task Handle_WithoutSignedInUser_ReturnsAccessRequiredAndWritesNothing()
    {
        await using var db = TestDbContext.Create();
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with { Name = "Renamed Beach" };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, null).Handle(command, CancellationToken.None);

        result.ErrorCode.Should().Be(ManagedPoiErrors.AccessRequired);
        await AssertNothingWrittenAsync(db, poi.Id, "My Khe Beach");
    }

    [Fact]
    public async Task Handle_MissingPoi_ReturnsNotFound()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var command = CommandFrom(poi.ToMasterData(), poi.Id + 999, poi.UpdatedAtUtc);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.NotFound);
        result.ErrorMessage.Should().Be(PoiErrorMessages.NotFound);
    }

    [Fact]
    public async Task Handle_InactivePoi_ReturnsInactiveAndWritesNothing()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Administrator);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "Closed Beach", category.Id, status: PointOfInterestStatus.Inactive);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with { Name = "Renamed Beach" };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.Inactive);
        result.ErrorMessage.Should().Be(PoiErrorMessages.Inactive);
        await AssertNothingWrittenAsync(db, poi.Id, "Closed Beach");
    }

    [Fact]
    public async Task Handle_StaleVersion_ReturnsStaleVersionAndWritesNothing()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var staleStamp = poi.UpdatedAtUtc.AddTicks(-1);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, staleStamp) with { Name = "Renamed Beach" };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.StaleVersion);
        result.ErrorMessage.Should().Be(PoiErrorMessages.StaleVersion);
        await AssertNothingWrittenAsync(db, poi.Id, "My Khe Beach");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_MissingCategoryOrTag_ReturnsReferenceNotFound(bool missingCategory)
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var tag = await SeedTag(db, "family");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id, tagIds: [tag.Id]);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with { Name = "Renamed Beach" };
        command = missingCategory
            ? command with { CategoryId = 9999 }
            : command with { TagIds = [tag.Id, 9999] };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.ReferenceNotFound);
        result.ErrorMessage.Should().Be(missingCategory
            ? "The selected POI category does not exist."
            : "One or more selected POI tags do not exist.");
        await AssertNothingWrittenAsync(db, poi.Id, "My Khe Beach", expectedTags: 1);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task Handle_CategoryChangeWithProviderLinkOrCommercialService_IsBlockedWithMetadata(
        bool expectedHasProviderLink,
        int expectedServiceCount)
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var beach = await SeedCategory(db, "Beach");
        var museum = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "My Khe Beach", beach.Id);
        if (expectedHasProviderLink)
        {
            await SeedProviderLink(db, poi.Id, expectedServiceCount);
        }
        else
        {
            await SeedReferences(db, poi.Id, itineraries: 0, routes: 0, pendingBookings: expectedServiceCount);
        }

        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with { CategoryId = museum.Id };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.CategoryChangeBlocked);
        result.ErrorMessage.Should().Be(PoiErrorMessages.CategoryChangeBlocked);
        result.ErrorMetadata["hasProviderLink"].Should().Be(expectedHasProviderLink);
        result.ErrorMetadata["commercialServiceCount"].Should().Be(expectedServiceCount);
        await AssertNothingWrittenAsync(db, poi.Id, "My Khe Beach");
        (await db.PointsOfInterest.AsNoTracking().SingleAsync(p => p.Id == poi.Id)).CategoryId
            .Should().Be(beach.Id);
    }

    [Fact]
    public async Task Handle_UnchangedCategoryWithCommercialData_Succeeds()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Hotel");
        var poi = await SeedPoi(db, "Sea View Hotel", category.Id);
        await SeedProviderLink(db, poi.Id, 2);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with { Name = "Sea View Hotel 2" };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal(PoiMasterDataFields.Name);
        (await db.CommercialServices.AsNoTracking().CountAsync(s => s.PoiId == poi.Id)).Should().Be(2);
        (await db.ProviderPoiLinks.AsNoTracking().CountAsync(l => l.PointOfInterestId == poi.Id)).Should().Be(1);
    }

    [Fact]
    public async Task Handle_CategoryChangeWithoutCommercialData_Succeeds()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var beach = await SeedCategory(db, "Beach");
        var museum = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "My Khe Beach", beach.Id);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with { CategoryId = museum.Id };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal(PoiMasterDataFields.CategoryId);
        result.Value.Poi.CategoryId.Should().Be(museum.Id);
        result.Value.Poi.CategoryName.Should().Be("Museum");
    }

    [Fact]
    public async Task Handle_ResendingCurrentValues_IsNoOp()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var tag = await SeedTag(db, "family");
        var otherTag = await SeedTag(db, "sunset");
        var hours = new[] { PoiOpeningHour.Create(0, new TimeOnly(8, 0), new TimeOnly(18, 0), false) };
        var poi = await SeedPoi(db, "My Khe Beach", category.Id, hours, [tag.Id, otherTag.Id]);
        var poiId = poi.Id;
        var stamp = poi.UpdatedAtUtc;
        var command = CommandFrom(poi.ToMasterData(), poiId, stamp) with
        {
            Name = "  My Khe Beach  ",
            Address = "   ",
            Latitude = 16.0612344m,
            Longitude = 108.2476541m,
            TagIds = [otherTag.Id, tag.Id],
        };
        db.ChangeTracker.Clear();
        var savesBefore = db.SaveChangesAsyncCallCount;

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.MessageCode.Should().Be(PoiUpdateMessages.Msg192);
        result.Value.Message.Should().Be(PoiUpdateMessages.Msg192Message);
        result.Value.ChangedFields.Should().BeEmpty();
        result.Value.Poi.Id.Should().Be(poiId);
        result.Value.Poi.UpdatedAtUtc.Should().Be(stamp);
        db.SaveChangesAsyncCallCount.Should().Be(savesBefore);
        await using var verify = TestDbContext.Create(dbName);
        (await verify.AuditLogs.CountAsync()).Should().Be(0);
        (await verify.PointsOfInterest.SingleAsync()).UpdatedAtUtc.Should().Be(stamp);
    }

    [Fact]
    public async Task Handle_ClearsOpeningHoursAndTagsWhenEmptyListsSent()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var tag = await SeedTag(db, "family");
        var hours = new[]
        {
            PoiOpeningHour.Create(0, new TimeOnly(8, 0), new TimeOnly(18, 0), false),
            PoiOpeningHour.Create(3, null, null, true),
        };
        var poi = await SeedPoi(db, "My Khe Beach", category.Id, hours, [tag.Id]);
        var poiId = poi.Id;
        var command = CommandFrom(poi.ToMasterData(), poiId, poi.UpdatedAtUtc) with
        {
            OpeningHours = [],
            TagIds = [],
        };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal(PoiMasterDataFields.OpeningHours, PoiMasterDataFields.TagIds);
        result.Value.Poi.OpeningHours.Should().BeEmpty();
        result.Value.Poi.TagIds.Should().BeEmpty();
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PoiOpeningHours.CountAsync(h => h.PointOfInterestId == poiId)).Should().Be(0);
        (await verify.PoiTags.CountAsync(m => m.PointOfInterestId == poiId)).Should().Be(0);
        (await verify.Tags.CountAsync()).Should().Be(1);
        (await verify.AuditLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_AuditSaveFailure_PropagatesAndPersistsNothing()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var poiId = poi.Id;
        var command = CommandFrom(poi.ToMasterData(), poiId, poi.UpdatedAtUtc) with { Name = "Renamed Beach" };
        db.ChangeTracker.Clear();
        var failingSave = db.SaveChangesAsyncCallCount + 1;
        db.SaveChangesAttemptFailureFactory = attempt =>
            attempt == failingSave ? new InvalidOperationException("save failed") : null;

        var act = () => CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PointsOfInterest.SingleAsync()).Name.Should().Be("My Khe Beach");
        (await verify.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_OpeningHoursStatusChange_IsSavedLoggedAndReturned()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Bridge");
        var poi = await SeedPoi(db, "Dragon Bridge", category.Id);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            OpeningHoursStatus = OpeningHoursStatus.Estimated,
        };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal(PoiMasterDataFields.OpeningHoursStatus);
        result.Value.Poi.OpeningHoursStatus.Should().Be(OpeningHoursStatus.Estimated);
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PointsOfInterest.SingleAsync()).OpeningHoursStatus.Should().Be(OpeningHoursStatus.Estimated);
        var audit = await verify.AuditLogs.SingleAsync();
        audit.AfterData.Should().Contain("\"openingHoursStatus\":\"Estimated\"");
    }

    [Fact]
    public async Task Handle_WithoutAnOpeningHoursStatus_KeepsTheStoredOne()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Bridge");
        var poi = await SeedPoi(db, "Dragon Bridge", category.Id);
        poi.ApplyMasterData(
            poi.ToMasterData() with { OpeningHoursStatus = OpeningHoursStatus.Estimated }, category, [], Now);
        await db.SaveChangesAsync(default);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            Name = "Cầu Rồng",
            OpeningHoursStatus = null,
        };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal(PoiMasterDataFields.Name);
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PointsOfInterest.SingleAsync()).OpeningHoursStatus.Should().Be(OpeningHoursStatus.Estimated);
    }

    [Fact]
    public async Task Handle_AddsABreak_LogsItAndReturnsIt()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(
            db, "Cham Museum", category.Id,
            hours: [PoiOpeningHour.Create(2, new TimeOnly(7, 30), new TimeOnly(17, 0), false)]);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            OpeningBreaks = [new PoiOpeningBreakInput(2, new TimeOnly(11, 30), new TimeOnly(13, 30))],
        };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal(PoiMasterDataFields.OpeningBreaks);
        result.Value.Poi.OpeningBreaks.Should().Equal(new PoiOpeningBreakDto(2, new TimeOnly(11, 30), new TimeOnly(13, 30)));
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PoiOpeningBreaks.CountAsync()).Should().Be(1);
        (await verify.AuditLogs.SingleAsync()).AfterData.Should().Contain(PoiMasterDataFields.OpeningBreaks);
    }

    [Fact]
    public async Task Handle_WithoutBreaks_KeepsThoseThatStillFitTheHours()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(
            db, "Cham Museum", category.Id,
            hours:
            [
                PoiOpeningHour.Create(2, new TimeOnly(7, 30), new TimeOnly(17, 0), false),
                PoiOpeningHour.Create(3, new TimeOnly(7, 30), new TimeOnly(17, 0), false),
            ]);
        poi.AddOpeningBreak(PoiOpeningBreak.Create(2, new TimeOnly(11, 30), new TimeOnly(13, 30)));
        poi.AddOpeningBreak(PoiOpeningBreak.Create(3, new TimeOnly(11, 30), new TimeOnly(13, 30)));
        await db.SaveChangesAsync(default);
        // An older client: no breaks, and Wednesday now closes at noon.
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            OpeningHours =
            [
                new CreatePoiOpeningHourInput(2, new TimeOnly(7, 30), new TimeOnly(17, 0), false),
                new CreatePoiOpeningHourInput(3, new TimeOnly(7, 30), new TimeOnly(12, 0), false),
            ],
            OpeningBreaks = null,
            ReferenceSnapshotToken = null,
        };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PoiOpeningBreaks.Select(pause => pause.DayOfWeek).ToListAsync()).Should().Equal((byte)2);
    }

    private static UpdatePoiCommandHandler CreateHandler(
        TestDbContext db,
        long? actorId,
        StubPoiDeactivationLock? poiLock = null,
        ITourMediaImageInspector? photoInspector = null,
        IPoiPhotoStorage? photoStorage = null) =>
        new(
            db,
            new FakeCurrentUserService { UserId = actorId },
            new FakeDateTimeProvider { UtcNow = UpdateNow },
            poiLock ?? new StubPoiDeactivationLock(),
            photoInspector,
            photoStorage);

    private static PoiPhotoFile NewPhoto() => new(new MemoryStream([1, 2, 3]), 3, "photo.png", "image/png");

    private static UpdatePoiCommand CommandFrom(
        PoiMasterData data,
        long poiId,
        DateTimeOffset expectedUpdatedAtUtc) =>
        new(
            data.Name,
            data.CategoryId,
            data.Latitude,
            data.Longitude,
            data.Address,
            data.Description,
            data.IndoorOutdoor,
            data.AverageVisitDurationMinutes,
            data.HasShelter,
            data.OpeningHours
                .Select(hour => new CreatePoiOpeningHourInput(
                    hour.DayOfWeek,
                    hour.OpenTime,
                    hour.CloseTime,
                    hour.IsClosed))
                .ToArray(),
            data.TagIds.ToArray(),
            expectedUpdatedAtUtc)
        {
            PoiId = poiId,
        };

    private static async Task AssertNothingWrittenAsync(
        TestDbContext db,
        long poiId,
        string expectedName,
        int expectedHours = 0,
        int expectedTags = 0)
    {
        (await db.AuditLogs.AsNoTracking().CountAsync()).Should().Be(0);
        var poi = await db.PointsOfInterest.AsNoTracking().SingleAsync(p => p.Id == poiId);
        poi.Name.Should().Be(expectedName);
        poi.UpdatedAtUtc.Should().Be(Now);
        (await db.PoiOpeningHours.AsNoTracking().CountAsync(h => h.PointOfInterestId == poiId))
            .Should().Be(expectedHours);
        (await db.PoiTags.AsNoTracking().CountAsync(m => m.PointOfInterestId == poiId))
            .Should().Be(expectedTags);
    }

    private sealed class StubPoiDeactivationLock : IPoiDeactivationLock
    {
        public List<long> AcquiredPoiIds { get; } = [];

        public Task AcquireAsync(long poiId, CancellationToken cancellationToken)
        {
            AcquiredPoiIds.Add(poiId);
            return Task.CompletedTask;
        }
    }

    private sealed class AcceptingPoiImageInspector : ITourMediaImageInspector
    {
        public Task<TourMediaImageInspectionResult> InspectAsync(
            TourMediaImageSource source,
            CancellationToken cancellationToken) =>
            Task.FromResult(TourMediaImageInspectionResult.Accepted(new(
                [1, 2, 3], "image/png", ".png", 1, 1,
                "A7D4B398C2B7B56F18AB501ED864E3B40D6C0F5B12A812CE1FC1ACBDBB9B67D0")));
    }

    private sealed class RejectingPoiImageInspector : ITourMediaImageInspector
    {
        public Task<TourMediaImageInspectionResult> InspectAsync(
            TourMediaImageSource source,
            CancellationToken cancellationToken) =>
            Task.FromResult(TourMediaImageInspectionResult.Rejected(
                TourMediaImageRejectionReason.UnsupportedFormat, "media.unsupported_format"));
    }

    private sealed class RecordingPoiPhotoStorage : IPoiPhotoStorage
    {
        public List<string> UploadPublicIds { get; } = [];
        public List<string> DeletePublicIds { get; } = [];
        public bool ReturnNullOnUpload { get; init; }

        public Task<Uri?> UploadAsync(string publicId, InspectedTourMediaImage image, CancellationToken cancellationToken)
        {
            UploadPublicIds.Add(publicId);
            return Task.FromResult<Uri?>(ReturnNullOnUpload ? null : new Uri("https://example.com/new.png"));
        }

        public Task DeleteAsync(string publicId, CancellationToken cancellationToken)
        {
            DeletePublicIds.Add(publicId);
            return Task.CompletedTask;
        }
    }
}