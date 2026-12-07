using FluentAssertions;
using FluentAssertions.Execution;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.TimeOfDay;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.TimeOfDay;

public sealed class TimeOfDayRefinerTests
{
    // 08:00 in Da Nang on Tuesday 2026-10-20.
    private static readonly DateTimeOffset StartAtUtc = new(2026, 10, 20, 1, 0, 0, TimeSpan.Zero);
    private static readonly GenerationOpeningHours[] AllDay =
        [new GenerationOpeningHours(2, new TimeOnly(5, 0), new TimeOnly(21, 0))];

    private const long MuseumId = 1;
    private const long MountainId = 2;

    private static readonly IReadOnlyDictionary<long, TimeOfDayTraits> Traits = new Dictionary<long, TimeOfDayTraits>
    {
        [MuseumId] = new(IndoorOutdoorType.Indoor, true, "Museum", 5m, []),
        [MountainId] = new(IndoorOutdoorType.Outdoor, false, "Natural attraction", 8m, []),
    };

    [Fact]
    public async Task RefineAsync_MovesTheOutdoorStopToTheMorning_WhenTheTripGetsAtMost15MinutesLonger()
    {
        var input = Input(museumToMountainMinutes: 15, extraForMorningOrder: 10);
        var original = await PlanAsync(input, MuseumId, MountainId);

        var refined = await Refiner().RefineAsync(input, original, Traits, CancellationToken.None);

        VisitIds(refined).Should().Equal(MountainId, MuseumId);
        refined.Items.Single(item => item.PointOfInterestId == MountainId).RecommendationReason
            .Should().Be("Xếp vào buổi sáng khi trời mát, ít đông");
        refined.Items.Single(item => item.PointOfInterestId == MuseumId).RecommendationReason
            .Should().Be("Xếp vào buổi trưa để tránh nắng");
    }

    /// <summary>ADR-002 (G2): a reordered plan keeps the solver's provenance and says it was reordered.</summary>
    [Fact]
    public async Task RefineAsync_MarksTheProvenanceAsRefined_OnlyWhenItReordersTheSolverPlan()
    {
        var provenance = new SchedulingProvenance(SchedulingSolverOutcomes.Csp, "Lexicographic", SearchCompleted: true);

        // Input() sets the shared SkewedProvider matrix, so build each input right before refining it.
        var reorderInput = Input(museumToMountainMinutes: 15, extraForMorningOrder: 10);
        var reordered = await Refiner().RefineAsync(
            reorderInput,
            (await PlanAsync(reorderInput, MuseumId, MountainId)) with { Provenance = provenance },
            Traits,
            CancellationToken.None);
        var keepInput = Input(museumToMountainMinutes: 15, extraForMorningOrder: 60);
        var kept = await Refiner().RefineAsync(
            keepInput,
            (await PlanAsync(keepInput, MuseumId, MountainId)) with { Provenance = provenance },
            Traits,
            CancellationToken.None);

        VisitIds(reordered).Should().Equal(MountainId, MuseumId);
        reordered.Provenance.Should().Be(provenance with { TimeOfDayRefined = true });
        kept.Provenance.Should().Be(provenance);
    }

    [Fact]
    public async Task RefineAsync_WhenPlanHasModelObjective_PreservesSolverResultAndAddsReasons()
    {
        var input = Input(museumToMountainMinutes: 15, extraForMorningOrder: 10);
        var original = (await PlanAsync(input, MuseumId, MountainId)) with { ModelObjective = 9_500L };

        var refined = await Refiner().RefineAsync(input, original, Traits, CancellationToken.None);

        using var _ = new AssertionScope();
        VisitIds(refined).Should().Equal(MuseumId, MountainId);
        refined.Items.Select(item => (item.SequenceNo, item.PointOfInterestId, item.PlannedArrivalUtc, item.PlannedDepartureUtc))
            .Should().Equal(original.Items.Select(item =>
                (item.SequenceNo, item.PointOfInterestId, item.PlannedArrivalUtc, item.PlannedDepartureUtc)));
        refined.ModelObjective.Should().Be(9_500L);
        refined.Items.Single(item => item.PointOfInterestId == MountainId).RecommendationReason
            .Should().Be("Điểm ngoài trời vào giữa trưa, nên mang nón và nước");
    }

    /// <summary>G5: a WeightedUtility reason keeps its interest and detour parts when the slot reason is added.</summary>
    [Fact]
    public async Task RefineAsync_WhenPlanHasModelObjective_KeepsThePersonalReasonInFrontOfTheSlotReason()
    {
        var input = Input(museumToMountainMinutes: 15, extraForMorningOrder: 10);
        var solved = await PlanAsync(input, MuseumId, MountainId);
        var original = solved with
        {
            ModelObjective = 9_500L,
            Items = solved.Items
                .Select(item => item.PointOfInterestId == MountainId
                    ? item with { RecommendationReason = "Hợp sở thích của bạn (Nature) · Gần lộ trình" }
                    : item)
                .ToArray(),
        };

        var refined = await Refiner().RefineAsync(input, original, Traits, CancellationToken.None);

        refined.Items.Single(item => item.PointOfInterestId == MountainId).RecommendationReason
            .Should().Be("Hợp sở thích của bạn (Nature) · Gần lộ trình · Điểm ngoài trời vào giữa trưa, nên mang nón và nước");
    }

    [Fact]
    public async Task RefineAsync_KeepsTheSolverOrder_WhenTheBetterOrderCostsMoreThanTheLimit()
    {
        var input = Input(museumToMountainMinutes: 15, extraForMorningOrder: 60);
        var original = await PlanAsync(input, MuseumId, MountainId);

        var refined = await Refiner().RefineAsync(input, original, Traits, CancellationToken.None);

        VisitIds(refined).Should().Equal(MuseumId, MountainId);
    }

    [Fact]
    public async Task RefineAsync_WhenDisabled_ReturnsThePlanUnchanged()
    {
        var input = Input(museumToMountainMinutes: 15, extraForMorningOrder: 10);
        var original = await PlanAsync(input, MuseumId, MountainId);

        var refined = await Refiner(enabled: false).RefineAsync(input, original, Traits, CancellationToken.None);

        refined.Should().BeSameAs(original);
    }

    [Fact]
    public async Task RefineAsync_AllowsExtraDetour_WhenTripStartsEarlyAndHasSunriseSpot()
    {
        // 05:30 in Da Nang (UTC 22:30 on Monday 2026-10-19)
        var earlyStartAtUtc = new DateTimeOffset(2026, 10, 19, 22, 30, 0, TimeSpan.Zero);
        var sunriseTraits = new Dictionary<long, TimeOfDayTraits>
        {
            [MuseumId] = Traits[MuseumId],
            [MountainId] = new(IndoorOutdoorType.Outdoor, false, "Beach", 9m, ["Ngắm bình minh", "Chèo SUP"]),
        };

        // extraForMorningOrder = 30 exceeds normal 15 min limit, but within 60 min early sunrise limit
        var input = Input(museumToMountainMinutes: 15, extraForMorningOrder: 30, startAt: earlyStartAtUtc);
        var original = await PlanAsync(input, MuseumId, MountainId);

        var refiner = new TimeOfDayRefiner(new SkewedProvider(), null,
            new TimeOfDayOptions { MaxExtraMinutes = 60, SunriseExtraMinutes = 60 });
        var refined = await refiner.RefineAsync(input, original, sunriseTraits, CancellationToken.None);

        VisitIds(refined).Should().Equal(MountainId, MuseumId);
        refined.Items.Single(item => item.PointOfInterestId == MountainId).RecommendationReason
            .Should().StartWith("Xếp lúc bình minh");
    }

    [Fact]
    public async Task RefineAsync_ZeroExtraMinutes_RejectsSunriseDetour()
    {
        var earlyStartAtUtc = new DateTimeOffset(2026, 10, 19, 22, 30, 0, TimeSpan.Zero);
        var sunriseTraits = new Dictionary<long, TimeOfDayTraits>
        {
            [MuseumId] = Traits[MuseumId],
            [MountainId] = new(IndoorOutdoorType.Outdoor, false, "Beach", 9m, ["sunrise"]),
        };
        var input = Input(museumToMountainMinutes: 15, extraForMorningOrder: 30, startAt: earlyStartAtUtc);
        var original = await PlanAsync(input, MuseumId, MountainId);
        var refiner = new TimeOfDayRefiner(new SkewedProvider(), null, new TimeOfDayOptions { MaxExtraMinutes = 0 });

        var refined = await refiner.RefineAsync(input, original, sunriseTraits, CancellationToken.None);

        VisitIds(refined).Should().Equal(MuseumId, MountainId);
    }

    [Fact]
    public async Task RefineAsync_ConfiguredEarlyCutoff_RejectsLaterSunriseDetour()
    {
        var earlyStartAtUtc = new DateTimeOffset(2026, 10, 19, 22, 30, 0, TimeSpan.Zero);
        var sunriseTraits = new Dictionary<long, TimeOfDayTraits>
        {
            [MuseumId] = Traits[MuseumId],
            [MountainId] = new(IndoorOutdoorType.Outdoor, false, "Beach", 9m, ["sunrise"]),
        };
        var input = Input(museumToMountainMinutes: 15, extraForMorningOrder: 30, startAt: earlyStartAtUtc);
        var original = await PlanAsync(input, MuseumId, MountainId);
        var refiner = new TimeOfDayRefiner(new SkewedProvider(), null,
            new TimeOfDayOptions { MaxExtraMinutes = 60, SunriseExtraMinutes = 60, EarlyTripCutoffMinutes = 5 * 60 });

        var refined = await refiner.RefineAsync(input, original, sunriseTraits, CancellationToken.None);

        VisitIds(refined).Should().Equal(MuseumId, MountainId);
    }

    [Fact]
    public async Task RefineAsync_RecomputesBoundaryLegsWhenReordered_AndPreservesWhenKept()
    {
        var input = Input(museumToMountainMinutes: 15, extraForMorningOrder: 10);
        var original = await PlanAsync(input, MuseumId, MountainId);
        // Original order: Museum (1) then Mountain (2)
        // Start->Museum = 5 min, Mountain->End = 5 min
        original.InitialLeg.Should().Be(new GeneratedBoundaryLeg(5, null, TransportMode.Motorbike));
        original.ReturnLeg.Should().Be(new GeneratedBoundaryLeg(5, null, TransportMode.Motorbike));

        var reordered = await Refiner().RefineAsync(input, original, Traits, CancellationToken.None);
        // Reordered: Mountain (2) then Museum (1)
        // Start->Mountain = 5 + 10 = 15 min, Museum->End = 5 min
        VisitIds(reordered).Should().Equal(MountainId, MuseumId);
        reordered.InitialLeg.Should().Be(new GeneratedBoundaryLeg(15, null, TransportMode.Motorbike));
        reordered.ReturnLeg.Should().Be(new GeneratedBoundaryLeg(5, null, TransportMode.Motorbike));

        var lockedOriginal = original with { ModelObjective = 9_500L };
        var kept = await Refiner().RefineAsync(input, lockedOriginal, Traits, CancellationToken.None);
        VisitIds(kept).Should().Equal(MuseumId, MountainId);
        kept.InitialLeg.Should().Be(original.InitialLeg);
        kept.ReturnLeg.Should().Be(original.ReturnLeg);
    }

    private static TimeOfDayRefiner Refiner(bool enabled = true) =>
        new(new SkewedProvider(), null, new TimeOfDayOptions { Enabled = enabled, MaxExtraMinutes = 15 });

    private static Task<GeneratedItineraryPlan> PlanAsync(GenerationInput input, params long[] order) =>
        new ItineraryGenerationService(new SkewedProvider(), null)
            .GenerateFixedOrderAsync(input, order, CancellationToken.None)
            .ContinueWith(task => task.Result.Value);

    private static long[] VisitIds(GeneratedItineraryPlan plan) => plan.Items
        .Where(item => item.Kind == ItineraryItemKind.Visit)
        .OrderBy(item => item.SequenceNo)
        .Select(item => item.PointOfInterestId!.Value)
        .ToArray();

    /// <summary>
    /// Museum is next to the start; the mountain is further, so visiting the mountain first costs
    /// <paramref name="extraForMorningOrder"/> more minutes than the solver order.
    /// </summary>
    private static GenerationInput Input(int museumToMountainMinutes, int extraForMorningOrder, DateTimeOffset? startAt = null)
    {
        SkewedProvider.MuseumToMountain = museumToMountainMinutes;
        SkewedProvider.ExtraStartToMountain = extraForMorningOrder;
        return new GenerationInput(
            startAt ?? StartAtUtc,
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"),
            new RoutePoint(16.0544m, 108.2022m),
            new RoutePoint(16.0544m, 108.2022m),
            600,
            TransportMode.Motorbike,
            RestPreference.None,
            null,
            [Candidate(MuseumId, 180), Candidate(MountainId, 120)],
            []);
    }

    private static GenerationCandidate Candidate(long id, int visitMinutes) =>
        new(id, $"Place {id}", new RoutePoint(16m + (id / 1_000m), 108m + (id / 1_000m)), visitMinutes, 0m, AllDay,
            0m, 0m, null, null, null);

    /// <summary>Points: 0 start, 1 museum, 2 mountain, 3 end.</summary>
    private sealed class SkewedProvider : IRouteDurationProvider
    {
        public static int MuseumToMountain { get; set; }

        public static int ExtraStartToMountain { get; set; }

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            var minutes = new int[points.Count, points.Count];
            for (var row = 0; row < points.Count; row++)
            {
                for (var column = 0; column < points.Count; column++)
                {
                    minutes[row, column] = row == column ? 0 : 5;
                }
            }

            minutes[1, 2] = minutes[2, 1] = MuseumToMountain;
            // Only the leg from the start to the mountain is longer; the end is next to the mountain.
            minutes[0, 2] = minutes[2, 0] = 5 + ExtraStartToMountain;
            return Task.FromResult(RouteDurationMatrix.Create(minutes));
        }
    }
}