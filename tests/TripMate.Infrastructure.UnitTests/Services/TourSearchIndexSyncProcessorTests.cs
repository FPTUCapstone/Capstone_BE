using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Tours.SemanticSearch;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;
using TripMate.Infrastructure.Services.TourSemanticSearch;

namespace TripMate.Infrastructure.UnitTests.Services;

public sealed class TourSearchIndexSyncProcessorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OutboxBatch_DeduplicatesTours_UpsertsPublicWithRichFields_AndDeletesUnpublished()
    {
        await using var db = CreateInMemoryDb();
        var (publicTour, hiddenTour) = await SeedCatalogAsync(db);

        // Two duplicate outbox entries for publicTour + one for hiddenTour + one for deleted tour 9999.
        db.TourSearchIndexOutbox.AddRange(
            TourSearchIndexOutboxItem.Create(publicTour.Id, Now),
            TourSearchIndexOutboxItem.Create(publicTour.Id, Now),
            TourSearchIndexOutboxItem.Create(hiddenTour.Id, Now),
            TourSearchIndexOutboxItem.Create(9999, Now));
        await db.SaveChangesAsync();

        var store = new SqlServerTourSearchIndexOutboxStore(db);
        var embedding = new FakeEmbeddingClient();
        var vectorStore = new FakeVectorStore();
        var processor = new TourSearchIndexSyncProcessor(
            db, store, embedding, vectorStore, new FixedClock(Now), NullLogger<TourSearchIndexSyncProcessor>.Instance);

        int processed = await processor.ProcessDueOutboxBatchAsync(TimeSpan.FromMinutes(2), 10, CancellationToken.None);

        processed.Should().Be(4);
        embedding.EmbeddedPassages.Should().ContainSingle();
        embedding.EmbeddedPassages[0].Should().Contain("Bà Nà Hills");
        embedding.EmbeddedPassages[0].Should().NotContain("Chợ đã đóng");
        embedding.EmbeddedPassages[0].Should().Contain("Di sản");
        vectorStore.Upserted.Keys.Should().Equal(publicTour.Id);
        vectorStore.Deleted.Should().BeEquivalentTo([hiddenTour.Id, 9999L]);

        var statuses = await db.TourSearchIndexOutbox.Select(x => x.Status).ToListAsync();
        statuses.Should().OnlyContain(s => s == TourSearchIndexSyncStatus.Completed);
    }

    [Fact]
    public async Task OutboxBatch_SchedulesRetryWithBackoff_WhenEmbeddingFails()
    {
        await using var db = CreateInMemoryDb();
        var (publicTour, _) = await SeedCatalogAsync(db);
        db.TourSearchIndexOutbox.Add(TourSearchIndexOutboxItem.Create(publicTour.Id, Now, maxAttempts: 3));
        await db.SaveChangesAsync();

        var store = new SqlServerTourSearchIndexOutboxStore(db);
        var embedding = new FakeEmbeddingClient { FailWith = new HttpRequestException("offline") };
        var vectorStore = new FakeVectorStore();
        var processor = new TourSearchIndexSyncProcessor(
            db, store, embedding, vectorStore, new FixedClock(Now), NullLogger<TourSearchIndexSyncProcessor>.Instance);

        await processor.ProcessDueOutboxBatchAsync(TimeSpan.FromMinutes(2), 10, CancellationToken.None);

        var row = await db.TourSearchIndexOutbox.SingleAsync();
        row.Status.Should().Be(TourSearchIndexSyncStatus.Pending);
        row.AttemptCount.Should().Be(1);
        row.NotBeforeAtUtc.Should().BeAfter(Now);
        row.LastErrorCode.Should().Be("TOUR_SEARCH_SYNC_DEPENDENCY_UNAVAILABLE");
    }

    [Fact]
    public async Task ReconcileFullCatalog_ScalesBeyond256Tours_UpsertsMissingOrStale_AndDeletesOrphans()
    {
        await using var db = CreateInMemoryDb();
        var opUser = new User { Id = 1, Email = "op@test.vn", FullName = "Op", Role = UserRole.TourOperator, Status = AccountStatus.Active };
        var opProfile = new OperatorProfile { UserId = 1, User = opUser, CompanyName = "Scale Travel", ApprovalStatus = OperatorApprovalStatus.Approved };
        var policy = CancellationPolicyTemplate.Create("Standard", "Desc", Now, [CancellationPolicyTemplateRule.Create(3, 50m)]);
        var dest = CreateDestination(1, "Đà Nẵng");
        db.Users.Add(opUser);
        db.OperatorProfiles.Add(opProfile);
        db.CancellationPolicyTemplates.Add(policy);
        db.Destinations.Add(dest);
        await db.SaveChangesAsync();

        var tours = new List<Tour>();
        for (int i = 1; i <= 270; i++)
        {
            var t = Tour.CreateDraft(1, null, $"Tour số {i}", $"Mô tả tour {i}", 1_000_000m, 2, [dest.Id], "Đà Nẵng", policy,
                [TourItineraryItem.Create(1, 1, 1, new TimeOnly(9, 0), 60, null)],
                [TourSchedule.Create(Now.AddDays(5), Now.AddDays(7), "Gate", 10, Now)], Now);
            t.SubmitForReview(Now);
            t.Approve(99, Now, Now);
            tours.Add(t);
        }
        db.Tours.AddRange(tours);
        await db.SaveChangesAsync();

        // Pre-populate manifest: tour #1 is fresh (must NOT be re-embedded), tour #2 has stale fingerprint,
        // and tour 88888 is an orphan no longer in SQL (must be deleted).
        var tour1Doc = TourSemanticDocument.Build(new TourSemanticDocumentInput(
            tours[0].Id, tours[0].Title, null, ["Đà Nẵng"], "Đà Nẵng", [], null, tours[0].Description, "Scale Travel"));
        var vectorStore = new FakeVectorStore();
        vectorStore.InitialManifest[tours[0].Id] = new IndexedTourPointState(tour1Doc.Fingerprint, TourSemanticModel.IndexContractVersion);
        vectorStore.InitialManifest[tours[1].Id] = new IndexedTourPointState("stale-fp", TourSemanticModel.IndexContractVersion);
        vectorStore.InitialManifest[88888] = new IndexedTourPointState("orphan-fp", TourSemanticModel.IndexContractVersion);

        var embedding = new FakeEmbeddingClient();
        var processor = new TourSearchIndexSyncProcessor(
            db,
            new SqlServerTourSearchIndexOutboxStore(db),
            embedding,
            vectorStore,
            new FixedClock(Now),
            NullLogger<TourSearchIndexSyncProcessor>.Instance);

        var summary = await processor.ReconcileFullCatalogAsync(batchSize: 32, CancellationToken.None);

        summary.PublicTourCount.Should().Be(270);
        summary.UpsertedCount.Should().Be(269, "tour #1 was already fresh; the other 269 tours needed indexing");
        summary.DeletedCount.Should().Be(1);
        vectorStore.Deleted.Should().Equal(88888L);
        vectorStore.Upserted.Should().NotContainKey(tours[0].Id);
        vectorStore.Upserted.Should().ContainKey(tours[1].Id);
        vectorStore.Upserted.Should().ContainKey(tours[269].Id);
    }

    private static ApplicationDbContext CreateInMemoryDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"tour-sync-{Guid.NewGuid():N}")
            .Options);

    private static async Task<(Tour PublicTour, Tour HiddenTour)> SeedCatalogAsync(ApplicationDbContext db)
    {
        var opUser = new User { Id = 1, Email = "op@test.vn", FullName = "Op", Role = UserRole.TourOperator, Status = AccountStatus.Active };
        var opProfile = new OperatorProfile { UserId = 1, User = opUser, CompanyName = "Biển Xanh", ApprovalStatus = OperatorApprovalStatus.Approved };
        var policy = CancellationPolicyTemplate.Create("Standard", "Desc", Now, [CancellationPolicyTemplateRule.Create(3, 50m)]);
        var category = TourCategory.Create("heritage", "Di sản");
        var dest = CreateDestination(1, "Đà Nẵng");
        var poiCat = PoiCategory.Create("Điểm tham quan", null);
        var activePoi = PointOfInterest.Create(poiCat, "Bà Nà Hills", 16.0m, 108.0m, 1, Now);
        var inactivePoi = PointOfInterest.Create(poiCat, "Chợ đã đóng", 16.0m, 108.0m, 1, Now);
        inactivePoi.TryDeactivate(Now);

        db.Users.Add(opUser);
        db.OperatorProfiles.Add(opProfile);
        db.CancellationPolicyTemplates.Add(policy);
        db.TourCategories.Add(category);
        db.Destinations.Add(dest);
        db.PoiCategories.Add(poiCat);
        db.PointsOfInterest.AddRange(activePoi, inactivePoi);
        await db.SaveChangesAsync();

        var publicTour = Tour.CreateDraft(1, category.Id, "Tour Miền Trung", "Mô tả phong phú", 1_500_000m, 2, [dest.Id], "Đà Nẵng", policy,
            [
                TourItineraryItem.Create(1, 1, activePoi.Id, new TimeOnly(8, 30), 120, null),
                TourItineraryItem.Create(1, 2, inactivePoi.Id, new TimeOnly(11, 0), 60, null),
            ],
            [TourSchedule.Create(Now.AddDays(5), Now.AddDays(7), "Gate", 10, Now)], Now,
            highlights: "Cáp treo Bà Nà");
        publicTour.SubmitForReview(Now);
        publicTour.Approve(99, Now, Now);

        var hiddenTour = Tour.CreateDraft(1, category.Id, "Draft Tour", "Hidden", 1_000_000m, 1, [dest.Id], "Đà Nẵng", policy,
            [TourItineraryItem.Create(1, 1, activePoi.Id, new TimeOnly(8, 30), 120, null)],
            [TourSchedule.Create(Now.AddDays(5), Now.AddDays(6), "Gate", 10, Now)], Now);

        db.Tours.AddRange(publicTour, hiddenTour);
        await db.SaveChangesAsync();
        return (publicTour, hiddenTour);
    }

    private static Destination CreateDestination(long id, string name)
    {
        var destination = (Destination)Activator.CreateInstance(typeof(Destination), nonPublic: true)!;
        destination.Id = id;
        typeof(Destination).GetProperty(nameof(Destination.Name))!.SetValue(destination, name);
        return destination;
    }

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class FakeEmbeddingClient : ITourEmbeddingClient
    {
        public Exception? FailWith { get; init; }
        public List<string> EmbeddedPassages { get; } = [];

        public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken)
        {
            if (FailWith is not null) throw FailWith;
            return Task.FromResult(UnitVector());
        }

        public Task<IReadOnlyList<float[]>> EmbedPassagesAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            if (FailWith is not null) throw FailWith;
            EmbeddedPassages.AddRange(texts);
            return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => UnitVector()).ToArray());
        }

        private static float[] UnitVector()
        {
            var v = new float[TourSemanticModel.Dimensions];
            v[0] = 1f;
            return v;
        }
    }

    private sealed class FakeVectorStore : ITourVectorStore
    {
        public Dictionary<long, IndexedTourPointState> InitialManifest { get; } = [];
        public Dictionary<long, TourVectorPoint> Upserted { get; } = [];
        public List<long> Deleted { get; } = [];

        public Task EnsureCollectionAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<TourSemanticMatch>> SearchTopKAsync(float[] queryVector, int topK, double minScore, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TourSemanticMatch>>([]);

        public Task UpsertBatchAsync(IReadOnlyList<TourVectorPoint> points, CancellationToken cancellationToken)
        {
            foreach (var p in points) Upserted[p.TourId] = p;
            return Task.CompletedTask;
        }

        public Task DeleteBatchAsync(IReadOnlyList<long> tourIds, CancellationToken cancellationToken)
        {
            Deleted.AddRange(tourIds);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyDictionary<long, IndexedTourPointState>> ScrollManifestAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<long, IndexedTourPointState>>(InitialManifest);
    }
}