using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Contact;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Detail;
using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.Features.PointsOfInterest.PoiUpdateTestSeeds;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Contact;

public class UpdatePoiContactTests
{
    private static readonly DateTimeOffset UpdateNow = Now.AddHours(2);

    [Theory]
    [InlineData("https://www.google.com/maps?cid=123", true)]
    [InlineData("https://maps.app.goo.gl/abc123", true)]
    [InlineData("https://www.google.com/maps/place/Non+Nuoc/@16,108,17z", true)]
    [InlineData("https://google.com.evil.test/maps/place/x", false)]
    [InlineData("https://google.com/url?q=https://evil.test", false)]
    [InlineData("https://user@www.google.com/maps?cid=1", false)]
    [InlineData("https://www.google.com/maps/../url", false)]
    [InlineData("javascript:alert(1)", false)]
    public void GoogleMaps_ValidatesLinks(string url, bool accepted)
    {
        var command = new UpdatePoiContactCommand(null, null, Now, new(url, "ChIJ_test-1")) { PoiId = 1 };
        new UpdatePoiContactCommandValidator().Validate(command).IsValid.Should().Be(accepted);
    }

    [Fact]
    public async Task GoogleMaps_UsesSourceWithoutChangingPlanningAndHonoursOverrides()
    {
        await using var db = TestDbContext.Create(Guid.NewGuid().ToString());
        var actor = await SeedUser(db, UserRole.Administrator);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "Museum", category.Id);
        const string cid = "https://www.google.com/maps?cid=18446744073709551614";
        const string custom = "https://maps.app.goo.gl/Test123";
        poi.ConfigurePlanningMetadata(50000, cid, Now);
        await db.SaveChangesAsync(default);
        var read = new GetPoiDetailQueryHandler(db, new FakeDateTimeProvider { UtcNow = UpdateNow },
            NullLogger<GetPoiDetailQueryHandler>.Instance);
        async Task<PoiDetailDto> Public() => (await read.Handle(new GetPoiDetailQuery(poi.Id), default)).Value;
        (await Public()).GoogleMapsUrl.Should().Be(cid);
        var handler = CreateHandler(db, actor.Id);
        var command = new UpdatePoiContactCommand(null, null, poi.UpdatedAtUtc, new(custom, "ChIJ_demo")) { PoiId = poi.Id };
        var saved = await handler.Handle(command, default);
        db.TransactionExecutionCount.Should().Be(1);
        saved.Value.SuggestedGoogleMapsUrl.Should().Be(cid);
        (await Public()).GoogleMapsUrl.Should().Be(custom);
        (await Public()).GooglePlaceId.Should().Be("ChIJ_demo");
        (await db.AuditLogs.SingleAsync()).AfterData.Should().Contain("googleMapsUrl");
        (await handler.Handle(command, default)).IsFailure.Should().BeTrue();
        var oldClient = new UpdatePoiContactCommand("02363882266", null, saved.Value.UpdatedAtUtc) { PoiId = poi.Id };
        await handler.Handle(oldClient, default);
        (await Public()).GoogleMapsUrl.Should().Be(custom);
        await handler.Handle(oldClient with { GoogleMaps = new(null, "ChIJ_only") }, default);
        (await Public()).GoogleMapsUrl.Should().BeNull();
        await handler.Handle(oldClient with { GoogleMaps = new(null, null) }, default);
        (await Public()).GoogleMapsUrl.Should().Be(cid);
        poi.SourceUrl.Should().Be(cid);
        poi.VerifiedAtUtc.Should().Be(Now);
    }

    [Theory]
    [InlineData("0236 3822 456", "0236 3822 456")]
    [InlineData("  +84  236 3822 456 ", "+84 236 3822 456")]
    [InlineData("(0236) 382-2456", "(0236) 382-2456")]
    [InlineData("1900.1234", "1900.1234")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizePhoneNumber_KeepsReadableFormatting(string? input, string? expected) =>
        PointOfInterest.NormalizePhoneNumber(input).Should().Be(expected);

    [Theory]
    [InlineData("12345")]
    [InlineData("0236 3822 456 ext 1")]
    [InlineData("84+236 3822 456")]
    [InlineData("1234567890123456")]
    public void NormalizePhoneNumber_RejectsInvalidNumbers(string input) =>
        FluentActions.Invoking(() => PointOfInterest.NormalizePhoneNumber(input)).Should().Throw<ArgumentException>();

    [Theory]
    [InlineData("madamelan.vn")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com")]
    [InlineData("https://user:pass@example.com")]
    public void NormalizeWebsiteUrl_RejectsNonHttpUrls(string input) =>
        FluentActions.Invoking(() => PointOfInterest.NormalizeWebsiteUrl(input)).Should().Throw<ArgumentException>();

    [Fact]
    public void Validator_ReportsBothInvalidFields()
    {
        var result = new UpdatePoiContactCommandValidator().Validate(
            new UpdatePoiContactCommand("abc", "madamelan.vn", Now) { PoiId = 1 });

        result.Errors.Select(error => error.PropertyName).Should().BeEquivalentTo(
            nameof(UpdatePoiContactCommand.PhoneNumber), nameof(UpdatePoiContactCommand.WebsiteUrl));
    }

    [Fact]
    public void Validator_RequiresTheExpectedVersion()
    {
        var result = new UpdatePoiContactCommandValidator().Validate(
            new UpdatePoiContactCommand(null, null, null) { PoiId = 1 });

        result.Errors.Should().ContainSingle(error =>
            error.PropertyName == nameof(UpdatePoiContactCommand.ExpectedUpdatedAtUtc));
    }

    [Fact]
    public async Task Handle_SavesContactAuditsAndShowsItOnThePublicDetail()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Food & Drink");
        var poi = await SeedPoi(db, "Nhà hàng Madame Lân", category.Id);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(
            new UpdatePoiContactCommand(" 0236  3616 226 ", "https://madamelan.vn/", poi.UpdatedAtUtc) { PoiId = poi.Id },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.PhoneNumber.Should().Be("0236 3616 226");
        result.Value.WebsiteUrl.Should().Be("https://madamelan.vn/");
        result.Value.UpdatedAtUtc.Should().Be(UpdateNow);

        await using var verify = TestDbContext.Create(dbName);
        var audit = await verify.AuditLogs.SingleAsync();
        using var after = JsonDocument.Parse(audit.AfterData!);
        after.RootElement.GetProperty("changedFields").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("phoneNumber", "websiteUrl");
        after.RootElement.GetProperty("changes").GetProperty("phoneNumber").GetString().Should().Be("0236 3616 226");

        var detail = await new GetPoiDetailQueryHandler(
            verify, new FakeDateTimeProvider { UtcNow = UpdateNow }, NullLogger<GetPoiDetailQueryHandler>.Instance)
            .Handle(new GetPoiDetailQuery(poi.Id), CancellationToken.None);
        detail.Value.PhoneNumber.Should().Be("0236 3616 226");
        detail.Value.WebsiteUrl.Should().Be("https://madamelan.vn/");
    }

    [Fact]
    public async Task Handle_BlankValuesClearTheContact()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Administrator);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "Da Nang Museum", category.Id);
        poi.UpdateContact("0236 3886 236", "https://baotangdanang.vn/", Now.AddHours(1));
        await db.SaveChangesAsync(default);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(
            new UpdatePoiContactCommand("  ", null, poi.UpdatedAtUtc) { PoiId = poi.Id },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.PhoneNumber.Should().BeNull();
        result.Value.WebsiteUrl.Should().BeNull();
    }

    [Fact]
    public async Task Handle_UnchangedContactWritesNoAuditAndKeepsTheVersion()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "Da Nang Museum", category.Id);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(
            new UpdatePoiContactCommand(null, "", poi.UpdatedAtUtc) { PoiId = poi.Id },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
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
            new UpdatePoiContactCommand("0236 3886 236", null, poi.UpdatedAtUtc.AddMinutes(-1)) { PoiId = poi.Id },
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
            new UpdatePoiContactCommand("0236 3886 236", null, poi.UpdatedAtUtc) { PoiId = poi.Id },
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
            new UpdatePoiContactCommand("0236 3886 236", null, poi.UpdatedAtUtc) { PoiId = poi.Id },
            CancellationToken.None);

        result.ErrorCode.Should().Be(ManagedPoiErrors.AccessRequired);
    }

    private static UpdatePoiContactCommandHandler CreateHandler(TestDbContext db, long? actorId) =>
        new(db, new FakeCurrentUserService { UserId = actorId }, new FakeDateTimeProvider { UtcNow = UpdateNow },
            new TestLock(db));

    private sealed class TestLock(TestDbContext db) : IPoiDeactivationLock
    {
        public Task AcquireAsync(long poiId, CancellationToken cancellationToken)
        {
            db.IsExecutingSerializableTransaction.Should().BeTrue();
            return Task.CompletedTask;
        }
    }
}