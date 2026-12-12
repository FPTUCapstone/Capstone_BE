using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Detail;
using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Application.Features.PointsOfInterest.VisitTips;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.Features.PointsOfInterest.PoiUpdateTestSeeds;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.VisitTips;

public class UpdatePoiVisitTipsTests
{
    private static readonly DateTimeOffset UpdateNow = Now.AddHours(2);

    [Theory]
    [InlineData("  Nên đi buổi tối.  ", "Nên đi buổi tối.")]
    [InlineData("Dòng 1\r\n\r\n\r\n  Dòng 2  \r\n", "Dòng 1\n\nDòng 2")]
    [InlineData("\n\nDòng 1\rDòng 2", "Dòng 1\nDòng 2")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void NormalizeVisitTips_KeepsLineBreaksAndTrims(string? input, string? expected) =>
        PointOfInterest.NormalizeVisitTips(input).Should().Be(expected);

    [Fact]
    public void NormalizeVisitTips_RejectsControlCharacters() =>
        FluentActions.Invoking(() => PointOfInterest.NormalizeVisitTips("Mẹo\u0007"))
            .Should().Throw<ArgumentException>();

    [Fact]
    public void NormalizeVisitTips_RejectsTooLongText() =>
        FluentActions.Invoking(() => PointOfInterest.NormalizeVisitTips(new string('a', PointOfInterest.VisitTipsMaxLength + 1)))
            .Should().Throw<ArgumentException>();

    [Fact]
    public void Validator_RejectsTooLongTextAndMissingVersion()
    {
        var result = new UpdatePoiVisitTipsCommandValidator().Validate(
            new UpdatePoiVisitTipsCommand(new string('a', PointOfInterest.VisitTipsMaxLength + 1), null) { PoiId = 1 });

        result.Errors.Select(error => error.PropertyName).Should().BeEquivalentTo(
            nameof(UpdatePoiVisitTipsCommand.VisitTips), nameof(UpdatePoiVisitTipsCommand.ExpectedUpdatedAtUtc));
    }

    [Fact]
    public async Task Handle_SavesTipsAuditsAndShowsThemOnThePublicDetail()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Culture");
        var poi = await SeedPoi(db, "Cầu Rồng (Dragon Bridge)", category.Id);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(
            new UpdatePoiVisitTipsCommand("Xem cầu phun lửa lúc 21:00 tối thứ Bảy, Chủ nhật.\r\n", poi.UpdatedAtUtc) { PoiId = poi.Id },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.VisitTips.Should().Be("Xem cầu phun lửa lúc 21:00 tối thứ Bảy, Chủ nhật.");
        result.Value.UpdatedAtUtc.Should().Be(UpdateNow);

        await using var verify = TestDbContext.Create(dbName);
        var audit = await verify.AuditLogs.SingleAsync();
        using var after = JsonDocument.Parse(audit.AfterData!);
        after.RootElement.GetProperty("changedFields").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("visitTips");

        var detail = await new GetPoiDetailQueryHandler(
            verify, new FakeDateTimeProvider { UtcNow = UpdateNow }, NullLogger<GetPoiDetailQueryHandler>.Instance)
            .Handle(new GetPoiDetailQuery(poi.Id), CancellationToken.None);
        detail.Value.VisitTips.Should().Be("Xem cầu phun lửa lúc 21:00 tối thứ Bảy, Chủ nhật.");
    }

    [Fact]
    public async Task Handle_UnchangedTipsWriteNoAuditAndKeepTheVersion()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Administrator);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "Da Nang Museum", category.Id);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(
            new UpdatePoiVisitTipsCommand("  ", poi.UpdatedAtUtc) { PoiId = poi.Id },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.VisitTips.Should().BeNull();
        result.Value.UpdatedAtUtc.Should().Be(poi.UpdatedAtUtc);
        await using var verify = TestDbContext.Create(dbName);
        (await verify.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_StaleVersionIsRejected()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "Da Nang Museum", category.Id);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(
            new UpdatePoiVisitTipsCommand("Mẹo", poi.UpdatedAtUtc.AddMinutes(-1)) { PoiId = poi.Id },
            CancellationToken.None);

        result.ErrorCode.Should().Be(PoiErrorCodes.StaleVersion);
    }

    [Fact]
    public async Task Handle_InactivePoiIsRejected()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "Closed Museum", category.Id, status: PointOfInterestStatus.Inactive);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(
            new UpdatePoiVisitTipsCommand("Mẹo", poi.UpdatedAtUtc) { PoiId = poi.Id },
            CancellationToken.None);

        result.ErrorCode.Should().Be(PoiErrorCodes.Inactive);
    }

    [Theory]
    [InlineData(UserRole.Traveler, AccountStatus.Active)]
    [InlineData(UserRole.Staff, AccountStatus.Locked)]
    public async Task Handle_RequiresAnActiveStaffOrAdministrator(UserRole role, AccountStatus status)
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, role, status);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "Da Nang Museum", category.Id);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(
            new UpdatePoiVisitTipsCommand("Mẹo", poi.UpdatedAtUtc) { PoiId = poi.Id },
            CancellationToken.None);

        result.ErrorCode.Should().Be(ManagedPoiErrors.AccessRequired);
    }

    private static UpdatePoiVisitTipsCommandHandler CreateHandler(TestDbContext db, long? actorId) =>
        new(db, new FakeCurrentUserService { UserId = actorId }, new FakeDateTimeProvider { UtcNow = UpdateNow });
}
