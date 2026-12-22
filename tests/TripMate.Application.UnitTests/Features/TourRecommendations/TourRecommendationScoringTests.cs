using FluentAssertions;

using TripMate.Application.Features.TourRecommendations.Common;
using TripMate.Application.Features.TourRecommendations.Refresh;

namespace TripMate.Application.UnitTests.Features.TourRecommendations;

public sealed class TourRecommendationScoringTests
{
    [Fact]
    public void NormalizeTokens_RemovesDiacriticsWhitespaceCaseAndDuplicates()
    {
        TourRecommendationScoring.NormalizeTokens(["  Biển ", "BIEN", "", " Văn hóa "])
            .Should().Equal("bien", "van hoa");
    }

    [Fact]
    public void Jaccard_UsesDistinctNormalizedUnionAndIntersection()
    {
        TourRecommendationScoring.Jaccard(["Beach", "food"], [" beach ", "culture"])
            .Should().BeApproximately(1m / 3m, 0.000001m);
    }

    [Fact]
    public void Calculate_WithAllInputs_UsesApprovedWeightsAndReasonOrder()
    {
        var result = TourRecommendationScoring.Calculate(new TourRecommendationScoreInput(
            TravelerInterestTokens: ["beach", "food"],
            CandidateInterestTokens: ["beach", "culture"],
            RequestedDestination: "Đà Nẵng",
            CandidateDestinations: ["Da Nang"],
            HasDateCriteria: true,
            DateMatches: true,
            MinBudget: 1_000_000m,
            MaxBudget: 3_000_000m,
            CandidatePrice: 2_000_000m,
            CompletedHistoryTokens: ["adventure", "Da Nang"],
            CandidateHistoryTokens: ["Da Nang", "culture"]));

        result.Score.Should().Be(81.62m);
        result.MatchingReasons.Should().Equal(
            "Interest tags", "Destination", "Date", "Budget", "Trip history");
    }

    [Fact]
    public void Calculate_WithoutOptionalCriteriaOrHistory_RenormalizesInterestToOneHundred()
    {
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["beach"], candidateInterests: ["beach"]));

        result.Score.Should().Be(100m);
        result.MatchingReasons.Should().Equal("Interest tags");
    }

    [Fact]
    public void Calculate_WithoutHistory_RenormalizesOnlyActiveCriteria()
    {
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["beach"],
            candidateInterests: ["beach"],
            destination: "Hue",
            candidateDestinations: ["Da Nang"],
            hasDateCriteria: true,
            dateMatches: true));

        result.Score.Should().Be(73.33m);
        result.MatchingReasons.Should().Equal("Interest tags", "Date");
    }

    [Fact]
    public void Calculate_DateMismatchContributesZeroButDoesNotRejectCandidate()
    {
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["beach"],
            candidateInterests: ["beach"],
            hasDateCriteria: true,
            dateMatches: false));

        result.Score.Should().Be(72.73m);
    }

    [Fact]
    public void Calculate_CandidateWithFreeTextCategoryMatchesTravelerCanonicalInterest()
    {
        // Both sides contain only "culinary" once the reader resolves "Food & Drink",
        // so Jaccard is 1/1. Keeping the original label would make the union size two.
        var canonicalInterest = TourRecommendationCandidateReader.ResolveCanonicalInterestKey("Food & Drink");
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["culinary"],
            candidateInterests: [canonicalInterest!]));

        result.Score.Should().Be(100m);
        result.MatchingReasons.Should().Equal("Interest tags");
    }

    [Fact]
    public void Calculate_CandidateWithOnlyLiteralFreeTextCategoryStillScoresZero()
    {
        // Documents the previously-silent failure mode this fix targets: without synonym
        // resolution, a literal mismatch between free-text candidate tokens and canonical
        // traveler keys still yields zero, even though the tour is conceptually a match.
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["culinary"],
            candidateInterests: ["Food & Drink"]));

        result.Score.Should().Be(0m);
        result.MatchingReasons.Should().BeEmpty();
    }

    [Theory]
    [InlineData("80.00", false)]
    [InlineData("80.01", true)]
    public void Qualifies_UsesStrictEffectiveThreshold(string scoreText, bool expected)
    {
        decimal score = decimal.Parse(scoreText, System.Globalization.CultureInfo.InvariantCulture);

        TourRecommendationScoring.Qualifies(score, configuredThreshold: 50m).Should().Be(expected);
    }

    [Fact]
    public void Qualifies_HonorsConfiguredThresholdAboveFloor()
    {
        TourRecommendationScoring.Qualifies(85m, configuredThreshold: 90m).Should().BeFalse();
        TourRecommendationScoring.Qualifies(90.01m, configuredThreshold: 90m).Should().BeTrue();
    }

    [Fact]
    public void Calculate_RoundsOnceAwayFromZeroAtTwoDecimals()
    {
        // 3 matches, traveler has 5 interests, tour has 6 interests (3 unmapped) →
        // 3/5 = 0.6 → √0.6 × 100 = 77.459... → rounds to 77.46
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["a", "b", "c", "d", "e"],
            candidateInterests: ["a", "b", "c", "x", "y", "z"]));

        result.Score.Should().Be(77.46m);
    }

    [Fact]
    public void Calculate_SingleThemeTourMatchingOneOfTwoTravelerInterests_DoesNotQualify()
    {
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["beach", "culture", "BEACH"], candidateInterests: ["beach"]));

        result.Score.Should().Be(70.71m);
        TourRecommendationScoring.Qualifies(result.Score, 80m).Should().BeFalse();
    }

    [Fact]
    public void Calculate_RichMultiPoiTour_DoesNotDiluteFullTravelerInterestMatch()
    {
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["culture", "ngam hoang hon", "photography"],
            candidateInterests:
            [
                "culture", "ngam hoang hon", "photography",
                "beach", "culinary", "heritage", "history", "nature",
                "relaxation", "dia phuong", "hai san", "ca phe",
            ]));

        result.Score.Should().Be(100m);
        result.MatchingReasons.Should().Equal("Interest tags");
    }

    [Theory]
    [InlineData(2, 3, 81.65, true)]
    [InlineData(1, 3, 57.74, false)]
    [InlineData(1, 2, 70.71, false)]
    [InlineData(0, 3, 0.00, false)]
    public void Calculate_PartialInterestCoverage_ScoresAndQualifiesMonotonically(
        int matchedCount,
        int totalTravelerTags,
        double expectedScore,
        bool shouldQualify)
    {
        string[] traveler = Enumerable.Range(1, totalTravelerTags).Select(i => $"tag{i}").ToArray();
        string[] candidate = Enumerable.Range(1, matchedCount).Select(i => $"tag{i}")
            .Concat(["extra1", "extra2", "extra3"])
            .ToArray();

        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: traveler,
            candidateInterests: candidate));

        result.Score.Should().Be((decimal)expectedScore);
        TourRecommendationScoring.Qualifies(result.Score, configuredThreshold: 80m).Should().Be(shouldQualify);
    }

    [Fact]
    public void Calculate_ExactUnifiedTagMatch_BeatsCanonicalUmbrellaFallback()
    {
        var exact = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["ngam hoang hon"],
            candidateInterests: ["ngam hoang hon", "nature"]));
        var umbrella = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["ngam hoang hon"],
            candidateInterests: ["nature", "beach"]));
        var unrelated = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["ngam hoang hon"],
            candidateInterests: ["museum", "history"]));

        exact.Score.Should().Be(100m);
        umbrella.Score.Should().Be(92.20m);
        unrelated.Score.Should().Be(0m);
        exact.Score.Should().BeGreaterThan(umbrella.Score);
    }

    [Fact]
    public void Calculate_MatchingPaceAddsWeight()
    {
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["beach"], candidateInterests: ["beach"],
            travelerPace: "Moderate", candidatePace: "Moderate"));

        result.Score.Should().Be(100m);
        result.MatchingReasons.Should().Equal("Interest tags", "Pace");
    }

    [Fact]
    public void Calculate_MismatchedPaceContributesZeroButStaysActive()
    {
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["beach"], candidateInterests: ["beach"],
            travelerPace: "Relaxed", candidatePace: "Fast"));

        // Interest 40 active + Pace 10 active = 50 active weight; only Interest's 40 scores.
        result.Score.Should().Be(80m);
        result.MatchingReasons.Should().Equal("Interest tags");
    }

    [Fact]
    public void Calculate_AnyTransportOverlapCountsAsFullMatch()
    {
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["beach"], candidateInterests: ["beach"],
            travelerTransport: ["Motorbike", "Walking"], candidateTransport: ["Car", "Motorbike"]));

        result.Score.Should().Be(100m);
        result.MatchingReasons.Should().Equal("Interest tags", "Transport");
    }

    [Fact]
    public void Calculate_NoTransportOverlapContributesZeroButStaysActive()
    {
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["beach"], candidateInterests: ["beach"],
            travelerTransport: ["Motorbike"], candidateTransport: ["Walking"]));

        result.Score.Should().Be(80m);
        result.MatchingReasons.Should().Equal("Interest tags");
    }

    [Fact]
    public void Calculate_AnyDietOverlapCountsAsFullMatch()
    {
        var result = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["beach"], candidateInterests: ["beach"],
            travelerDiet: ["Vegetarian", "Halal"], candidateDiet: ["Halal"]));

        result.Score.Should().Be(100m);
        result.MatchingReasons.Should().Equal("Interest tags", "Diet");
    }

    [Fact]
    public void Calculate_PaceTransportDietAbsentOnEitherSideLeavesScoreUnchanged()
    {
        // Regression: a tour/traveler missing these new fields (e.g. every pre-existing row)
        // must score identically to how Calculate behaved before Pace/Transport/Diet existed.
        var withNulls = TourRecommendationScoring.Calculate(BaseInput(
            travelerInterests: ["beach", "food"], candidateInterests: ["beach", "culture"],
            destination: "Đà Nẵng", candidateDestinations: ["Da Nang"],
            hasDateCriteria: true, dateMatches: true));
        var withoutOptionalDimensions = TourRecommendationScoring.Calculate(new TourRecommendationScoreInput(
            TravelerInterestTokens: ["beach", "food"],
            CandidateInterestTokens: ["beach", "culture"],
            RequestedDestination: "Đà Nẵng",
            CandidateDestinations: ["Da Nang"],
            HasDateCriteria: true,
            DateMatches: true,
            MinBudget: null,
            MaxBudget: null,
            CandidatePrice: 1m,
            CompletedHistoryTokens: [],
            CandidateHistoryTokens: []));

        withNulls.Score.Should().Be(withoutOptionalDimensions.Score);
        withNulls.MatchingReasons.Should().Equal(withoutOptionalDimensions.MatchingReasons);
    }

    private static TourRecommendationScoreInput BaseInput(
        IReadOnlyCollection<string>? travelerInterests = null,
        IReadOnlyCollection<string>? candidateInterests = null,
        string? destination = null,
        IReadOnlyCollection<string>? candidateDestinations = null,
        bool hasDateCriteria = false,
        bool dateMatches = false,
        string? travelerPace = null,
        string? candidatePace = null,
        IReadOnlyCollection<string>? travelerTransport = null,
        IReadOnlyCollection<string>? candidateTransport = null,
        IReadOnlyCollection<string>? travelerDiet = null,
        IReadOnlyCollection<string>? candidateDiet = null) => new(
            travelerInterests ?? ["beach"],
            candidateInterests ?? ["beach"],
            destination,
            candidateDestinations ?? [],
            hasDateCriteria,
            dateMatches,
            MinBudget: null,
            MaxBudget: null,
            CandidatePrice: 1m,
            CompletedHistoryTokens: [],
            CandidateHistoryTokens: [],
            TravelerPace: travelerPace,
            CandidatePace: candidatePace,
            TravelerTransportTokens: travelerTransport,
            CandidateTransportTokens: candidateTransport,
            TravelerDietTokens: travelerDiet,
            CandidateDietTokens: candidateDiet);
}
