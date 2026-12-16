using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Infrastructure.UnitTests.Persistence;

public sealed class PoiGuidePersistenceTests
{
    [Fact]
    public void SqlModel_HasRevisionIsolationAndIndexedEvidence()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=localhost;Database=ModelOnly;Integrated Security=true").Options);
        var revision = db.Model.FindEntityType(typeof(PoiGuideRevision))!;
        revision.GetSchema().Should().Be("catalog");
        revision.GetTableName().Should().Be("PoiGuideRevisions");
        var token = revision.FindProperty(nameof(PoiGuideRevision.RowVersion))!;
        token.IsConcurrencyToken.Should().BeTrue();
        token.ValueGenerated.Should().Be(ValueGenerated.OnAddOrUpdate);
        var indexes = revision.GetIndexes().Where(i => i.IsUnique).ToArray();
        indexes.Should().Contain(i => i.Properties.Count == 2 && i.GetFilter() == null);
        indexes.Should().Contain(i => i.GetFilter() == "[status] = 'Published'");
        indexes.Should().Contain(i => i.GetFilter() == "[status] = 'Draft'");
        var evidence = db.Model.FindEntityType(typeof(PoiGuideEvidence))!;
        evidence.GetTableName().Should().Be("PoiGuideEvidence");
        evidence.GetIndexes().Should().Contain(i => i.Properties.Count == 2);
        evidence.GetIndexes().Should().Contain(i => i.Properties[0].Name == nameof(PoiGuideEvidence.ValidUntil));
        evidence.FindProperty(nameof(PoiGuideEvidence.CheckedAtUtc))!.GetTypeMapping().Converter!
            .ProviderClrType.Should().Be(typeof(DateTime));
    }

    [Fact]
    public async Task Evidence_FollowsNewRevisionAndRetainsReviewerAfterArchiving()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var now = DateTimeOffset.UtcNow;
        var revision = PoiGuideRevision.CreateDraft(345, 1, 1, "{}", 9, now);
        revision.AddEvidence("access[0]", "https://example.org/place", "Town", now,
            now.AddDays(30), PoiGuideEvidence.Pending);
        db.PoiGuideRevisions.Add(revision);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var draft = await db.PoiGuideRevisions.Include(r => r.Evidence).SingleAsync();
        draft.Evidence.Single().RevisionId.Should().Be(draft.Id);
        draft.Publish(10, now);
        await db.SaveChangesAsync();
        draft.Archive();
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var archived = await db.PoiGuideRevisions.Include(r => r.Evidence).SingleAsync();
        archived.Status.Should().Be(PoiGuideRevision.Archived);
        archived.ReviewerId.Should().Be(10);
        archived.PublishedAtUtc.Should().Be(now);
        archived.Evidence.Single().Decision.Should().Be(PoiGuideEvidence.Approved);
        Action republish = () => archived.Publish(11, now);
        republish.Should().Throw<InvalidOperationException>();
    }
}