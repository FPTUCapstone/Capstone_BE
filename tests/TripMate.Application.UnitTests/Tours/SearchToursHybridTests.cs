using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Features.Tours.Search;
using TripMate.Application.Features.Tours.SemanticSearch;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Tours;

public sealed class SearchToursHybridTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 5, 0, 0, TimeSpan.Zero);

    [Fact]
    public void HybridRanking_GatesOutOfDomainQueries_WhenNoLexicalMatchesAndWeakCosine()
    {
        var gated = TourHybridRanking.GateSemanticMatches(
            [new TourSemanticMatch(1, 0.82), new TourSemanticMatch(2, 0.80)],
            hasLexicalMatches: false,
            TourHybridScoringConfig.Default);

        gated.Should().BeEmpty();
    }

    [Fact]
    public void HybridRanking_KeepsStrongSemanticMatchesWithinRelativeMargin_AndFusesLexicalPriority()
    {
        var gated = TourHybridRanking.GateSemanticMatches(
            [
                new TourSemanticMatch(10, 0.89),
                new TourSemanticMatch(20, 0.85),
                new TourSemanticMatch(30, 0.79), // outside 0.04 margin below 0.89
            ],
            hasLexicalMatches: true,
            TourHybridScoringConfig.Default);

        gated.Select(m => m.TourId).Should().Equal(10, 20);

        var meta = new Dictionary<long, TourHybridCandidateMeta>
        {
            [10] = new(10, "Tour Semantic Top", 4.5m),
            [20] = new(20, "Tour Both", 4.5m),
            [40] = new(40, "Tour Lexical Only", 4.5m),
        };
        var fused = TourHybridRanking.Fuse([20, 40], gated, meta, TourHybridScoringConfig.Default);

        // Tour 20 matched BOTH lexical (rank 1) and semantic (rank 2), so it wins overall;
        // Tour 40 (lexical rank 2, weight 1.15) beats Tour 10 (semantic rank 1, weight 1.0) because lexicalWeight > semanticWeight.
        fused.RankedTourIds[0].Should().Be(20);
        fused.RankedTourIds.Should().ContainInOrder(20, 40, 10);
    }

    [Fact]
    public async Task Handler_FindsSemanticTourByIntent_ExcludesHiddenTours_AndRespectsKeywordOnPriceSort()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedToursAsync(db);

        var semantic = new StubSemanticProvider(
            enabled: true,
            result: TourSemanticRetrievalResult.Available([
                new TourSemanticMatch(seeded.HiddenDraftId, 0.96), // hidden: must NEVER leak!
                new TourSemanticMatch(seeded.BaNaTourId, 0.90),    // rich tour (no lexical match for "cáp treo")
                new TourSemanticMatch(seeded.HoiAnTourId, 0.86),   // within margin
                new TourSemanticMatch(seeded.CheapSaPaId, 0.79),   // below dynamic margin (0.90 - 0.04 = 0.86)
            ]));

        var handler = new SearchToursQueryHandler(
            db,
            new FakeDateTimeProvider { UtcNow = Now },
            NullLogger<SearchToursQueryHandler>.Instance,
            semantic);

        var relevance = await handler.Handle(
            new SearchToursQuery(Keyword: "cáp treo nghỉ dưỡng", Sort: SearchToursQuery.SortRelevance),
            CancellationToken.None);

        relevance.IsSuccess.Should().BeTrue();
        relevance.Value.TotalCount.Should().Be(2);
        relevance.Value.Items.Select(i => i.TourId).Should().Equal(
            seeded.BaNaTourId.ToString(),
            seeded.HoiAnTourId.ToString());

        // Switching to priceAsc must ONLY sort the 2 matching tours — NEVER include CheapSaPaId!
        var priceAsc = await handler.Handle(
            new SearchToursQuery(Keyword: "cáp treo nghỉ dưỡng", Sort: SearchToursQuery.SortPriceAscending),
            CancellationToken.None);

        priceAsc.IsSuccess.Should().BeTrue();
        priceAsc.Value.TotalCount.Should().Be(2);
        priceAsc.Value.Items.Select(i => i.TourId).Should().Equal(
            seeded.HoiAnTourId.ToString(), // 900,000 VND
            seeded.BaNaTourId.ToString()); // 1,800,000 VND
    }

    [Fact]
    public async Task Handler_ReturnsEmptyPageForIrrelevantOutOfDomainQuery()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedToursAsync(db);

        var semantic = new StubSemanticProvider(
            enabled: true,
            result: TourSemanticRetrievalResult.Available([
                new TourSemanticMatch(seeded.BaNaTourId, 0.81),
                new TourSemanticMatch(seeded.HoiAnTourId, 0.80),
            ]));

        var handler = new SearchToursQueryHandler(
            db,
            new FakeDateTimeProvider { UtcNow = Now },
            NullLogger<SearchToursQueryHandler>.Instance,
            semantic);

        var result = await handler.Handle(
            new SearchToursQuery(Keyword: "sửa máy tính xách tay"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(0);
        result.Value.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Handler_FallsBackGracefullyToSqlLexical_WhenSemanticDependencyIsUnavailable()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedToursAsync(db);

        var semantic = new StubSemanticProvider(
            enabled: true,
            result: TourSemanticRetrievalResult.Unavailable("SemanticSearch.Timeout"));

        var handler = new SearchToursQueryHandler(
            db,
            new FakeDateTimeProvider { UtcNow = Now },
            NullLogger<SearchToursQueryHandler>.Instance,
            semantic);

        var result = await handler.Handle(
            new SearchToursQuery(Keyword: "Sa Pa"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(1);
        result.Value.Items.Single().TourId.Should().Be(seeded.CheapSaPaId.ToString());
    }

    [Fact]
    public async Task Handler_ReturnsNewlyPublishedUnindexedTourViaLexicalBranchOfHybridUnion()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedToursAsync(db);

        // Qdrant has not indexed CheapSaPaId yet (returns empty matches), yet lexical union still finds it!
        var semantic = new StubSemanticProvider(
            enabled: true,
            result: TourSemanticRetrievalResult.Available([]));

        var handler = new SearchToursQueryHandler(
            db,
            new FakeDateTimeProvider { UtcNow = Now },
            NullLogger<SearchToursQueryHandler>.Instance,
            semantic);

        var result = await handler.Handle(
            new SearchToursQuery(Keyword: "Sa Pa"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(1);
        result.Value.Items.Single().TourId.Should().Be(seeded.CheapSaPaId.ToString());
    }

    [Fact]
    public async Task Handler_DoesNotInvokeSemanticProvider_WhenKeywordIsEmpty()
    {
        await using var db = TestDbContext.Create();
        await SeedToursAsync(db);
        var semantic = new StubSemanticProvider(enabled: true, result: TourSemanticRetrievalResult.Available([]));

        var handler = new SearchToursQueryHandler(
            db,
            new FakeDateTimeProvider { UtcNow = Now },
            NullLogger<SearchToursQueryHandler>.Instance,
            semantic);

        var result = await handler.Handle(new SearchToursQuery(), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(3);
        semantic.CallCount.Should().Be(0);
    }

    private static async Task<(long BaNaTourId, long HoiAnTourId, long CheapSaPaId, long HiddenDraftId)> SeedToursAsync(TestDbContext db)
    {
        var opUser = new User { Id = 1, Email = "op@tripmate.test", FullName = "Op", Role = UserRole.TourOperator, Status = AccountStatus.Active };
        var opProfile = new OperatorProfile { UserId = 1, User = opUser, CompanyName = "Biển Xanh Travel", ApprovalStatus = OperatorApprovalStatus.Approved };
        var policy = CancellationPolicyTemplate.Create("Standard", "Desc", Now, [CancellationPolicyTemplateRule.Create(3, 50m)]);
        var daNang = CreateDestination(1, "Đà Nẵng");
        var hoiAn = CreateDestination(2, "Hội An");
        var saPa = CreateDestination(3, "Sa Pa");

        db.Users.Add(opUser);
        db.OperatorProfiles.Add(opProfile);
        db.CancellationPolicyTemplates.Add(policy);
        db.Destinations.AddRange(daNang, hoiAn, saPa);
        await db.SaveChangesAsync(CancellationToken.None);

        Tour CreateLive(string title, decimal price, long destId, string summary)
        {
            var t = Tour.CreateDraft(1, null, title, "Mô tả", price, 2, [destId], summary, policy,
                [TourItineraryItem.Create(1, 1, 10, new TimeOnly(9, 0), 60, null)],
                [TourSchedule.Create(Now.AddDays(5), Now.AddDays(7), "Gate", 10, Now)], Now);
            t.SubmitForReview(Now);
            t.Approve(99, Now, Now);
            return t;
        }

        var baNa = CreateLive("Hành trình Miền Trung 2N1Đ", 1_800_000m, daNang.Id, "Đà Nẵng");
        var hoiAnTour = CreateLive("Phố cổ Hội An thanh bình", 900_000m, hoiAn.Id, "Hội An");
        var cheapSaPa = CreateLive("Trekking Sa Pa giá rẻ", 500_000m, saPa.Id, "Sa Pa");
        var hidden = Tour.CreateDraft(1, null, "Draft Bà Nà", "Hidden", 300_000m, 1, [daNang.Id], "Đà Nẵng", policy,
            [TourItineraryItem.Create(1, 1, 10, new TimeOnly(9, 0), 60, null)],
            [TourSchedule.Create(Now.AddDays(5), Now.AddDays(6), "Gate", 10, Now)], Now);

        db.Tours.AddRange(baNa, hoiAnTour, cheapSaPa, hidden);
        await db.SaveChangesAsync(CancellationToken.None);
        return (baNa.Id, hoiAnTour.Id, cheapSaPa.Id, hidden.Id);
    }

    private static Destination CreateDestination(long id, string name)
    {
        var destination = (Destination)Activator.CreateInstance(typeof(Destination), nonPublic: true)!;
        destination.Id = id;
        typeof(Destination).GetProperty(nameof(Destination.Name))!.SetValue(destination, name);
        return destination;
    }

    private sealed class StubSemanticProvider(bool enabled, TourSemanticRetrievalResult result) : ITourSemanticSearchProvider
    {
        public int CallCount { get; private set; }

        public bool IsEnabled => enabled;

        public TourHybridScoringConfig Scoring => TourHybridScoringConfig.Default;

        public Task<TourSemanticRetrievalResult> RetrieveCandidatesAsync(string normalizedKeyword, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(result);
        }
    }
}