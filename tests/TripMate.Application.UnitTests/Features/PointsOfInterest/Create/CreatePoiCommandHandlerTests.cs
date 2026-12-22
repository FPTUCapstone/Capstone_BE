using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Create;

public class CreatePoiCommandHandlerTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 9, 8, 2, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Handle_WithValidMinimalCommand_CreatesActivePoiWithDefaults()
    {
        await using var dbContext = TestDbContext.Create();
        var (staff, category) = await SeedStaffAndCategory(dbContext);
        var handler = CreateHandler(dbContext, staff.Id);

        var result = await handler.Handle(ValidCommand(category.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().BePositive();
        result.Value.Name.Should().Be("Da Lat Flower Park");
        result.Value.Latitude.Should().Be(11.941755m);
        result.Value.Longitude.Should().Be(108.438278m);
        result.Value.Status.Should().Be(PointOfInterestStatus.Active);
        result.Value.IndoorOutdoor.Should().Be(IndoorOutdoorType.Outdoor);
        result.Value.AverageVisitDurationMinutes.Should()
            .Be(PointOfInterest.DefaultAverageVisitDurationMinutes);
        result.Value.HasShelter.Should().BeFalse();
        result.Value.ScenicScore.Should().BeNull();
        result.Value.PhotoRating.Should().BeNull();
        dbContext.TransactionExecutionCount.Should().Be(1);
        (await dbContext.PointsOfInterest.SingleAsync()).Id.Should().Be(result.Value.Id);
    }

    [Theory]
    [InlineData(UserRole.Traveler, AccountStatus.Active)]
    [InlineData(UserRole.TourOperator, AccountStatus.Active)]
    [InlineData(UserRole.Administrator, AccountStatus.Active)]
    [InlineData(UserRole.Staff, AccountStatus.Inactive)]
    public async Task Handle_WithoutActiveStaff_ReturnsForbiddenAndDoesNotWrite(
        UserRole role,
        AccountStatus status)
    {
        await using var dbContext = TestDbContext.Create();
        var user = await SeedUser(dbContext, role, status);
        var category = await SeedCategory(dbContext);
        var handler = CreateHandler(dbContext, user.Id);

        var result = await handler.Handle(ValidCommand(category.Id), CancellationToken.None);

        result.ErrorCode.Should().Be(PoiErrorCodes.AdminAccessRequired);
        (await dbContext.PointsOfInterest.CountAsync()).Should().Be(0);
        (await dbContext.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_WithMissingCategory_ReturnsReferenceNotFoundAndDoesNotWrite()
    {
        await using var dbContext = TestDbContext.Create();
        var staff = await SeedUser(
            dbContext,
            UserRole.Staff,
            AccountStatus.Active);
        var handler = CreateHandler(dbContext, staff.Id);

        var result = await handler.Handle(ValidCommand(999), CancellationToken.None);

        result.ErrorCode.Should().Be(PoiErrorCodes.ReferenceNotFound);
        (await dbContext.PointsOfInterest.CountAsync()).Should().Be(0);
        (await dbContext.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_WithMissingTag_ReturnsReferenceNotFoundAndDoesNotWrite()
    {
        await using var dbContext = TestDbContext.Create();
        var (staff, category) = await SeedStaffAndCategory(dbContext);
        var existingTag = Tag.Create("Garden");
        dbContext.Tags.Add(existingTag);
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext, staff.Id);
        var command = ValidCommand(category.Id) with { TagIds = [existingTag.Id, 999] };

        var result = await handler.Handle(command, CancellationToken.None);

        result.ErrorCode.Should().Be(PoiErrorCodes.ReferenceNotFound);
        (await dbContext.PointsOfInterest.CountAsync()).Should().Be(0);
        (await dbContext.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_WithPossibleDuplicate_ReturnsConflictMetadataAndDoesNotWrite()
    {
        await using var dbContext = TestDbContext.Create();
        var (staff, category) = await SeedStaffAndCategory(dbContext);
        var existing = PointOfInterest.Create(
            category,
            "Da Lat Flower Park",
            11.9417554m,
            108.4382784m,
            staff.Id,
            Now);
        dbContext.PointsOfInterest.Add(existing);
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext, staff.Id);
        var command = ValidCommand(category.Id) with
        {
            Name = "  da lat flower park  ",
            Latitude = 11.94175549m,
            Longitude = 108.43827849m,
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.ErrorCode.Should().Be(PoiErrorCodes.PossibleDuplicate);
        result.ErrorMetadata["existingPoiId"].Should().Be(existing.Id);
        (await dbContext.PointsOfInterest.CountAsync()).Should().Be(1);
        (await dbContext.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_WithConfirmedDuplicate_CreatesAnotherPoi()
    {
        await using var dbContext = TestDbContext.Create();
        var (staff, category) = await SeedStaffAndCategory(dbContext);
        dbContext.PointsOfInterest.Add(PointOfInterest.Create(
            category,
            "Da Lat Flower Park",
            11.941755m,
            108.438278m,
            staff.Id,
            Now));
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext, staff.Id);
        var command = ValidCommand(category.Id) with { ConfirmDuplicate = true };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await dbContext.PointsOfInterest.CountAsync()).Should().Be(2);
        (await dbContext.AuditLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_WithChildren_PersistsOpeningHoursAndTags()
    {
        await using var dbContext = TestDbContext.Create();
        var (staff, category) = await SeedStaffAndCategory(dbContext);
        var tags = new[] { Tag.Create("Garden"), Tag.Create("Family") };
        dbContext.Tags.AddRange(tags);
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext, staff.Id);
        var command = ValidCommand(category.Id) with
        {
            OpeningHours =
            [
                new CreatePoiOpeningHourInput(
                    0,
                    OpenTime: null,
                    CloseTime: null,
                    IsClosed: true),
                new CreatePoiOpeningHourInput(
                    1,
                    new TimeOnly(8, 0),
                    new TimeOnly(17, 0),
                    IsClosed: false),
            ],
            TagIds = tags.Select(tag => tag.Id).ToArray(),
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.OpeningHours.Should().HaveCount(2);
        result.Value.TagIds.Should().BeEquivalentTo(tags.Select(tag => tag.Id));
        (await dbContext.PoiOpeningHours.CountAsync()).Should().Be(2);
        (await dbContext.PoiTags.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Handle_WithValidCommand_RecordsCreatorTimestampsAndAuditAggregateJson()
    {
        await using var dbContext = TestDbContext.Create();
        var (staff, category) = await SeedStaffAndCategory(dbContext);
        var handler = CreateHandler(dbContext, staff.Id);

        var result = await handler.Handle(ValidCommand(category.Id), CancellationToken.None);

        result.Value.CreatedById.Should().Be(staff.Id);
        result.Value.CreatedAtUtc.Should().Be(Now);
        result.Value.UpdatedAtUtc.Should().Be(Now);

        var audit = await dbContext.AuditLogs.SingleAsync();
        audit.ActorUserId.Should().Be(staff.Id);
        audit.ActionType.Should().Be(AuditActionTypes.PoiCreate);
        audit.AffectedEntity.Should().Be(AuditEntityTypes.PointOfInterest);
        audit.AffectedEntityId.Should().Be(result.Value.Id);
        audit.BeforeData.Should().BeNull();
        audit.IpAddress.Should().BeNull();
        audit.CreatedAtUtc.Should().Be(Now);

        using var afterData = JsonDocument.Parse(audit.AfterData!);
        afterData.RootElement.GetProperty("id").GetInt64().Should().Be(result.Value.Id);
        afterData.RootElement.GetProperty("name").GetString().Should().Be(result.Value.Name);
        afterData.RootElement.GetProperty("openingHours").GetArrayLength().Should().Be(0);
        afterData.RootElement.GetProperty("tagIds").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Handle_WhenCreatedAggregateLosesCreator_ThrowsSystemFailure()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var dbContext = new CreatorClearingTestDbContext(options);
        var (staff, category) = await SeedStaffAndCategory(dbContext);
        dbContext.ClearCreatorAfterNextSave = true;
        var handler = CreateHandler(dbContext, staff.Id);

        Func<Task> action = async () =>
            await handler.Handle(ValidCommand(category.Id), CancellationToken.None);

        await action.Should()
            .ThrowAsync<InvalidOperationException>()
            .WithMessage("*creator*");
    }

    [Fact]
    public async Task Handle_WhenNonCommercialPoiHasZeroCostAndNoSourceUrl_CreatesPoiSuccessfully()
    {
        await using var dbContext = TestDbContext.Create();
        var staff = await SeedUser(dbContext, UserRole.Staff, AccountStatus.Active);
        var category = PoiCategory.Create("Natural attraction", null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext, staff.Id);

        var command = ValidCommand(category.Id) with
        {
            EstimatedVisitCost = 0m,
            CommercialSourceUrl = null,
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.EstimatedVisitCost.Should().BeNull();
        result.Value.CommercialSourceUrl.Should().BeNull();
    }

    [Fact]
    public async Task Handle_WhenNonCommercialPoiHasWhitespaceSourceUrl_TreatsAsOmittedAndCreatesPoi()
    {
        await using var dbContext = TestDbContext.Create();
        var staff = await SeedUser(dbContext, UserRole.Staff, AccountStatus.Active);
        var category = await SeedCategory(dbContext);
        var handler = CreateHandler(dbContext, staff.Id);

        var command = ValidCommand(category.Id) with
        {
            EstimatedVisitCost = null,
            CommercialSourceUrl = "   ",
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.CommercialSourceUrl.Should().BeNull();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(50000)]
    public async Task Handle_WhenNonCommercialPoiHasNonZeroCost_ReturnsInvalidCommercialMetadata(decimal cost)
    {
        await using var dbContext = TestDbContext.Create();
        var staff = await SeedUser(dbContext, UserRole.Staff, AccountStatus.Active);
        var category = await SeedCategory(dbContext);
        var handler = CreateHandler(dbContext, staff.Id);

        var command = ValidCommand(category.Id) with
        {
            EstimatedVisitCost = cost,
            CommercialSourceUrl = null,
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(PoiErrorCodes.InvalidCommercialMetadata);
    }

    [Theory]
    [InlineData("VehicleRental")]
    [InlineData("Thuê phương tiện")]
    public async Task Handle_WhenCommercialVehicleAliasHasValidCostAndSourceUrl_CreatesPoi(string categoryName)
    {
        await using var dbContext = TestDbContext.Create();
        var staff = await SeedUser(dbContext, UserRole.Staff, AccountStatus.Active);
        var category = PoiCategory.Create(categoryName, null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext, staff.Id);

        var command = ValidCommand(category.Id) with
        {
            EstimatedVisitCost = 150000m,
            CommercialSourceUrl = "  https://example.com/rentals  ",
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.EstimatedVisitCost.Should().Be(150000m);
        result.Value.CommercialSourceUrl.Should().Be("https://example.com/rentals");
    }

    [Theory]
    [InlineData(null, OpeningHoursStatus.Verified)]
    [InlineData(OpeningHoursStatus.Estimated, OpeningHoursStatus.Estimated)]
    public async Task Handle_StoresTheOpeningHoursStatus_VerifiedByDefault(
        OpeningHoursStatus? requested,
        OpeningHoursStatus expected)
    {
        await using var dbContext = TestDbContext.Create();
        var (staff, category) = await SeedStaffAndCategory(dbContext);

        var result = await CreateHandler(dbContext, staff.Id).Handle(
            ValidCommand(category.Id) with { OpeningHoursStatus = requested },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.OpeningHoursStatus.Should().Be(expected);
        (await dbContext.PointsOfInterest.SingleAsync()).OpeningHoursStatus.Should().Be(expected);
    }

    [Fact]
    public async Task Handle_StoresTheLunchBreaks_AndReturnsThem()
    {
        await using var dbContext = TestDbContext.Create();
        var (staff, category) = await SeedStaffAndCategory(dbContext);
        var command = ValidCommand(category.Id) with
        {
            OpeningHours = [new CreatePoiOpeningHourInput(2, new TimeOnly(7, 30), new TimeOnly(17, 0), false)],
            OpeningBreaks = [new PoiOpeningBreakInput(2, new TimeOnly(11, 30), new TimeOnly(13, 30))],
        };

        var result = await CreateHandler(dbContext, staff.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.OpeningBreaks.Should().Equal(new PoiOpeningBreakDto(2, new TimeOnly(11, 30), new TimeOnly(13, 30)));
        (await dbContext.PoiOpeningBreaks.SingleAsync()).BreakEnd.Should().Be(new TimeOnly(13, 30));
    }

    [Fact]
    public void Validator_RejectsABreakOutsideTheHours()
    {
        var command = ValidCommand(1) with
        {
            OpeningHours = [new CreatePoiOpeningHourInput(2, new TimeOnly(7, 30), new TimeOnly(11, 0), false)],
            OpeningBreaks = [new PoiOpeningBreakInput(2, new TimeOnly(11, 30), new TimeOnly(13, 30))],
        };

        new CreatePoiCommandValidator().Validate(command).Errors
            .Should().Contain(error => error.ErrorMessage == PoiOpeningBreakInput.InvalidMessage);
    }

    private static CreatePoiCommandHandler CreateHandler(
        TestDbContext dbContext,
        long? currentUserId) =>
        new(
            dbContext,
            new FakeCurrentUserService
            {
                UserId = currentUserId,
                Role = UserRole.Staff.ToString(),
            },
            new FakeDateTimeProvider { UtcNow = Now });

    private static CreatePoiCommand ValidCommand(int categoryId) =>
        new(
            Name: "  Da Lat Flower Park  ",
            CategoryId: categoryId,
            Latitude: 11.9417554m,
            Longitude: 108.4382784m);

    private static async Task<(User Staff, PoiCategory Category)>
        SeedStaffAndCategory(TestDbContext dbContext)
    {
        var staff = await SeedUser(
            dbContext,
            UserRole.Staff,
            AccountStatus.Active);
        var category = await SeedCategory(dbContext);
        return (staff, category);
    }

    private static async Task<User> SeedUser(
        TestDbContext dbContext,
        UserRole role,
        AccountStatus status)
    {
        var user = new User
        {
            Email = $"{Guid.NewGuid():N}@example.com",
            FullName = "Test User",
            Role = role,
            Status = status,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        };

        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();
        return user;
    }

    private static async Task<PoiCategory> SeedCategory(TestDbContext dbContext)
    {
        var category = PoiCategory.Create("Attraction", null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();
        return category;
    }

    private sealed class CreatorClearingTestDbContext(DbContextOptions<TestDbContext> options)
        : TestDbContext(options)
    {
        public bool ClearCreatorAfterNextSave { get; set; }

        public override async Task<int> SaveChangesAsync(
            CancellationToken cancellationToken = default)
        {
            var result = await base.SaveChangesAsync(cancellationToken);
            if (!ClearCreatorAfterNextSave)
            {
                return result;
            }

            ClearCreatorAfterNextSave = false;
            var createdPoi = ChangeTracker.Entries<PointOfInterest>()
                .Single(entry => entry.Entity.Id > 0);
            createdPoi.Property(nameof(PointOfInterest.CreatedById)).CurrentValue = null;
            return result;
        }
    }
}