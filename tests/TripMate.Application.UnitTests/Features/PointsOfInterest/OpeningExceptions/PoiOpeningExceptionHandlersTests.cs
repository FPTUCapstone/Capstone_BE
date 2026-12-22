using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Application.Features.PointsOfInterest.OpeningExceptions;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.Features.PointsOfInterest.PoiUpdateTestSeeds;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.OpeningExceptions;

/// <summary>UC-52 batch D (B2, B3): Staff keeps the special days of a place.</summary>
public sealed class PoiOpeningExceptionHandlersTests
{
    // PoiUpdateTestSeeds.Now is 28/11/2026 17:00 in Vietnam.
    private static readonly DateOnly Today = new(2026, 11, 28);
    private static readonly DateOnly Tet = new(2027, 2, 6);

    [Fact]
    public async Task Upsert_AddsAClosedDay_AuditsIt_AndListsIt()
    {
        var (db, actor, poiId) = await SeedAsync();

        var result = await Handler(db, actor).Handle(
            new UpsertPoiOpeningExceptionCommand(true, null, null, "  Tết Nguyên đán ") { PoiId = poiId, Date = Tet },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().Equal(new PoiOpeningExceptionDto(Tet, true, null, null, "Tết Nguyên đán"));
        var audit = await db.AuditLogs.SingleAsync();
        audit.AfterData.Should().Contain(PoiOpeningExceptionHandlers.Field);
    }

    [Fact]
    public async Task Upsert_ReplacesTheDay()
    {
        var (db, actor, poiId) = await SeedAsync();
        var handler = Handler(db, actor);
        await handler.Handle(
            new UpsertPoiOpeningExceptionCommand(true, null, null, null) { PoiId = poiId, Date = Tet },
            CancellationToken.None);

        var result = await handler.Handle(
            new UpsertPoiOpeningExceptionCommand(false, new TimeOnly(9, 0), new TimeOnly(12, 0), null)
            {
                PoiId = poiId,
                Date = Tet,
            },
            CancellationToken.None);

        result.Value.Items.Should().Equal(new PoiOpeningExceptionDto(Tet, false, new TimeOnly(9, 0), new TimeOnly(12, 0), null));
        (await db.PoiOpeningExceptions.CountAsync()).Should().Be(1);
        (await db.AuditLogs.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Upsert_SameValues_WritesNoAudit()
    {
        var (db, actor, poiId) = await SeedAsync();
        var handler = Handler(db, actor);
        var command = new UpsertPoiOpeningExceptionCommand(true, null, null, null) { PoiId = poiId, Date = Tet };
        await handler.Handle(command, CancellationToken.None);

        await handler.Handle(command, CancellationToken.None);

        (await db.AuditLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Delete_RemovesTheDay_AndAuditsIt()
    {
        var (db, actor, poiId) = await SeedAsync();
        var handler = Handler(db, actor);
        await handler.Handle(
            new UpsertPoiOpeningExceptionCommand(true, null, null, null) { PoiId = poiId, Date = Tet },
            CancellationToken.None);

        var result = await handler.Handle(new DeletePoiOpeningExceptionCommand(poiId, Tet), CancellationToken.None);

        result.Value.Items.Should().BeEmpty();
        (await db.PoiOpeningExceptions.CountAsync()).Should().Be(0);
        (await db.AuditLogs.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task List_ShowsOnlyTodayAndLater()
    {
        var (db, actor, poiId) = await SeedAsync();
        var handler = Handler(db, actor);
        await handler.Handle(
            new UpsertPoiOpeningExceptionCommand(true, null, null, null) { PoiId = poiId, Date = Today },
            CancellationToken.None);
        await handler.Handle(
            new UpsertPoiOpeningExceptionCommand(true, null, null, null) { PoiId = poiId, Date = Tet },
            CancellationToken.None);
        handler = Handler(db, actor, Now.AddDays(1));

        var result = await handler.Handle(new ListPoiOpeningExceptionsQuery(poiId), CancellationToken.None);

        result.Value.Items.Select(item => item.Date).Should().Equal(Tet);
    }

    [Fact]
    public async Task PastDay_IsRejected()
    {
        var (db, actor, poiId) = await SeedAsync();

        var result = await Handler(db, actor).Handle(
            new UpsertPoiOpeningExceptionCommand(true, null, null, null) { PoiId = poiId, Date = Today.AddDays(-1) },
            CancellationToken.None);

        result.ErrorCode.Should().Be(PoiErrorCodes.InvalidOpeningException);
        (await db.PoiOpeningExceptions.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task UnknownPlace_IsNotFound_AndTravelerIsRefused()
    {
        var (db, actor, _) = await SeedAsync();
        var traveler = await SeedUser(db, UserRole.Traveler);

        (await Handler(db, actor).Handle(new ListPoiOpeningExceptionsQuery(999), CancellationToken.None))
            .ErrorCode.Should().Be(PoiErrorCodes.NotFound);
        (await Handler(db, traveler.Id).Handle(new ListPoiOpeningExceptionsQuery(999), CancellationToken.None))
            .ErrorCode.Should().Be(ManagedPoiErrors.AccessRequired);
    }

    [Fact]
    public async Task InactivePlace_IsRefused()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "Old museum", category.Id, status: PointOfInterestStatus.Inactive);

        var result = await Handler(db, actor.Id).Handle(
            new UpsertPoiOpeningExceptionCommand(true, null, null, null) { PoiId = poi.Id, Date = Tet },
            CancellationToken.None);

        result.ErrorCode.Should().Be(PoiErrorCodes.Inactive);
    }

    [Theory]
    [InlineData(true, 9, 12)]
    [InlineData(false, null, null)]
    [InlineData(false, 12, 9)]
    public void Validator_RejectsHoursThatDoNotMatchTheDay(bool isClosed, int? open, int? close)
    {
        var command = new UpsertPoiOpeningExceptionCommand(
            isClosed,
            open is null ? null : new TimeOnly(open.Value, 0),
            close is null ? null : new TimeOnly(close.Value, 0),
            null);

        new UpsertPoiOpeningExceptionCommandValidator().Validate(command).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validator_RejectsALongNote() =>
        new UpsertPoiOpeningExceptionCommandValidator()
            .Validate(new UpsertPoiOpeningExceptionCommand(true, null, null, new string('x', 201)))
            .IsValid.Should().BeFalse();

    private static async Task<(TestDbContext Db, long Actor, long PoiId)> SeedAsync()
    {
        var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "Bảo tàng Điêu khắc Chăm", category.Id);
        return (db, actor.Id, poi.Id);
    }

    private static PoiOpeningExceptionHandlers Handler(TestDbContext db, long actorId, DateTimeOffset? now = null) =>
        new(
            db,
            new FakeCurrentUserService { UserId = actorId },
            new FakeDateTimeProvider { UtcNow = now ?? Now });
}