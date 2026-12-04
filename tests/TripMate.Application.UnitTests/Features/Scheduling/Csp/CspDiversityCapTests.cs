using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.Routing;
using TripMate.Domain.Constants;
using TripMate.Domain.Enums;

using Xunit;
using Xunit.Abstractions;

namespace TripMate.Application.UnitTests.Features.Scheduling.Csp;

public sealed class CspDiversityCapTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset StartAtUtc = new(2026, 12, 4, 1, 0, 0, TimeSpan.Zero); // 08:00 local (UTC+7)
    private static readonly TimeZoneInfo LocalTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    private static readonly GenerationOpeningHours[] AllDayHours =
    [
        new((byte)DayOfWeek.Friday, new TimeOnly(6, 0), new TimeOnly(22, 0)),
    ];

    private static readonly SchedulingGenerationOptions DefaultGenerationOptions = new()
    {
        TransitionBufferMinutes = 10,
        FinalReturnBufferMinutes = 15,
    };

    private static readonly IReadOnlySet<string> DaNangLovedCategories =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            PoiCategoryNames.Beach,
            PoiCategoryNames.Culture,
            PoiCategoryNames.Museum,
            PoiCategoryNames.Nature,
            PoiCategoryNames.NaturalAttraction,
        };

    private static GenerationCandidate Candidate(
        long id,
        string name,
        string categoryName,
        decimal baseScore,
        int visitMinutes = 60,
        string[]? tags = null,
        IndoorOutdoorType indoorOutdoor = IndoorOutdoorType.Mixed,
        bool hasShelter = true) =>
        new(
            Id: id,
            Name: name,
            Location: new RoutePoint(16.0600m + id * 0.001m, 108.2300m + id * 0.001m),
            VisitDurationMinutes: visitMinutes,
            EstimatedVisitCost: 0m,
            OpeningHours: AllDayHours,
            TripMateBaseScore: baseScore,
            EffectiveDesirabilityScore: baseScore,
            CategoryName: categoryName,
            HasShelter: hasShelter,
            IndoorOutdoor: indoorOutdoor,
            Tags: tags ?? []);

    private static RouteDurationMatrix UniformMatrix(int candidateCount, int travelMinutes = 8)
    {
        var n = candidateCount + 2;
        var data = new int[n, n];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                data[i, j] = i == j ? 0 : travelMinutes;
            }
        }

        return RouteDurationMatrix.Create(data);
    }

    private static Dictionary<long, int> BuildIndices(IReadOnlyList<GenerationCandidate> candidates) =>
        candidates.Select((c, i) => (c.Id, Index: i + 1)).ToDictionary(x => x.Id, x => x.Index);

    private static PersonalParams ModerateParams(
        IReadOnlySet<string> lovedCategories,
        double gammaLoved = 0.75,
        double gammaDefault = 0.70,
        int maxStopsPerDay = 5) =>
        new(
            LambdaPerMin: 0.012,
            Mu: 0.005,
            MaxStopsPerDay: maxStopsPerDay,
            MaxDailyEffort: 300,
            RestAfterMin: 120,
            MaxConsecutiveOutdoor: 3,
            SunriseFactor: 0.6,
            GammaDefault: gammaDefault,
            GammaLoved: gammaLoved,
            LovedCategories: lovedCategories,
            RhoOutdoor: 0.25,
            RhoRest: 0.0,
            RhoStops: 0.60,
            RhoEffortPerHour: 0.05,
            ConfigVersion: "test-c7");

    private static (
        GenerationInput Input,
        RouteDurationMatrix Matrix,
        GenerationCandidate[] Candidates,
        Dictionary<long, int> Indices,
        WeightedRequestInputs Weighted) BuildDaNangReproScenario(double gammaLoved = 0.75)
    {
        // Real production case (2026-12-04, Da Nang):
        // Required nature POI; 6 interests (Beach, Culture, Heritage, History, Museum, Nature);
        // 5 nearby Culture POIs (heritage/history/culture tags, base ~0.82), 1 Museum (~0.80),
        // 1 Beach (~0.45) and 1 Nature (~0.45); 6h window, Moderate pace.
        GenerationCandidate[] candidates =
        [
            Candidate(1, "Công viên Chân núi Sơn Trà", PoiCategoryNames.Nature, 0.50m, visitMinutes: 60, tags: ["nature"]),
            Candidate(2, "Chùa Bửu Đài Sơn", PoiCategoryNames.Culture, 0.82m, visitMinutes: 60, tags: ["heritage", "history", "culture"]),
            Candidate(3, "Chùa Mỹ Khê", PoiCategoryNames.Culture, 0.81m, visitMinutes: 60, tags: ["heritage", "history", "culture"]),
            Candidate(4, "Chùa Linh Ứng", PoiCategoryNames.Culture, 0.80m, visitMinutes: 60, tags: ["heritage", "history", "culture"]),
            Candidate(5, "Chùa Quan Thế Âm", PoiCategoryNames.Culture, 0.79m, visitMinutes: 60, tags: ["heritage", "history", "culture"]),
            Candidate(6, "Đình làng Hải Châu", PoiCategoryNames.Culture, 0.78m, visitMinutes: 60, tags: ["heritage", "history", "culture"]),
            Candidate(7, "Bảo tàng Hồ Chí Minh", PoiCategoryNames.Museum, 0.80m, visitMinutes: 60, tags: ["heritage", "history", "culture"]),
            Candidate(8, "Bãi biển Mỹ Khê", PoiCategoryNames.Beach, 0.45m, visitMinutes: 60, tags: ["beach"]),
            Candidate(9, "Công viên Thanh Niên", PoiCategoryNames.Nature, 0.45m, visitMinutes: 60, tags: ["nature"]),
        ];

        var input = new GenerationInput(
            StartAtUtc: StartAtUtc,
            TimeZone: LocalTimeZone,
            Start: new RoutePoint(16.0600m, 108.2300m),
            End: new RoutePoint(16.0600m, 108.2300m),
            AvailableMinutes: 360,
            TransportMode: TransportMode.Motorbike,
            RestPreference: RestPreference.None,
            BudgetVnd: null,
            Candidates: candidates,
            MandatoryPoiIds: [1L],
            LovedCategories: DaNangLovedCategories);

        var matrix = UniformMatrix(candidates.Length, travelMinutes: 8);
        var indices = BuildIndices(candidates);
        var baseById = candidates.ToDictionary(c => c.Id, c => (double)c.EffectiveDesirabilityScore!.Value);
        var weighted = new WeightedRequestInputs(
            baseById,
            ModerateParams(DaNangLovedCategories, gammaLoved: gammaLoved),
            new ConstantTimeFitFactory());

        return (input, matrix, candidates, indices, weighted);
    }

    private static int CountOptionalInGroup(
        EvaluatedItinerarySchedule schedule,
        IReadOnlyDictionary<long, GenerationCandidate> byId,
        IReadOnlySet<long> mandatoryIds,
        string diversityGroup) =>
        schedule.VisitPoiIds.Count(id =>
            !mandatoryIds.Contains(id)
            && string.Equals(
                PoiCategoryNames.GetDiversityGroup(byId[id].CategoryName),
                diversityGroup,
                StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Repro_DaNangCultureClustering_WeightedUtility_CapsOptionalCultureAtTwoAndIncludesAnotherGroup()
    {
        var (input, matrix, candidates, indices, weighted) = BuildDaNangReproScenario(gammaLoved: 0.75);
        var solver = new CspItinerarySolver(
            new ItineraryScheduleEvaluator(DefaultGenerationOptions),
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000 });

        var result = solver.Solve(input, matrix, candidates, indices, initialIncumbent: null, weighted: weighted);

        result.Schedule.Should().NotBeNull();
        result.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Personalized);
        var byId = candidates.ToDictionary(c => c.Id);
        var mandatoryIds = input.MandatoryPoiIds.ToHashSet();
        var visits = result.Schedule!.VisitPoiIds
            .Select(id => $"{id}:{byId[id].Name} [{PoiCategoryNames.GetDiversityGroup(byId[id].CategoryName)}]{(mandatoryIds.Contains(id) ? " (mandatory)" : "")}")
            .ToArray();
        output.WriteLine("WeightedUtility repro stops: " + string.Join(" -> ", visits));

        var optionalCultureCount = CountOptionalInGroup(result.Schedule, byId, mandatoryIds, PoiCategoryNames.CulturalGroup);
        var otherOptionalGroups = result.Schedule.VisitPoiIds
            .Where(id => !mandatoryIds.Contains(id))
            .Select(id => PoiCategoryNames.GetDiversityGroup(byId[id].CategoryName))
            .Where(g => !string.Equals(g, PoiCategoryNames.CulturalGroup, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        optionalCultureCount.Should().BeLessThanOrEqualTo(2);
        otherOptionalGroups.Should().NotBeEmpty("at least one optional stop must come from a group other than Culture & Museum");
    }

    [Fact]
    public void Repro_DaNangCultureClustering_Lexicographic_CapsOptionalCultureAndIncludesAnotherGroup()
    {
        var (input, matrix, candidates, indices, _) = BuildDaNangReproScenario();
        var solver = new CspItinerarySolver(
            new ItineraryScheduleEvaluator(DefaultGenerationOptions),
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.Lexicographic, MaxNodes = 50_000 });

        var result = solver.Solve(input, matrix, candidates, indices);

        result.Schedule.Should().NotBeNull();
        result.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Personalized);
        var byId = candidates.ToDictionary(c => c.Id);
        var mandatoryIds = input.MandatoryPoiIds.ToHashSet();
        var visits = result.Schedule!.VisitPoiIds
            .Select(id => $"{id}:{byId[id].Name} [{PoiCategoryNames.GetDiversityGroup(byId[id].CategoryName)}]{(mandatoryIds.Contains(id) ? " (mandatory)" : "")}")
            .ToArray();
        output.WriteLine("Lexicographic repro stops: " + string.Join(" -> ", visits));

        var optionalCultureCount = CountOptionalInGroup(result.Schedule, byId, mandatoryIds, PoiCategoryNames.CulturalGroup);
        var otherOptionalGroups = result.Schedule.VisitPoiIds
            .Where(id => !mandatoryIds.Contains(id))
            .Select(id => PoiCategoryNames.GetDiversityGroup(byId[id].CategoryName))
            .Where(g => !string.Equals(g, PoiCategoryNames.CulturalGroup, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        optionalCultureCount.Should().BeLessThanOrEqualTo(2);
        otherOptionalGroups.Should().NotBeEmpty();
    }

    [Fact]
    public void NonLovedGroup_CapsAutoSelectedStopsAtOne()
    {
        GenerationCandidate[] candidates =
        [
            Candidate(1, "Chùa A", PoiCategoryNames.Culture, 0.85m, visitMinutes: 60),
            Candidate(2, "Chùa B", PoiCategoryNames.Culture, 0.84m, visitMinutes: 60),
            Candidate(3, "Bảo tàng C", PoiCategoryNames.Museum, 0.83m, visitMinutes: 60),
            Candidate(4, "Bãi biển Mỹ Khê", PoiCategoryNames.Beach, 0.55m, visitMinutes: 60),
            Candidate(5, "Công viên Xanh", PoiCategoryNames.Nature, 0.50m, visitMinutes: 60),
        ];
        var loved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PoiCategoryNames.Beach };
        var input = new GenerationInput(
            StartAtUtc, LocalTimeZone,
            new RoutePoint(16.06m, 108.23m), new RoutePoint(16.06m, 108.23m),
            360, TransportMode.Motorbike, RestPreference.None, null, candidates, [], loved);
        var matrix = UniformMatrix(candidates.Length, 8);
        var indices = BuildIndices(candidates);
        var weighted = new WeightedRequestInputs(
            candidates.ToDictionary(c => c.Id, c => (double)c.EffectiveDesirabilityScore!.Value),
            ModerateParams(loved),
            new ConstantTimeFitFactory());
        var solver = new CspItinerarySolver(
            new ItineraryScheduleEvaluator(DefaultGenerationOptions),
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000 });

        var result = solver.Solve(input, matrix, candidates, indices, initialIncumbent: null, weighted: weighted);

        result.Schedule.Should().NotBeNull();
        result.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Personalized);
        var byId = candidates.ToDictionary(c => c.Id);
        CountOptionalInGroup(result.Schedule!, byId, new HashSet<long>(), PoiCategoryNames.CulturalGroup)
            .Should().BeLessThanOrEqualTo(1, "Culture & Museum is not loved, so C7 caps optional stops at 1");
    }

    [Fact]
    public void MandatoryExemption_ThreeMandatoryPagodasWithLovedCulture_KeepsAllThreeAndCapsOptionalAtTwo()
    {
        GenerationCandidate[] candidates =
        [
            Candidate(1, "Chùa Bắt Buộc 1", PoiCategoryNames.Culture, 0.80m, visitMinutes: 45),
            Candidate(2, "Chùa Bắt Buộc 2", PoiCategoryNames.Culture, 0.80m, visitMinutes: 45),
            Candidate(3, "Chùa Bắt Buộc 3", PoiCategoryNames.Culture, 0.80m, visitMinutes: 45),
            Candidate(4, "Chùa Tùy Chọn 1", PoiCategoryNames.Culture, 0.90m, visitMinutes: 45),
            Candidate(5, "Chùa Tùy Chọn 2", PoiCategoryNames.Culture, 0.89m, visitMinutes: 45),
            Candidate(6, "Chùa Tùy Chọn 3", PoiCategoryNames.Culture, 0.88m, visitMinutes: 45),
            Candidate(7, "Bảo tàng Tùy Chọn 4", PoiCategoryNames.Museum, 0.87m, visitMinutes: 45),
        ];
        long[] mandatoryIds = [1L, 2L, 3L];
        var loved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PoiCategoryNames.Culture };
        var input = new GenerationInput(
            StartAtUtc, LocalTimeZone,
            new RoutePoint(16.06m, 108.23m), new RoutePoint(16.06m, 108.23m),
            540, TransportMode.Motorbike, RestPreference.None, null, candidates, mandatoryIds, loved);
        var matrix = UniformMatrix(candidates.Length, 5);
        var indices = BuildIndices(candidates);
        var weighted = new WeightedRequestInputs(
            candidates.ToDictionary(c => c.Id, c => (double)c.EffectiveDesirabilityScore!.Value),
            ModerateParams(loved, gammaLoved: 0.90, maxStopsPerDay: 8),
            new ConstantTimeFitFactory());
        var solver = new CspItinerarySolver(
            new ItineraryScheduleEvaluator(DefaultGenerationOptions),
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000 });

        var result = solver.Solve(input, matrix, candidates, indices, initialIncumbent: null, weighted: weighted);

        result.Schedule.Should().NotBeNull();
        result.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Personalized);
        result.Schedule!.VisitPoiIds.Should().Contain(mandatoryIds, "mandatory stops are never dropped by C7");
        var byId = candidates.ToDictionary(c => c.Id);
        CountOptionalInGroup(result.Schedule, byId, mandatoryIds.ToHashSet(), PoiCategoryNames.CulturalGroup)
            .Should().BeLessThanOrEqualTo(2, "no extra optional Culture stop may be added beyond the loved cap of 2");
    }

    [Fact]
    public void Fallback_CultureOnlyCatalogueRequiringTwoStops_FallsBackToRelaxed()
    {
        // Only Culture POIs (not loved -> Personalized cap = 1).
        // Route Start -> C1 -> C2 -> End fits in 180 min, while single-stop Start -> C1 -> End and Start -> C2 -> End exceed 180 min.
        GenerationCandidate[] candidates =
        [
            Candidate(1, "Chùa 1", PoiCategoryNames.Culture, 0.85m, visitMinutes: 30),
            Candidate(2, "Chùa 2", PoiCategoryNames.Culture, 0.80m, visitMinutes: 30),
        ];
        var input = new GenerationInput(
            StartAtUtc, LocalTimeZone,
            new RoutePoint(16.06m, 108.23m), new RoutePoint(16.06m, 108.23m),
            180, TransportMode.Motorbike, RestPreference.None, null, candidates, [], new HashSet<string>());
        // 0:Start, 1:C1, 2:C2, 3:End
        var matrix = RouteDurationMatrix.Create(new int[,]
        {
            {   0,  10, 200, 200 },
            { 200,   0,  10, 200 },
            { 200, 200,   0,  10 },
            { 200, 200, 200,   0 },
        });
        var indices = BuildIndices(candidates);
        var weighted = new WeightedRequestInputs(
            candidates.ToDictionary(c => c.Id, c => (double)c.EffectiveDesirabilityScore!.Value),
            ModerateParams(new HashSet<string>()),
            new ConstantTimeFitFactory());
        var solver = new CspItinerarySolver(
            new ItineraryScheduleEvaluator(DefaultGenerationOptions),
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000 });

        var result = solver.Solve(input, matrix, candidates, indices, initialIncumbent: null, weighted: weighted);

        result.Schedule.Should().NotBeNull("C7 fallback must not return an empty itinerary when Relaxed is feasible");
        result.Schedule!.VisitPoiIds.Should().Equal(1L, 2L);
        result.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Relaxed);
    }

    [Fact]
    public void Fallback_CultureOnlyCatalogueRequiringThreeStops_FallsBackToOff()
    {
        // Only Culture POIs (not loved -> Personalized cap = 1, Relaxed cap = 2).
        // Only the 3-stop chain Start -> C1 -> C2 -> C3 -> End fits in 240 min.
        GenerationCandidate[] candidates =
        [
            Candidate(1, "Chùa 1", PoiCategoryNames.Culture, 0.85m, visitMinutes: 30),
            Candidate(2, "Chùa 2", PoiCategoryNames.Culture, 0.82m, visitMinutes: 30),
            Candidate(3, "Chùa 3", PoiCategoryNames.Culture, 0.80m, visitMinutes: 30),
        ];
        var input = new GenerationInput(
            StartAtUtc, LocalTimeZone,
            new RoutePoint(16.06m, 108.23m), new RoutePoint(16.06m, 108.23m),
            240, TransportMode.Motorbike, RestPreference.None, null, candidates, [], new HashSet<string>());
        // 0:Start, 1:C1, 2:C2, 3:C3, 4:End
        var matrix = RouteDurationMatrix.Create(new int[,]
        {
            {   0,  10, 300, 300, 300 },
            { 300,   0,  10, 300, 300 },
            { 300, 300,   0,  10, 300 },
            { 300, 300, 300,   0,  10 },
            { 300, 300, 300, 300,   0 },
        });
        var indices = BuildIndices(candidates);
        var weighted = new WeightedRequestInputs(
            candidates.ToDictionary(c => c.Id, c => (double)c.EffectiveDesirabilityScore!.Value),
            ModerateParams(new HashSet<string>()),
            new ConstantTimeFitFactory());
        var solver = new CspItinerarySolver(
            new ItineraryScheduleEvaluator(DefaultGenerationOptions),
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000 });

        var result = solver.Solve(input, matrix, candidates, indices, initialIncumbent: null, weighted: weighted);

        result.Schedule.Should().NotBeNull("C7 fallback must continue to Off when Relaxed is also infeasible");
        result.Schedule!.VisitPoiIds.Should().Equal(1L, 2L, 3L);
        result.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Off);
    }

    [Fact]
    public void Fallback_ZeroOptionalStopsAtPersonalized_WhenOptionalFeasibleAtRelaxed_FallsBackToRelaxed()
    {
        // Mandatory M alone is feasible (0 optional stops), but M -> C1 -> End and M -> C2 -> End are infeasible,
        // while M -> C1 -> C2 -> End fits in 240 min. Culture is not loved -> Personalized cap = 1 yields [M] (0 optional).
        GenerationCandidate[] candidates =
        [
            Candidate(1, "Điểm bắt buộc", PoiCategoryNames.Nature, 0.50m, visitMinutes: 30),
            Candidate(2, "Chùa 1", PoiCategoryNames.Culture, 0.85m, visitMinutes: 30),
            Candidate(3, "Chùa 2", PoiCategoryNames.Culture, 0.82m, visitMinutes: 30),
        ];
        var input = new GenerationInput(
            StartAtUtc, LocalTimeZone,
            new RoutePoint(16.06m, 108.23m), new RoutePoint(16.06m, 108.23m),
            240, TransportMode.Motorbike, RestPreference.None, null, candidates, [1L], new HashSet<string>());
        // 0:Start, 1:M, 2:C1, 3:C2, 4:End
        var matrix = RouteDurationMatrix.Create(new int[,]
        {
            {   0,  10, 300, 300, 300 },
            { 300,   0,  10, 300,  20 },
            { 300, 300,   0,  10, 300 },
            { 300, 300, 300,   0,  10 },
            { 300, 300, 300, 300,   0 },
        });
        var indices = BuildIndices(candidates);
        var weighted = new WeightedRequestInputs(
            candidates.ToDictionary(c => c.Id, c => (double)c.EffectiveDesirabilityScore!.Value),
            ModerateParams(new HashSet<string>()),
            new ConstantTimeFitFactory());
        var solver = new CspItinerarySolver(
            new ItineraryScheduleEvaluator(DefaultGenerationOptions),
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000 });

        var result = solver.Solve(input, matrix, candidates, indices, initialIncumbent: null, weighted: weighted);

        result.Schedule.Should().NotBeNull();
        result.Schedule!.VisitPoiIds.Should().Equal(1L, 2L, 3L);
        result.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Relaxed);
    }

    [Fact]
    public async Task NormalCase_RecordsPersonalizedDiversityCapLevelInScheduleProvenance()
    {
        var (input, matrix, _, _, weighted) = BuildDaNangReproScenario(gammaLoved: 0.75);
        var service = new ItineraryGenerationService(
            new StaticMatrixProvider(matrix),
            new SchedulingGenerationOptions
            {
                SolverMode = SchedulingSolverMode.Csp,
                TransitionBufferMinutes = DefaultGenerationOptions.TransitionBufferMinutes,
                FinalReturnBufferMinutes = DefaultGenerationOptions.FinalReturnBufferMinutes,
                Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000 },
            });

        var planResult = await service.GenerateAsync(input, weighted, CancellationToken.None);

        planResult.IsSuccess.Should().BeTrue();
        planResult.Value.Provenance.Should().NotBeNull();
        planResult.Value.Provenance!.DiversityCapLevel.Should().Be(DiversityCapLevel.Personalized);
    }

    [Fact]
    public void FoodAndRestStops_AreNotCountedByC7()
    {
        // 2 mandatory Food & Drink stops + 1 café rest candidate + 3 optional Culture stops (non-loved -> cap = 1)
        // + 2 long non-Culture stops so Frequent rest triggers a real ItineraryItemKind.Rest insertion.
        GenerationCandidate[] candidates =
        [
            Candidate(1, "Nhà hàng 1", PoiCategoryNames.FoodAndDrink, 0.85m, visitMinutes: 45),
            Candidate(2, "Nhà hàng 2", PoiCategoryNames.FoodAndDrink, 0.84m, visitMinutes: 45),
            Candidate(3, "Quán cà phê nghỉ chân", PoiCategoryNames.FoodAndDrink, 0.50m, visitMinutes: 30),
            Candidate(4, "Chùa 1", PoiCategoryNames.Culture, 0.88m, visitMinutes: 100),
            Candidate(5, "Chùa 2", PoiCategoryNames.Culture, 0.87m, visitMinutes: 100),
            Candidate(6, "Bảo tàng 3", PoiCategoryNames.Museum, 0.86m, visitMinutes: 100),
            Candidate(7, "Bãi biển Mỹ Khê", PoiCategoryNames.Beach, 0.80m, visitMinutes: 100),
            Candidate(8, "Công viên Xanh", PoiCategoryNames.Nature, 0.78m, visitMinutes: 100),
        ];
        long[] mandatoryIds = [1L, 2L];
        var input = new GenerationInput(
            StartAtUtc, LocalTimeZone,
            new RoutePoint(16.06m, 108.23m), new RoutePoint(16.06m, 108.23m),
            540, TransportMode.Motorbike, RestPreference.Frequent, null, candidates, mandatoryIds, new HashSet<string>());
        var matrix = UniformMatrix(candidates.Length, 5);
        var indices = BuildIndices(candidates);

        // Verify directly that RoutingContext marks Food/Rest/Mandatory nodes as exempt from C7.
        var ctx = CspItinerarySolver.CreatePrimaryContext(input, matrix, candidates, indices, DefaultGenerationOptions);
        for (var i = 0; i < ctx.Nodes.Count; i++)
        {
            var cand = ctx.Nodes[i].Candidate;
            if (PoiCategoryNames.IsFoodAndDrink(cand.CategoryName) || ItineraryScheduleEvaluator.IsRestOnlyCandidate(cand))
            {
                ctx.IsDiversityCappedNode[i].Should().BeFalse($"Food/Rest node '{cand.Name}' must be exempt from C7");
            }
        }

        var weighted = new WeightedRequestInputs(
            candidates.ToDictionary(c => c.Id, c => (double)c.EffectiveDesirabilityScore!.Value),
            ModerateParams(new HashSet<string>(), maxStopsPerDay: 6),
            new ConstantTimeFitFactory());
        var solver = new CspItinerarySolver(
            new ItineraryScheduleEvaluator(DefaultGenerationOptions),
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000 });

        var result = solver.Solve(input, matrix, candidates, indices, initialIncumbent: null, weighted: weighted);

        result.Schedule.Should().NotBeNull();
        result.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Personalized);
        result.Schedule!.VisitPoiIds.Should().Contain(mandatoryIds);
        result.Schedule.Plan.Items.Should().Contain(item => item.Kind == ItineraryItemKind.Rest);
        var byId = candidates.ToDictionary(c => c.Id);
        CountOptionalInGroup(result.Schedule, byId, mandatoryIds.ToHashSet(), PoiCategoryNames.CulturalGroup)
            .Should().BeLessThanOrEqualTo(1, "non-loved Culture stops stay capped at 1 regardless of Food & Rest stops");
    }

    [Fact]
    public void InitialIncumbent_ViolatingC7_IsNotReturnedAtPersonalizedLevel_InBothModes()
    {
        var (input, matrix, candidates, indices, weighted) = BuildDaNangReproScenario(gammaLoved: 0.90);
        var evaluator = new ItineraryScheduleEvaluator(DefaultGenerationOptions);
        // Heuristic-like incumbent with 1 mandatory + 3 optional Culture stops (violates C7 cap=2).
        var violatingSequence = new[] { candidates[0], candidates[1], candidates[2], candidates[3] };
        var violatingIncumbent = evaluator.Evaluate(input, violatingSequence, matrix, candidates, indices)!;
        violatingIncumbent.Should().NotBeNull();

        var weightedSolver = new CspItinerarySolver(
            evaluator,
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000 });
        var weightedResult = weightedSolver.Solve(input, matrix, candidates, indices, violatingIncumbent, weighted);

        var lexSolver = new CspItinerarySolver(
            evaluator,
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.Lexicographic, MaxNodes = 50_000 });
        var lexResult = lexSolver.Solve(input, matrix, candidates, indices, violatingIncumbent);

        var byId = candidates.ToDictionary(c => c.Id);
        var mandatorySet = input.MandatoryPoiIds.ToHashSet();

        weightedResult.Schedule.Should().NotBeNull();
        weightedResult.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Personalized);
        weightedResult.Statistics.ReturnedInitialIncumbent.Should().BeFalse();
        CountOptionalInGroup(weightedResult.Schedule!, byId, mandatorySet, PoiCategoryNames.CulturalGroup)
            .Should().BeLessThanOrEqualTo(2);

        lexResult.Schedule.Should().NotBeNull();
        lexResult.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Personalized);
        lexResult.Statistics.ReturnedInitialIncumbent.Should().BeFalse();
        CountOptionalInGroup(lexResult.Schedule!, byId, mandatorySet, PoiCategoryNames.CulturalGroup)
            .Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public async Task TimeLimitFallback_DoesNotReturnC7ViolatingScheduleAtPersonalizedLevel()
    {
        var (input, matrix, candidates, indices, weighted) = BuildDaNangReproScenario(gammaLoved: 0.90);
        var evaluator = new ItineraryScheduleEvaluator(DefaultGenerationOptions);
        var violatingSequence = new[] { candidates[0], candidates[1], candidates[2], candidates[3] };
        var violatingIncumbent = evaluator.Evaluate(input, violatingSequence, matrix, candidates, indices)!;

        // 1. Direct WeightedUtility solver path: greedy builds C7-compliant fallback, then search times out.
        var evalCalls = 0;
        var solver = new CspItinerarySolver(
            evaluator,
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000, TimeLimitMilliseconds = 150 })
        {
            BeforeEvaluation = _ =>
            {
                if (Interlocked.Increment(ref evalCalls) > 1)
                {
                    Thread.Sleep(250);
                }
            },
        };

        var result = solver.Solve(input, matrix, candidates, indices, violatingIncumbent, weighted);

        result.Statistics.TimeLimitReached.Should().BeTrue();
        result.Statistics.DiversityCapLevel.Should().Be(DiversityCapLevel.Personalized);
        result.TimeLimitFallback.Should().NotBeNull();
        var byId = candidates.ToDictionary(c => c.Id);
        var mandatorySet = input.MandatoryPoiIds.ToHashSet();
        CountOptionalInGroup(result.TimeLimitFallback!, byId, mandatorySet, PoiCategoryNames.CulturalGroup)
            .Should().BeLessThanOrEqualTo(2, "TimeLimitFallback must respect C7 at the Personalized level");

        // 2. End-to-end ItineraryGenerationService WeightedUtility timeout path: serves C7-compliant greedy fallback.
        var serviceCalls = 0;
        var service = new ItineraryGenerationService(
            new StaticMatrixProvider(matrix),
            new SchedulingGenerationOptions
            {
                SolverMode = SchedulingSolverMode.Csp,
                TransitionBufferMinutes = DefaultGenerationOptions.TransitionBufferMinutes,
                FinalReturnBufferMinutes = DefaultGenerationOptions.FinalReturnBufferMinutes,
                Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000, TimeLimitMilliseconds = 150 },
            })
        {
            CspBeforeEvaluation = _ =>
            {
                if (Interlocked.Increment(ref serviceCalls) > 1)
                {
                    Thread.Sleep(250);
                }
            },
        };

        var servicePlan = await service.GenerateAsync(input, weighted, CancellationToken.None);

        servicePlan.IsSuccess.Should().BeTrue();
        servicePlan.Value.Provenance!.SolverOutcome.Should().Be(SchedulingSolverOutcomes.WeightedGreedyFallbackCspTimeLimit);
        servicePlan.Value.Provenance.DiversityCapLevel.Should().Be(DiversityCapLevel.Personalized);
        var optionalCultureInServicePlan = servicePlan.Value.Items
            .Where(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId.HasValue && !mandatorySet.Contains(item.PointOfInterestId.Value))
            .Count(item => string.Equals(
                PoiCategoryNames.GetDiversityGroup(byId[item.PointOfInterestId!.Value].CategoryName),
                PoiCategoryNames.CulturalGroup,
                StringComparison.OrdinalIgnoreCase));
        optionalCultureInServicePlan.Should().BeLessThanOrEqualTo(2);

        // 3. Direct Lexicographic timeout path with violating heuristic: TimeLimitFallback must NOT return the violating incumbent.
        var lexSolver = new CspItinerarySolver(
            evaluator,
            DefaultGenerationOptions,
            new CspOptions { Mode = ObjectiveMode.Lexicographic, MaxNodes = 50_000, TimeLimitMilliseconds = 0 });
        var lexTimeoutResult = lexSolver.Solve(input, matrix, candidates, indices, violatingIncumbent);

        lexTimeoutResult.Statistics.TimeLimitReached.Should().BeTrue();
        lexTimeoutResult.TimeLimitFallback.Should().BeNull("a C7-violating heuristic incumbent must not become TimeLimitFallback");
    }

    private sealed class StaticMatrixProvider(RouteDurationMatrix matrix) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken) => Task.FromResult(matrix);
    }
}