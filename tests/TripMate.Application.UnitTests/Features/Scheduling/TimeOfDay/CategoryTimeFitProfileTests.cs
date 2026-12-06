using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.Routing;
using TripMate.Application.Features.Scheduling.TimeOfDay;
using TripMate.Domain.Constants;
using TripMate.Domain.Enums;

using Xunit;
using Xunit.Abstractions;

namespace TripMate.Application.UnitTests.Features.Scheduling.TimeOfDay;

public sealed class CategoryTimeFitProfileTests(ITestOutputHelper output)
{
    private static readonly TimeZoneInfo DanangTz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    // 2026-12-06 05:00 local (+07:00) = 2026-12-05 22:00 UTC (Da Nang sunset ~17:15, sunrise ~06:02).
    private static readonly DateTimeOffset WinterDayStartUtc = new(2026, 12, 5, 22, 0, 0, TimeSpan.Zero);

    // 2026-06-21 05:00 local (+07:00) = 2026-06-20 22:00 UTC (Da Nang sunrise ~05:16, sunset ~18:22).
    private static readonly DateTimeOffset SummerDayStartUtc = new(2026, 6, 20, 22, 0, 0, TimeSpan.Zero);

    private static RoutingContext CreateSingleCandidateContext(
        GenerationCandidate candidate,
        DateTimeOffset startUtc,
        int availableMinutes = 1080)
    {
        var input = new GenerationInput(
            StartAtUtc: startUtc,
            TimeZone: DanangTz,
            Start: new RoutePoint(16.069967m, 108.246066m),
            End: new RoutePoint(16.069967m, 108.246066m),
            AvailableMinutes: availableMinutes,
            TransportMode: TransportMode.Motorbike,
            RestPreference: RestPreference.None,
            BudgetVnd: null,
            Candidates: [candidate],
            MandatoryPoiIds: []);

        var matrix = RouteDurationMatrix.Create(new int[,]
        {
            { 0, 10, 10 },
            { 10, 0, 10 },
            { 10, 10, 0 },
        });

        return CspItinerarySolver.CreatePrimaryContext(
            input,
            matrix,
            [candidate],
            new Dictionary<long, int> { [candidate.Id] = 1 },
            new SchedulingGenerationOptions());
    }

    private static (int StartMin, int EndMin) LocalRange(
        RoutingContext ctx,
        DateOnly date,
        TimeOnly start,
        TimeOnly end) =>
        (RoutingContext.ToMinutes(ctx.Input, date.ToDateTime(start), ceiling: false),
         RoutingContext.ToMinutes(ctx.Input, date.ToDateTime(end), ceiling: false));

    private static GenerationCandidate Candidate(
        long id,
        string name,
        string? category,
        IndoorOutdoorType indoorOutdoor,
        bool hasShelter = false,
        int visitMinutes = 60,
        decimal? scenicScore = null,
        string[]? tags = null,
        decimal baseScore = 0.70m,
        GenerationOpeningHours[]? hours = null) =>
        new(
            Id: id,
            Name: name,
            Location: new RoutePoint(16.069967m, 108.246066m),
            VisitDurationMinutes: visitMinutes,
            EstimatedVisitCost: 0m,
            OpeningHours: hours ?? [],
            TripMateBaseScore: baseScore,
            EffectiveDesirabilityScore: baseScore,
            CategoryName: category,
            HasShelter: hasShelter,
            IndoorOutdoor: indoorOutdoor,
            ScenicScore: scenicScore,
            Tags: tags ?? []);

    [Fact]
    public void VietnameseBeachCategory_GetsBeachProfile()
    {
        var beach = Candidate(1, "Bãi biển Mỹ Khê", "Bãi biển", IndoorOutdoorType.Outdoor, hasShelter: false, visitMinutes: 90);
        var ctx = CreateSingleCandidateContext(beach, WinterDayStartUtc);
        var provider = new RealTimeFitProvider(ctx, sunriseFactor: 0.6);
        var date = new DateOnly(2026, 12, 6);

        var (midStart, midEnd) = LocalRange(ctx, date, new TimeOnly(9, 0), new TimeOnly(11, 0));
        var (amStart, amEnd) = LocalRange(ctx, date, new TimeOnly(6, 0), new TimeOnly(8, 0));

        provider.Factor(0, midStart, midEnd).Should().BeApproximately(0.30, 1e-4);
        provider.Factor(0, amStart, amEnd).Should().BeApproximately(1.15, 1e-4);
    }

    [Fact]
    public void Beach_Outdoor_AvoidsMidday_AndPrefersMorningAndLateAfternoon()
    {
        var beach = Candidate(1, "Bãi biển Mỹ Khê", PoiCategoryNames.Beach, IndoorOutdoorType.Outdoor, hasShelter: false, visitMinutes: 120);
        var ctx = CreateSingleCandidateContext(beach, WinterDayStartUtc);
        var provider = new RealTimeFitProvider(ctx, sunriseFactor: 0.6);
        var date = new DateOnly(2026, 12, 6);

        var (midStart, midEnd) = LocalRange(ctx, date, new TimeOnly(9, 0), new TimeOnly(11, 0));
        var (amStart, amEnd) = LocalRange(ctx, date, new TimeOnly(6, 0), new TimeOnly(8, 0));
        var (pmStart, pmEnd) = LocalRange(ctx, date, new TimeOnly(15, 30), new TimeOnly(17, 30));

        provider.Factor(0, midStart, midEnd).Should().BeLessThanOrEqualTo(0.35);
        provider.Factor(0, midStart, midEnd).Should().BeApproximately(0.30, 1e-4);
        provider.Factor(0, amStart, amEnd).Should().BeGreaterThan(1.0);
        provider.Factor(0, amStart, amEnd).Should().BeApproximately(1.15, 1e-4);
        provider.Factor(0, pmStart, pmEnd).Should().BeGreaterThan(1.0);
        provider.Factor(0, pmStart, pmEnd).Should().BeApproximately(1.15, 1e-4);
    }

    [Theory]
    [InlineData(PoiCategoryNames.Nature, 7, 0, 8, 0, 15, 30, 16, 30)]
    [InlineData(PoiCategoryNames.NaturalAttraction, 7, 0, 8, 0, 15, 30, 16, 30)]
    [InlineData(PoiCategoryNames.Relaxation, 7, 0, 8, 0, 17, 0, 18, 0)]
    [InlineData(PoiCategoryNames.Architecture, 7, 0, 8, 0, 19, 0, 20, 0)]
    public void ProfiledOutdoorCategories_AvoidNoonAt070_AndRewardGoodWindowsAt115(
        string category,
        int good1StartH, int good1StartM, int good1EndH, int good1EndM,
        int good2StartH, int good2StartM, int good2EndH, int good2EndM)
    {
        var poi = Candidate(10, $"Outdoor {category}", category, IndoorOutdoorType.Outdoor, hasShelter: false, visitMinutes: 60);
        var ctx = CreateSingleCandidateContext(poi, WinterDayStartUtc);
        var provider = new RealTimeFitProvider(ctx, sunriseFactor: 0.6);
        var date = new DateOnly(2026, 12, 6);

        var (noonStart, noonEnd) = LocalRange(ctx, date, new TimeOnly(12, 0), new TimeOnly(13, 0));
        var (g1Start, g1End) = LocalRange(ctx, date, new TimeOnly(good1StartH, good1StartM), new TimeOnly(good1EndH, good1EndM));
        var (g2Start, g2End) = LocalRange(ctx, date, new TimeOnly(good2StartH, good2StartM), new TimeOnly(good2EndH, good2EndM));

        provider.Factor(0, noonStart, noonEnd).Should().BeApproximately(0.70, 1e-4);
        provider.Factor(0, g1Start, g1End).Should().BeApproximately(1.15, 1e-4);
        provider.Factor(0, g2Start, g2End).Should().BeApproximately(1.15, 1e-4);
    }

    [Fact]
    public void UnprofiledOrNonOutdoorPois_KeepExactGenericRules()
    {
        var date = new DateOnly(2026, 12, 6);

        // 1. Museum (Indoor): no R1/R2/R3/R4/R6 -> always 1.0
        var museum = Candidate(20, "Bảo tàng Đà Nẵng", PoiCategoryNames.Museum, IndoorOutdoorType.Indoor, hasShelter: true);
        var museumCtx = CreateSingleCandidateContext(museum, WinterDayStartUtc);
        var museumProvider = new RealTimeFitProvider(museumCtx, sunriseFactor: 0.6);

        // 2. Heritage (Mixed): generic R3 Mixed midday 0.85 on [11:00, 16:00], 1.0 elsewhere
        var heritage = Candidate(21, "Chùa Linh Ứng", PoiCategoryNames.Heritage, IndoorOutdoorType.Mixed, hasShelter: true);
        var heritageCtx = CreateSingleCandidateContext(heritage, WinterDayStartUtc);
        var heritageProvider = new RealTimeFitProvider(heritageCtx, sunriseFactor: 0.6);

        // 3. Indoor Nature: generic R2 cool morning 1.10 on [06:00, 09:30] (IsOutdoorOrNature), no R3/R6 -> 1.0 at noon & night
        var indoorNature = Candidate(22, "Nhà kính Thực vật", PoiCategoryNames.Nature, IndoorOutdoorType.Indoor, hasShelter: true);
        var indoorNatureCtx = CreateSingleCandidateContext(indoorNature, WinterDayStartUtc);
        var indoorNatureProvider = new RealTimeFitProvider(indoorNatureCtx, sunriseFactor: 0.6);

        // 4. Mixed Nature (Động Âm Phủ): generic R2 [06:00, 09:30] = 1.10 and R3 Mixed [11:00, 16:00] = 0.85
        var mixedNature = Candidate(23, "Động Âm Phủ", PoiCategoryNames.Nature, IndoorOutdoorType.Mixed, hasShelter: true);
        var mixedNatureCtx = CreateSingleCandidateContext(mixedNature, WinterDayStartUtc);
        var mixedNatureProvider = new RealTimeFitProvider(mixedNatureCtx, sunriseFactor: 0.6);

        var (amStart, amEnd) = LocalRange(museumCtx, date, new TimeOnly(7, 0), new TimeOnly(8, 0));
        var (noonStart, noonEnd) = LocalRange(museumCtx, date, new TimeOnly(12, 0), new TimeOnly(13, 0));
        var (latePmStart, latePmEnd) = LocalRange(museumCtx, date, new TimeOnly(15, 15), new TimeOnly(15, 45));
        var (eveStart, eveEnd) = LocalRange(museumCtx, date, new TimeOnly(19, 30), new TimeOnly(20, 30));

        museumProvider.Factor(0, amStart, amEnd).Should().BeApproximately(1.0, 1e-4);
        museumProvider.Factor(0, noonStart, noonEnd).Should().BeApproximately(1.0, 1e-4);
        museumProvider.Factor(0, latePmStart, latePmEnd).Should().BeApproximately(1.0, 1e-4);
        museumProvider.Factor(0, eveStart, eveEnd).Should().BeApproximately(1.0, 1e-4);

        heritageProvider.Factor(0, amStart, amEnd).Should().BeApproximately(1.0, 1e-4);
        heritageProvider.Factor(0, noonStart, noonEnd).Should().BeApproximately(0.85, 1e-4);
        heritageProvider.Factor(0, latePmStart, latePmEnd).Should().BeApproximately(0.85, 1e-4);
        heritageProvider.Factor(0, eveStart, eveEnd).Should().BeApproximately(1.0, 1e-4);

        indoorNatureProvider.Factor(0, amStart, amEnd).Should().BeApproximately(1.10, 1e-4);
        indoorNatureProvider.Factor(0, noonStart, noonEnd).Should().BeApproximately(1.0, 1e-4);
        indoorNatureProvider.Factor(0, latePmStart, latePmEnd).Should().BeApproximately(1.0, 1e-4);
        indoorNatureProvider.Factor(0, eveStart, eveEnd).Should().BeApproximately(1.0, 1e-4);

        mixedNatureProvider.Factor(0, amStart, amEnd).Should().BeApproximately(1.10, 1e-4);
        mixedNatureProvider.Factor(0, noonStart, noonEnd).Should().BeApproximately(0.85, 1e-4);
        mixedNatureProvider.Factor(0, latePmStart, latePmEnd).Should().BeApproximately(0.85, 1e-4);
        mixedNatureProvider.Factor(0, eveStart, eveEnd).Should().BeApproximately(1.0, 1e-4);

        // Direct comparison against generic-only provider (no category profiles) across every 15-minute slot from 05:00 to 22:00.
        GenerationCandidate[] unprofiledCandidates =
        [
            museum,
            heritage,
            indoorNature,
            mixedNature,
            Candidate(24, "Thành Điện Hải", PoiCategoryNames.History, IndoorOutdoorType.Outdoor, hasShelter: false),
            Candidate(25, "Chợ Cồn", PoiCategoryNames.Shopping, IndoorOutdoorType.Indoor, hasShelter: true),
            Candidate(26, "Công viên Châu Á", PoiCategoryNames.Adventure, IndoorOutdoorType.Outdoor, hasShelter: false),
            Candidate(27, "Madame Lân", PoiCategoryNames.FoodAndDrink, IndoorOutdoorType.Mixed, hasShelter: true),
            Candidate(28, "Legacy Culture", PoiCategoryNames.Culture, IndoorOutdoorType.Outdoor, hasShelter: false),
        ];

        var genericOnlyOptions = new TimeFitOptions { CategoryProfiles = new Dictionary<string, CategoryTimeFitProfile>() };
        foreach (var cand in unprofiledCandidates)
        {
            var candCtx = CreateSingleCandidateContext(cand, WinterDayStartUtc);
            var profiledProvider = new RealTimeFitProvider(candCtx, sunriseFactor: 0.6);
            var genericProvider = new RealTimeFitProvider(candCtx, sunriseFactor: 0.6, genericOnlyOptions);

            for (var min = 0; min <= 960; min += 15)
            {
                profiledProvider.Factor(0, min, min + 60)
                    .Should().Be(genericProvider.Factor(0, min, min + 60),
                        $"unprofiled/non-outdoor POI '{cand.Name}' ({cand.CategoryName}/{cand.IndoorOutdoor}) must match generic rules at min={min}");
            }
        }
    }

    [Fact]
    public void Beach_AtSunsetAndSunrise_DoesNotStackGenericR1OrR4Bonuses()
    {
        // High scenic score + sunrise tag would previously trigger R1 (1.18), R2 (1.10), R4 (1.20).
        var beach = Candidate(
            30,
            "Bãi biển Mỹ Khê",
            PoiCategoryNames.Beach,
            IndoorOutdoorType.Outdoor,
            hasShelter: false,
            visitMinutes: 60,
            scenicScore: 9.5m,
            tags: ["sunrise", "bình minh"]);

        // 2026-12-06 Da Nang sunset ~17:15 -> [16:00, 17:00] sits inside BOTH Beach good [15:30, 18:00] and old R4 [15:45, 17:30].
        var winterCtx = CreateSingleCandidateContext(beach, WinterDayStartUtc);
        var winterProvider = new RealTimeFitProvider(winterCtx, sunriseFactor: 0.6);
        var (sunsetStart, sunsetEnd) = LocalRange(winterCtx, new DateOnly(2026, 12, 6), new TimeOnly(16, 0), new TimeOnly(17, 0));

        winterProvider.Factor(0, sunsetStart, sunsetEnd).Should().BeApproximately(
            1.15,
            1e-4,
            "Beach profile replaces R4 sunset window so factor is 1.15, never 1.15 * 1.20");

        // 2026-06-21 Da Nang sunrise ~05:16 -> [05:15, 06:15] sits inside BOTH Beach good [05:00, 08:30] and old R1 [04:31, 06:16].
        var summerCtx = CreateSingleCandidateContext(beach, SummerDayStartUtc);
        var summerProvider = new RealTimeFitProvider(summerCtx, sunriseFactor: 0.6);
        var (sunriseStart, sunriseEnd) = LocalRange(summerCtx, new DateOnly(2026, 6, 21), new TimeOnly(5, 15), new TimeOnly(6, 15));

        summerProvider.Factor(0, sunriseStart, sunriseEnd).Should().BeApproximately(
            1.15,
            1e-4,
            "Beach profile replaces R1 sunrise and R2 cool-morning windows so factor is 1.15");
    }

    [Fact]
    public void ProfiledNature_StillRetainsR6NightPenalty()
    {
        var nature = Candidate(31, "Đỉnh Bàn Cờ", PoiCategoryNames.Nature, IndoorOutdoorType.Outdoor, hasShelter: false, visitMinutes: 60);
        var ctx = CreateSingleCandidateContext(nature, WinterDayStartUtc, availableMinutes: 1080);
        var provider = new RealTimeFitProvider(ctx, sunriseFactor: 0.6);

        // 2026-12-06 Da Nang sunset ~17:15 -> R6 starts ~17:45; visit 19:30-20:30 must still get 0.30.
        var (nightStart, nightEnd) = LocalRange(ctx, new DateOnly(2026, 12, 6), new TimeOnly(19, 30), new TimeOnly(20, 30));
        provider.Factor(0, nightStart, nightEnd).Should().BeApproximately(0.30, 1e-4);
    }

    [Fact]
    public void UpperBounds_MaxFactorAndMaxFactorFrom_AlwaysDominateRealFactor_ForRandomProfiledPoisAndTimes()
    {
        var rng = new Random(20261205);
        string[] categories =
        [
            PoiCategoryNames.Beach,
            PoiCategoryNames.Nature,
            PoiCategoryNames.NaturalAttraction,
            PoiCategoryNames.Relaxation,
            PoiCategoryNames.Architecture,
            PoiCategoryNames.Heritage,
            PoiCategoryNames.Museum,
        ];
        IndoorOutdoorType[] indoorOutdoors = [IndoorOutdoorType.Outdoor, IndoorOutdoorType.Mixed, IndoorOutdoorType.Indoor];

        for (var trial = 0; trial < 25; trial++)
        {
            var startHour = rng.Next(5, 17);
            var startMinute = rng.Next(0, 4) * 15;
            var horizon = rng.Next(240, 961);
            var startUtc = new DateTimeOffset(2026, 12, 6, startHour, startMinute, 0, TimeSpan.FromHours(7)).ToUniversalTime();

            var candidates = new List<GenerationCandidate>();
            for (var i = 0; i < 6; i++)
            {
                var cat = categories[rng.Next(categories.Length)];
                var io = i < 4 ? IndoorOutdoorType.Outdoor : indoorOutdoors[rng.Next(indoorOutdoors.Length)];
                var duration = rng.Next(2, 13) * 15; // 30..180 min
                candidates.Add(Candidate(
                    i + 1,
                    $"POI {trial}-{i}",
                    cat,
                    io,
                    hasShelter: io != IndoorOutdoorType.Outdoor,
                    visitMinutes: duration,
                    scenicScore: rng.Next(5, 11)));
            }

            var input = new GenerationInput(
                StartAtUtc: startUtc,
                TimeZone: DanangTz,
                Start: new RoutePoint(16.069967m, 108.246066m),
                End: new RoutePoint(16.069967m, 108.246066m),
                AvailableMinutes: horizon,
                TransportMode: TransportMode.Motorbike,
                RestPreference: RestPreference.None,
                BudgetVnd: null,
                Candidates: candidates,
                MandatoryPoiIds: []);

            var n = candidates.Count + 2;
            var raw = new int[n, n];
            for (var r = 0; r < n; r++)
            {
                for (var c = 0; c < n; c++)
                {
                    raw[r, c] = r == c ? 0 : 10;
                }
            }

            var indices = candidates.Select((c, idx) => (c.Id, Index: idx + 1)).ToDictionary(x => x.Id, x => x.Index);
            var ctx = CspItinerarySolver.CreatePrimaryContext(input, RouteDurationMatrix.Create(raw), candidates, indices, new SchedulingGenerationOptions());
            var provider = new RealTimeFitProvider(ctx, sunriseFactor: 0.6);

            for (var v = 0; v < ctx.Nodes.Count; v++)
            {
                var maxFactor = provider.MaxFactor(v);
                var prevFrom = provider.MaxFactorFrom(v, 0);
                var visitMin = ctx.Nodes[v].VisitMinutes;

                maxFactor.Should().BeGreaterThanOrEqualTo(prevFrom - 1e-9);

                for (var t = 0; t <= horizon; t += 15)
                {
                    var boundFromT = provider.MaxFactorFrom(v, t);
                    boundFromT.Should().BeLessThanOrEqualTo(prevFrom + 1e-9, "MaxFactorFrom must be monotonically non-increasing");
                    prevFrom = boundFromT;

                    for (var sample = 0; sample < 8; sample++)
                    {
                        var start = rng.Next(t, horizon + 1);
                        var end = start + visitMin;
                        var factor = provider.Factor(v, start, end);

                        factor.Should().BeLessThanOrEqualTo(
                            boundFromT + 1e-9,
                            $"trial={trial} node={v} ({ctx.Nodes[v].Candidate.CategoryName}/{ctx.Nodes[v].Candidate.IndoorOutdoor}) t={t} start={start} end={end}");
                        factor.Should().BeLessThanOrEqualTo(
                            maxFactor + 1e-9,
                            $"MaxFactor must dominate Factor for trial={trial} node={v}");
                    }
                }
            }
        }
    }

    [Fact]
    public void SolverRepro_EightHourTripFrom0800_SixInterests_OptionalMyKhe_DoesNotPlaceBeachIn0900To1500()
    {
        // Mirrors M02 (08:00-16:00, 6 interests, Da Nang new taxonomy): 120-min beach cannot fit outside 09:00-15:00,
        // so the trip must either avoid 09:00-15:00 or omit the beach altogether.
        var (result, byId) = SolveDaNangBeachRepro(
            startLocalHour: 8,
            availableMinutes: 480,
            myKheVisitMinutes: 120,
            myKheMandatory: false,
            myKheBaseScore: 0.78m);

        result.Schedule.Should().NotBeNull();
        var beachVisits = ExtractBeachVisits(result.Schedule!, byId);
        output.WriteLine("Optional 08:00-16:00 stops: " + FormatStops(result.Schedule!, byId));

        foreach (var (_, arrivalLocal, departureLocal) in beachVisits)
        {
            OverlapMinutes(arrivalLocal, departureLocal, new TimeOnly(9, 0), new TimeOnly(15, 0))
                .Should().Be(0, $"beach visit {arrivalLocal:HH:mm}-{departureLocal:HH:mm} must not overlap 09:00-15:00");
        }
    }

    [Fact]
    public void SolverRepro_EightHourTripFrom0800_SixInterests_MandatoryShortBeach_SchedulesBefore0900()
    {
        // 8h trip from 08:00 with 6 interests and mandatory Mỹ Khê (45m, fits 08:10-08:55 before 09:00):
        // previously placed Công viên Biển Đông first and pushed Mỹ Khê into 09:08-09:53; now schedules Mỹ Khê before 09:00.
        var (result, byId) = SolveDaNangBeachRepro(
            startLocalHour: 8,
            availableMinutes: 480,
            myKheVisitMinutes: 45,
            myKheMandatory: true,
            myKheBaseScore: 0.68m);

        result.Schedule.Should().NotBeNull();
        var beachVisits = ExtractBeachVisits(result.Schedule!, byId);
        output.WriteLine("Mandatory 45m 08:00-16:00 stops: " + FormatStops(result.Schedule!, byId));

        beachVisits.Should().ContainSingle();
        var (_, arrivalLocal, departureLocal) = beachVisits[0];
        OverlapMinutes(arrivalLocal, departureLocal, new TimeOnly(9, 0), new TimeOnly(15, 0))
            .Should().Be(0, $"mandatory beach visit {arrivalLocal:HH:mm}-{departureLocal:HH:mm} fits before 09:00 and must not overlap 09:00-15:00");
    }

    [Fact]
    public void SolverRepro_TenHourTripFrom0800_SixInterests_MandatoryFullMyKhe_SchedulesInAfternoonGoodWindow()
    {
        // 10h trip from 08:00 (08:00-18:00, RestPreference.Auto as in production) with 6 interests and mandatory 120m Mỹ Khê:
        // must place Mỹ Khê in the afternoon good window. With the Culture & Museum cap of 1 the day before it is one
        // museum shorter, so the solver may start a few minutes early (14:56) rather than wait idle for 15:00.
        var (result, byId) = SolveDaNangBeachRepro(
            startLocalHour: 8,
            availableMinutes: 600,
            myKheVisitMinutes: 120,
            myKheMandatory: true,
            myKheBaseScore: 0.78m,
            restPreference: RestPreference.Auto);

        result.Schedule.Should().NotBeNull();
        var beachVisits = ExtractBeachVisits(result.Schedule!, byId);
        output.WriteLine("Mandatory 120m 08:00-18:00 stops: " + FormatStops(result.Schedule!, byId));

        beachVisits.Should().ContainSingle();
        var (_, arrivalLocal, departureLocal) = beachVisits[0];
        OverlapMinutes(arrivalLocal, departureLocal, new TimeOnly(9, 0), new TimeOnly(15, 0))
            .Should().BeLessThanOrEqualTo(5, $"mandatory 120m beach visit {arrivalLocal:HH:mm}-{departureLocal:HH:mm} must land in the afternoon, outside 09:00-15:00");
    }

    private static (CspResult Result, Dictionary<long, GenerationCandidate> ById) SolveDaNangBeachRepro(
        int startLocalHour,
        int availableMinutes,
        int myKheVisitMinutes,
        bool myKheMandatory,
        decimal myKheBaseScore,
        RestPreference restPreference = RestPreference.None)
    {
        // Sunday 2026-12-06 in Da Nang (+07:00), mirroring M02 / M17.
        var startUtc = new DateTimeOffset(2026, 12, 6, startLocalHour, 0, 0, TimeSpan.FromHours(7)).ToUniversalTime();
        GenerationOpeningHours[] sundayAllDay = [new((byte)DayOfWeek.Sunday, new TimeOnly(5, 0), new TimeOnly(22, 0))];

        GenerationCandidate[] candidates =
        [
            Candidate(1, "Bãi biển Mỹ Khê", PoiCategoryNames.Beach, IndoorOutdoorType.Outdoor, hasShelter: false, visitMinutes: myKheVisitMinutes, tags: ["nature", "relaxation", "sunrise"], baseScore: myKheBaseScore, hours: sundayAllDay),
            Candidate(2, "Công viên Biển Đông", PoiCategoryNames.Relaxation, IndoorOutdoorType.Outdoor, hasShelter: false, visitMinutes: 45, tags: ["beach", "nature", "photography"], baseScore: 0.72m, hours: sundayAllDay),
            Candidate(3, "Chùa Bửu Đài Sơn", PoiCategoryNames.Heritage, IndoorOutdoorType.Mixed, hasShelter: true, visitMinutes: 50, tags: ["architecture", "culture", "photography"], baseScore: 0.80m, hours: sundayAllDay),
            Candidate(4, "Đình làng Hải Châu", PoiCategoryNames.History, IndoorOutdoorType.Mixed, hasShelter: true, visitMinutes: 50, tags: ["architecture", "culture", "heritage"], baseScore: 0.79m, hours: sundayAllDay),
            Candidate(5, "Bảo tàng Đà Nẵng", PoiCategoryNames.Museum, IndoorOutdoorType.Indoor, hasShelter: true, visitMinutes: 75, tags: ["culture", "heritage", "history"], baseScore: 0.81m, hours: sundayAllDay),
            Candidate(6, "Công viên Chân núi Sơn Trà", PoiCategoryNames.Nature, IndoorOutdoorType.Outdoor, hasShelter: false, visitMinutes: 75, tags: ["adventure", "photography", "relaxation"], baseScore: 0.66m, hours: sundayAllDay),
            Candidate(7, "Bảo tàng Điêu khắc Chăm", PoiCategoryNames.Museum, IndoorOutdoorType.Indoor, hasShelter: true, visitMinutes: 90, tags: ["culture", "heritage", "history"], baseScore: 0.70m, hours: sundayAllDay),
        ];

        // 6 interests: Beach, Culture, Heritage, History, Museum, Nature (expanded per shipped TagToCategory).
        var loved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            PoiCategoryNames.Beach,
            PoiCategoryNames.Culture,
            PoiCategoryNames.Heritage,
            PoiCategoryNames.History,
            PoiCategoryNames.Museum,
            PoiCategoryNames.Nature,
            PoiCategoryNames.NaturalAttraction,
            PoiCategoryNames.Architecture,
            PoiCategoryNames.Relaxation,
        };

        var input = new GenerationInput(
            StartAtUtc: startUtc,
            TimeZone: DanangTz,
            Start: new RoutePoint(16.069967m, 108.246066m),
            End: new RoutePoint(16.069967m, 108.246066m),
            AvailableMinutes: availableMinutes,
            TransportMode: TransportMode.Motorbike,
            RestPreference: restPreference,
            BudgetVnd: null,
            Candidates: candidates,
            MandatoryPoiIds: myKheMandatory ? [1L] : [],
            LovedCategories: loved);

        // Matrix: 0=Start(MyKhe), 1=MyKhe, 2=BienDong, 3=ChuaBuuDaiSon, 4=DinhHaiChau, 5=BTĐN, 6=SonTra, 7=BTCham, 8=End(MyKhe)
        var raw = new int[candidates.Length + 2, candidates.Length + 2];
        for (var i = 0; i < raw.GetLength(0); i++)
        {
            for (var j = 0; j < raw.GetLength(1); j++)
            {
                raw[i, j] = i == j ? 0 : 6;
            }
        }

        // Start/End right next to Mỹ Khê (1) and Công viên Biển Đông (2).
        raw[0, 1] = raw[1, 0] = raw[1, 8] = raw[8, 1] = 1;
        raw[0, 2] = raw[2, 0] = raw[2, 8] = raw[8, 2] = 1;
        raw[1, 2] = raw[2, 1] = 2;

        var matrix = RouteDurationMatrix.Create(raw);
        var indices = candidates.Select((c, idx) => (c.Id, Index: idx + 1)).ToDictionary(x => x.Id, x => x.Index);
        var personalParams = new PersonalParams(
            LambdaPerMin: 0.012,
            Mu: 0.005,
            MaxStopsPerDay: 5,
            MaxDailyEffort: 300,
            RestAfterMin: 120,
            MaxConsecutiveOutdoor: 3,
            SunriseFactor: 0.6,
            GammaDefault: 0.60,
            GammaLoved: 0.75,
            LovedCategories: loved,
            RhoOutdoor: 0.25,
            RhoRest: 0.0,
            RhoStops: 0.60,
            RhoEffortPerHour: 0.05,
            ConfigVersion: "test-timewin-repro");

        var weighted = new WeightedRequestInputs(
            candidates.ToDictionary(c => c.Id, c => (double)c.EffectiveDesirabilityScore!.Value),
            personalParams,
            new RealTimeFitProviderFactory(personalParams));

        var genOptions = new SchedulingGenerationOptions
        {
            TransitionBufferMinutes = 10,
            FinalReturnBufferMinutes = 15,
        };
        var solver = new CspItinerarySolver(
            new ItineraryScheduleEvaluator(genOptions),
            genOptions,
            new CspOptions { Mode = ObjectiveMode.WeightedUtility, WeightedMaxNodes = 50_000 });

        var result = solver.Solve(input, matrix, candidates, indices, initialIncumbent: null, weighted: weighted);
        return (result, candidates.ToDictionary(c => c.Id));
    }

    private static List<(string Name, TimeOnly Arrival, TimeOnly Departure)> ExtractBeachVisits(
        EvaluatedItinerarySchedule schedule,
        IReadOnlyDictionary<long, GenerationCandidate> byId) =>
        schedule.Plan.Items
            .Where(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId.HasValue
                && string.Equals(byId[item.PointOfInterestId.Value].CategoryName, PoiCategoryNames.Beach, StringComparison.OrdinalIgnoreCase))
            .Select(item =>
            {
                var arr = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.PlannedArrivalUtc, DanangTz).DateTime);
                var dep = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.PlannedDepartureUtc, DanangTz).DateTime);
                return (byId[item.PointOfInterestId!.Value].Name, arr, dep);
            })
            .ToList();

    private static int OverlapMinutes(TimeOnly start, TimeOnly end, TimeOnly windowStart, TimeOnly windowEnd)
    {
        var lo = start > windowStart ? start : windowStart;
        var hi = end < windowEnd ? end : windowEnd;
        return hi > lo ? (int)(hi - lo).TotalMinutes : 0;
    }

    private static string FormatStops(
        EvaluatedItinerarySchedule schedule,
        IReadOnlyDictionary<long, GenerationCandidate> byId) =>
        string.Join(" -> ", schedule.Plan.Items
            .Where(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId.HasValue)
            .OrderBy(item => item.SequenceNo)
            .Select(item =>
            {
                var arr = TimeZoneInfo.ConvertTime(item.PlannedArrivalUtc, DanangTz);
                var dep = TimeZoneInfo.ConvertTime(item.PlannedDepartureUtc, DanangTz);
                return $"{arr:HH:mm}-{dep:HH:mm} {byId[item.PointOfInterestId!.Value].Name}";
            }));
}