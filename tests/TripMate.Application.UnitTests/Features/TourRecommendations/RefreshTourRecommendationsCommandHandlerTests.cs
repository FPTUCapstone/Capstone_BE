using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.TourRecommendations.Common;
using TripMate.Application.Features.TourRecommendations.GetLatest;
using TripMate.Application.Features.TourRecommendations.Refresh;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.TourRecommendations;

public sealed class RefreshTourRecommendationsCommandHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("[]")]
    public async Task Handle_MissingOrMalformedInterestTags_ReturnsTypedFailureWithoutSnapshot(string? json)
    {
        await using var db = TestDbContext.Create();
        db.TravelerProfiles.Add(TravelerProfile.Create(7, json, Now));
        await db.SaveChangesAsync();
        var handler = CreateHandler(db, []);

        var result = await handler.Handle(new RefreshTourRecommendationsCommand(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(TourRecommendationErrorCodes.InterestTagsRequired);
        (await db.TourSearchRequests.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_PersistsOneSnapshotAndEveryCandidateLogAtomically()
    {
        await using var db = TestDbContext.Create();
        db.TravelerProfiles.Add(TravelerProfile.Create(7, "[\"beach\"]", Now));
        await db.SaveChangesAsync();
        await PublicTourTestData.SeedOperatorAsync(db, 8);
        var recommendedTour = await PublicTourTestData.AddTourAsync(
            db,
            8,
            TourStatus.Published,
            "Tour 11",
            [(Now.AddDays(10), 10, 1_000_000m)],
            stops: [(1, 1, 100L)]);
        var rejectedTour = await PublicTourTestData.AddTourAsync(
            db,
            8,
            TourStatus.Published,
            "Tour 12",
            [(Now.AddDays(10), 10, 1_000_000m)]);
        int savesBefore = db.SaveChangesAsyncCallCount;
        var candidates = new[]
        {
            Candidate(recommendedTour.Id, ["beach"]),
            Candidate(rejectedTour.Id, ["culture"]),
        };
        var handler = CreateHandler(db, candidates);

        var result = await handler.Handle(
            new RefreshTourRecommendationsCommand(Destination: " Da Nang "),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().ContainSingle();
        // TM-71 finding P1-TM71-1: the recommended candidate matches both the traveler's
        // "beach" interest and the requested "Da Nang" destination, so MatchingReasons must
        // reflect that instead of the persisted/hardcoded empty array the bug produced.
        result.Value.Items.Single().MatchingReasons.Should().BeEquivalentTo(["Interest tags", "Destination"]);
        db.TransactionExecutionCount.Should().Be(1);
        (db.SaveChangesAsyncCallCount - savesBefore).Should().Be(2);
        var snapshot = await db.TourSearchRequests.Include(request => request.Recommendations).SingleAsync();
        snapshot.DestinationText.Should().Be("Da Nang");
        snapshot.Recommendations.Should().HaveCount(2);
        snapshot.Recommendations.Single(log => log.TourId == recommendedTour.Id).IsRecommended.Should().BeTrue();
        snapshot.Recommendations.Single(log => log.TourId == rejectedTour.Id).IsRecommended.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_UnifiedVietnameseAndLegacyTravelerInterests_QualifiesRichMultiPoiTour()
    {
        await using var db = TestDbContext.Create();
        db.TravelerProfiles.Add(TravelerProfile.Create(
            7,
            "[\"culture\",\"Ngắm hoàng hôn\",\"photography\"]",
            Now));
        await db.SaveChangesAsync();
        await PublicTourTestData.SeedOperatorAsync(db, 8);
        var matchingTour = await PublicTourTestData.AddTourAsync(
            db,
            8,
            TourStatus.Published,
            "Hội An - Đà Nẵng Văn Hóa & Hoàng Hôn",
            [(Now.AddDays(10), 10, 2_000_000m)],
            stops: [(1, 1, 100L)]);
        var unrelatedTour = await PublicTourTestData.AddTourAsync(
            db,
            8,
            TourStatus.Published,
            "Tour Ẩm Thực Đường Phố",
            [(Now.AddDays(10), 10, 1_000_000m)],
            stops: [(1, 1, 101L)]);

        var matchingTokens = TourRecommendationCandidateReader.ExtractCandidateInterestTokens(
            poiCategories: ["Văn hóa", "Thiên nhiên"],
            poiTags: ["Văn hóa", "Chụp ảnh", "Ngắm hoàng hôn", "Biển", "Ẩm thực", "Địa phương"],
            tourCategory: "Culture & Heritage");
        var unrelatedTokens = TourRecommendationCandidateReader.ExtractCandidateInterestTokens(
            poiCategories: ["Ẩm thực"],
            poiTags: ["Bánh mì", "Bún", "Cà phê"],
            tourCategory: "Food & Culinary");

        var handler = CreateHandler(db, [
            Candidate(matchingTour.Id, matchingTokens),
            Candidate(unrelatedTour.Id, unrelatedTokens),
        ]);

        var result = await handler.Handle(new RefreshTourRecommendationsCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var item = result.Value.Items.Should().ContainSingle().Which;
        item.Tour.TourId.Should().Be(matchingTour.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        item.MatchingScore.Should().Be(100m);
        item.MatchingReasons.Should().Equal("Interest tags");
    }

    [Theory]
    [InlineData("Giải trí", "Phiêu lưu")]
    [InlineData("Về đêm", "Thiên nhiên")]
    [InlineData("Nghệ thuật", "Văn hóa")]
    [InlineData("Ngắm cảnh", "Thiên nhiên")]
    [InlineData("Tâm linh", "Di sản")]
    public async Task Handle_TwoTravelersWithDistinctThemes_OnlyReturnTheirMatchingTour(
        string firstTheme, string secondTheme)
    {
        await using var db = TestDbContext.Create();
        await TourAuthoringTestData.SeedReferenceDataAsync(db);
        await PublicTourTestData.SeedOperatorAsync(db, 8);
        var scenarios = new[] { (Id: 7L, Theme: firstTheme), (Id: 9L, Theme: secondTheme) };
        foreach (var (id, theme) in scenarios)
        {
            db.TravelerProfiles.Add(TravelerProfile.Create(id, JsonSerializer.Serialize(new[] { theme }), Now));
            var poi = PointOfInterest.Create(PoiCategory.Create(theme, null), theme, 16m, 108m, 8, Now);
            poi.AddTag(Tag.Create(theme));
            db.PointsOfInterest.Add(poi);
            await db.SaveChangesAsync();
            await PublicTourTestData.AddTourAsync(db, 8, TourStatus.Published, theme,
                [(Now.AddDays(10), 10, 1_000_000m)], stops: [(1, 1, poi.Id)]);
        }

        foreach (var (id, theme) in scenarios)
        {
            var refresh = new RefreshTourRecommendationsCommandHandler(
                db, new CurrentUser(id), new Clock(Now), new TourRecommendationCandidateReader(db));
            var page = await refresh.Handle(new RefreshTourRecommendationsCommand(), CancellationToken.None);
            var match = page.Value.Items.Should().ContainSingle().Which;
            match.Tour.Title.Should().Be(theme);
            match.MatchingScore.Should().Be(100m);
        }

        foreach (var (id, theme) in scenarios)
        {
            var latest = new GetLatestTourRecommendationsQueryHandler(db, new CurrentUser(id), new Clock(Now));
            var page = await latest.Handle(new GetLatestTourRecommendationsQuery(), CancellationToken.None);
            page.Value.Items.Should().ContainSingle().Which.Tour.Title.Should().Be(theme);
        }

        var profile = await db.TravelerProfiles.SingleAsync(row => row.UserId == 7);
        profile.ReplacePreferences(JsonSerializer.Serialize(new[] { firstTheme, secondTheme }),
            null, null, null, null, Now.AddMinutes(1));
        await db.SaveChangesAsync();
        var combined = new RefreshTourRecommendationsCommandHandler(
            db, new CurrentUser(7), new Clock(Now.AddMinutes(2)), new TourRecommendationCandidateReader(db));
        var updated = await combined.Handle(new RefreshTourRecommendationsCommand(), CancellationToken.None);
        updated.Value.Items.Should().BeEmpty();
        var latestId = await db.TourSearchRequests.Where(row => row.TravelerUserId == 7).MaxAsync(row => row.Id);
        var scores = await db.TourRecommendationLogs.Where(row => row.SearchRequestId == latestId)
            .Select(row => row.SimilarityScore).ToListAsync();
        scores.Should().Equal(70.71m, 70.71m);
    }

    private static RefreshTourRecommendationsCommandHandler CreateHandler(
        TestDbContext db,
        IReadOnlyList<TourRecommendationCandidate> candidates) =>
        new(db, new CurrentUser(7), new Clock(Now), new CandidateReader(candidates));

    private static TourRecommendationCandidate Candidate(long id, IReadOnlyCollection<string> interests) =>
        new(
            id,
            $"Tour {id}",
            1_000_000m,
            2,
            "Operator",
            ["Da Nang"],
            interests,
            ["Da Nang"],
            new TourRecommendationCandidateSchedule(
                id * 10,
                Now.AddDays(10),
                Now.AddDays(11),
                10,
                0,
                null));

    private sealed record CurrentUser(long Id) : ICurrentUserService
    {
        public long? UserId => Id;
        public string? Role => "Traveler";
    }

    private sealed record Clock(DateTimeOffset Now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class CandidateReader(IReadOnlyList<TourRecommendationCandidate> candidates)
        : ITourRecommendationCandidateReader
    {
        public async IAsyncEnumerable<IReadOnlyList<TourRecommendationCandidate>> ReadBatchesAsync(
            DateTimeOffset nowUtc,
            DateOnly? startDate,
            DateOnly? endDate,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield return candidates;
        }
    }
}
