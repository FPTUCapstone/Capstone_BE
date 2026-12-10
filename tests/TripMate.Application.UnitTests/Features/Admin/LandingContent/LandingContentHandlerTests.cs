using System.Text.Json;

using FluentAssertions;

using Moq;

using TripMate.Application.Common.Media;
using TripMate.Application.Features.Admin.LandingContent;
using TripMate.Application.Features.Admin.LandingContent.Common;
using TripMate.Application.Features.Public.LandingContent;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using Xunit;

namespace TripMate.Application.UnitTests.Features.Admin.LandingContent;

public sealed class LandingContentHandlerTests
{
    private readonly TestDbContext db = TestDbContext.Create();
    private readonly FakeCurrentUserService user = new() { UserId = 7, Role = nameof(UserRole.Staff) };
    private readonly FakeDateTimeProvider clock = new() { UtcNow = new DateTimeOffset(2026, 10, 23, 1, 0, 0, TimeSpan.Zero) };

    [Fact]
    public async Task SaveDraft_ThenPublish_CreatesImmutableNextSnapshotAndClearsDraft()
    {
        var published = LandingContentVersion.CreateDraft(Content("old"), 1, 1, clock.UtcNow.AddDays(-1))
            .PublishAsNextVersion(1, 1, clock.UtcNow.AddDays(-1));
        db.LandingContentVersions.Add(published);
        await db.SaveChangesAsync(CancellationToken.None);
        var handler = CreateHandler();

        var saved = await handler.Handle(new SaveLandingContentDraftCommand(1, Document("new").RootElement), CancellationToken.None);
        var result = await handler.Handle(new PublishLandingContentDraftCommand(1), CancellationToken.None);

        saved.IsSuccess.Should().BeTrue();
        result.IsSuccess.Should().BeTrue();
        result.Value.VersionNumber.Should().Be(2);
        result.Value.Content.GetProperty("hero").GetProperty("headline").GetString().Should().Be("new");
        db.LandingContentVersions.Count(x => !x.IsPublished).Should().Be(0);
        db.LandingContentVersions.Count(x => x.IsPublished).Should().Be(2);
        db.TransactionExecutionCount.Should().Be(2);
    }

    [Fact]
    public async Task SaveDraft_WhenBaseVersionIsStale_ReturnsConflictWithoutDraft()
    {
        db.LandingContentVersions.Add(LandingContentVersion.CreateDraft(Content("old"), 1, 1, clock.UtcNow)
            .PublishAsNextVersion(1, 2, clock.UtcNow));
        await db.SaveChangesAsync(CancellationToken.None);

        var result = await CreateHandler().Handle(new SaveLandingContentDraftCommand(1, Document("new").RootElement), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(LandingContentErrorCodes.StaleVersion);
        db.LandingContentVersions.Should().OnlyContain(x => x.IsPublished);
    }

    [Fact]
    public async Task SaveDraft_WhenContentHasAnIncompleteDestination_ReturnsValidationFailure()
    {
        db.LandingContentVersions.Add(LandingContentVersion.CreateDraft(Content("old"), 1, 1, clock.UtcNow)
            .PublishAsNextVersion(1, 1, clock.UtcNow));
        await db.SaveChangesAsync(CancellationToken.None);
        using var invalid = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            hero = new { headline = "Welcome", subHeadline = "", backgroundImage = (object?)null, ctaLabel = "Explore", ctaTarget = "/tours" },
            destinations = new[] { new { id = "da-nang", name = "Da Nang", description = "Coast", image = (object?)null } },
            featuredTourIds = Array.Empty<string>(),
            banner = new { image = (object?)null, link = "", displayStart = "", displayEnd = "" },
        }));

        var result = await CreateHandler().Handle(new SaveLandingContentDraftCommand(1, invalid.RootElement), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(LandingContentErrorCodes.InvalidContent);
        db.LandingContentVersions.Should().OnlyContain(version => version.IsPublished);
    }

    [Fact]
    public async Task SaveDraft_WithAdministratorRole_ReturnsForbidden()
    {
        db.LandingContentVersions.Add(LandingContentVersion.CreateDraft(Content("old"), 1, 1, clock.UtcNow)
            .PublishAsNextVersion(1, 1, clock.UtcNow));
        await db.SaveChangesAsync(CancellationToken.None);
        var adminUser = new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Administrator) };
        var handler = new LandingContentHandler(db, adminUser, clock,
            new Mock<ITourMediaImageInspector>(MockBehavior.Strict).Object,
            new Mock<ILandingContentMediaStorage>(MockBehavior.Strict).Object);

        var result = await handler.Handle(new SaveLandingContentDraftCommand(1, Document("new").RootElement), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(LandingContentErrorCodes.Forbidden);
    }

    [Fact]
    public async Task GetQueries_WhenSeededPublishedVersionHasNullPublishedAt_FallBackToUpdatedAtUtc()
    {
        var seededAt = clock.UtcNow.AddDays(-2);
        var seeded = LandingContentVersion.CreateDraft(Content("Discover Vietnam"), 1, 1, seededAt)
            .PublishAsNextVersion(1, 1, seededAt);
        db.LandingContentVersions.Add(seeded);
        db.Entry(seeded).Property(x => x.PublishedAtUtc).CurrentValue = null;
        db.Entry(seeded).Property(x => x.PublishedByUserId).CurrentValue = null;
        await db.SaveChangesAsync(CancellationToken.None);

        var adminResult = await CreateHandler().Handle(new GetLandingContentQuery(), CancellationToken.None);
        var publicResult = await new GetPublishedLandingContentQueryHandler(db)
            .Handle(new GetPublishedLandingContentQuery(), CancellationToken.None);

        adminResult.IsSuccess.Should().BeTrue();
        adminResult.Value.Published.VersionNumber.Should().Be(1);
        adminResult.Value.Published.PublishedByName.Should().Be("System");
        adminResult.Value.Published.PublishedAtUtc.Should().Be(seededAt);
        adminResult.Value.History.Should().ContainSingle(v => v.VersionNumber == 1 && v.PublishedAtUtc == seededAt);

        publicResult.IsSuccess.Should().BeTrue();
        publicResult.Value.VersionNumber.Should().Be(1);
        publicResult.Value.PublishedAtUtc.Should().Be(seededAt);
        publicResult.Value.Content.GetProperty("hero").GetProperty("headline").GetString().Should().Be("Discover Vietnam");
    }

    [Fact]
    public async Task PublishAndRestore_RecordImmutableAuditLogsWithBeforeAndAfterSnapshots()
    {
        var published = LandingContentVersion.CreateDraft(Content("v1-hero"), 1, 1, clock.UtcNow.AddDays(-2))
            .PublishAsNextVersion(1, 1, clock.UtcNow.AddDays(-2));
        db.LandingContentVersions.Add(published);
        await db.SaveChangesAsync(CancellationToken.None);
        var handler = CreateHandler();

        var saved = await handler.Handle(new SaveLandingContentDraftCommand(1, Document("v2-hero").RootElement), CancellationToken.None);
        var publishResult = await handler.Handle(new PublishLandingContentDraftCommand(1), CancellationToken.None);

        saved.IsSuccess.Should().BeTrue();
        publishResult.IsSuccess.Should().BeTrue();

        var publishAudit = db.AuditLogs.SingleOrDefault(log => log.ActionType == "LandingContentPublish");
        publishAudit.Should().NotBeNull();
        publishAudit!.ActorUserId.Should().Be(user.UserId);
        publishAudit.AffectedEntityId.Should().NotBeNull();
        publishAudit.BeforeData.Should().Contain("\"version\":1").And.Contain("v1-hero");
        publishAudit.AfterData.Should().Contain("\"version\":2").And.Contain("v2-hero");

        var restoreResult = await handler.Handle(new RestoreLandingContentVersionCommand(published.Id.ToString()), CancellationToken.None);
        restoreResult.IsSuccess.Should().BeTrue();

        var restoreAudit = db.AuditLogs.SingleOrDefault(log => log.ActionType == "LandingContentRestore");
        restoreAudit.Should().NotBeNull();
        restoreAudit!.ActorUserId.Should().Be(user.UserId);
        restoreAudit.AffectedEntityId.Should().NotBeNull();
        restoreAudit.BeforeData.Should().Contain("\"baseVersion\":2");
        restoreAudit.AfterData.Should().Contain("\"restoredFromVersion\":1").And.Contain("v1-hero");
    }

    private LandingContentHandler CreateHandler() => new(db, user, clock,
        new Mock<ITourMediaImageInspector>(MockBehavior.Strict).Object,
        new Mock<ILandingContentMediaStorage>(MockBehavior.Strict).Object);

    private static JsonDocument Document(string headline) => JsonDocument.Parse(Content(headline));

    private static string Content(string headline) => JsonSerializer.Serialize(new
    {
        hero = new { headline, subHeadline = string.Empty, backgroundImage = (object?)null, ctaLabel = "Explore", ctaTarget = "/tours" },
        destinations = Array.Empty<object>(),
        featuredTourIds = Array.Empty<string>(),
        banner = new { image = (object?)null, link = string.Empty, displayStart = string.Empty, displayEnd = string.Empty },
    });
}