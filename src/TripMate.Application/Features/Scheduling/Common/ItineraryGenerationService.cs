using System.Globalization;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Routing;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Common;

public sealed class ItineraryGenerationService(
    IRouteDurationProvider routeDurationProvider,
    SchedulingGenerationOptions? options = null,
    ItineraryScheduleEvaluator? evaluator = null,
    OptionalRouteOptimizer? optimizer = null,
    GeneratedItineraryInvariantValidator? validator = null)
{
    private const string ConstraintsInfeasible = "planning.constraints_infeasible";
    private readonly SchedulingGenerationOptions _options = options ?? new SchedulingGenerationOptions();
    private readonly ItineraryScheduleEvaluator _evaluator = evaluator ?? new ItineraryScheduleEvaluator(options);
    private readonly OptionalRouteOptimizer _optimizer = optimizer ?? new OptionalRouteOptimizer(evaluator ?? new ItineraryScheduleEvaluator(options), options);
    private readonly GeneratedItineraryInvariantValidator _validator = validator ?? new GeneratedItineraryInvariantValidator(options);

    internal Action<OptimizationResult>? OnOptimizationCompleted { get; init; }

    /// <summary>Test seam passed to <see cref="CspItinerarySolver.BeforeEvaluation"/>. Production does not set it.</summary>
    internal Action<CancellationToken>? CspBeforeEvaluation { get; init; }

    /// <summary>False for what-if runs, so that solver metrics and logs count only real generations.</summary>
    private bool RecordsDiagnostics { get; init; } = true;

    /// <summary>A service for what-if runs: <see cref="SchedulingGenerationOptions.ForTrialRuns"/>, nothing recorded.</summary>
    internal static ItineraryGenerationService ForTrialRuns(
        IRouteDurationProvider routeDurationProvider,
        SchedulingGenerationOptions options) =>
        new(routeDurationProvider, options.ForTrialRuns()) { RecordsDiagnostics = false };

    public Task<Result<GeneratedItineraryPlan>> GenerateAsync(
        GenerationInput input,
        CancellationToken cancellationToken = default) =>
        GenerateAsync(input, weighted: null, cancellationToken);

    public async Task<Result<GeneratedItineraryPlan>> GenerateAsync(
        GenerationInput input,
        WeightedRequestInputs? weighted,
        CancellationToken cancellationToken = default)
    {
        // A place the system suggests as a rest stop costs more time than a free rest (a detour and a transition
        // buffer). The places the traveler chose come first: when they only fail to fit because of such a place, they are
        // planned with a free rest instead, which is what the preview checked.
        var withoutSuggestedRestPlaces = input.Candidates
            .Where(candidate => input.MandatoryPoiIds.Contains(candidate.Id)
                || !ItineraryScheduleEvaluator.IsRestOnlyCandidate(candidate))
            .ToArray();
        var canRetry = input.MandatoryPoiIds.Count > 0 && withoutSuggestedRestPlaces.Length < input.Candidates.Count;
        var routing = canRetry ? new MemoizingRouteDurationProvider(routeDurationProvider) : routeDurationProvider;
        var attempt = new SolveAttempt { RetriesWhenNoFit = canRetry };
        var result = await SolveAsync(input, weighted, routing, attempt, cancellationToken);

        // Only a solver that ran and found no fit is retried, and only when a rescue is possible (the memo exists).
        // Failures before the solver (invalid request, unknown cost, unroutable places), a time-limit failure and a plain
        // no-fit request behave exactly as without the retry: same error, same routing calls. The first attempt already
        // fetched the matrix, so reading it from the memo is not a new routing call.
        if (result.IsSuccess || !canRetry || !attempt.SolverFoundNoFit)
        {
            return result;
        }

        RoutePoint[] points = [input.Start, .. input.Candidates.Select(candidate => candidate.Location), input.End];
        var matrix = await routing.GetMatrixAsync(points, input.TransportMode, cancellationToken);
        var retryInput = input with { Candidates = withoutSuggestedRestPlaces };
        return await SolveAsync(
            retryInput,
            weighted,
            new SubsetRouteDurationProvider(points, matrix),
            new SolveAttempt(),
            cancellationToken);
    }

    /// <summary>
    /// What one pass of <see cref="SolveAsync"/> reports back. When a retry follows a no-fit result, that first result is
    /// not recorded, so a generation still records one solver outcome.
    /// </summary>
    private sealed class SolveAttempt
    {
        public bool RetriesWhenNoFit { get; init; }

        public bool SolverFoundNoFit { get; set; }
    }

    private async Task<Result<GeneratedItineraryPlan>> SolveAsync(
        GenerationInput input,
        WeightedRequestInputs? weighted,
        IRouteDurationProvider routing,
        SolveAttempt attempt,
        CancellationToken cancellationToken)
    {
        if (HasInvalidRequestConstraints(input))
        {
            return Infeasible(SchedulingMessages.InvalidRequest);
        }

        if (!TryBuildCandidateMap(input.Candidates, out var candidatesById)
            || input.MandatoryPoiIds.Any(id => !candidatesById.ContainsKey(id)))
        {
            return Infeasible(SchedulingMessages.ChosenPlaceUnavailable);
        }

        // A chosen place of unknown price is planned and not counted (UC-10 D4).
        var mandatoryCandidates = input.MandatoryPoiIds
            .Select(id => candidatesById[id])
            .ToArray();

        var routePoints = new List<RoutePoint> { input.Start };
        routePoints.AddRange(input.Candidates.Select(candidate => candidate.Location));
        routePoints.Add(input.End);
        var matrix = await routing.GetMatrixAsync(
            routePoints,
            input.TransportMode,
            cancellationToken);
        if (matrix.PointCount != routePoints.Count)
        {
            throw new InvalidOperationException("Route provider returned a matrix with an unexpected size.");
        }

        if (!TryKeepRoutableCandidates(input, matrix, input.MandatoryPoiIds, out input, out matrix, out var unroutable))
        {
            return Infeasible(unroutable!);
        }

        var matrixCandidates = input.Candidates.ToArray();
        var candidateMatrixIndices = BuildCandidateMatrixIndices(matrixCandidates);

        OptimizationResult? alternativeResult = null;
        CspStatistics? cspStatistics = null;
        var outcome = SchedulingSolverOutcomes.Heuristic;

        // R4: tắt tối ưu tuyến thì bỏ qua SolverMode, chạy đúng đường không tối ưu của OptionalRouteOptimizer.
        var solverMode = _options.EnableOptionalRouteOptimization ? _options.SolverMode : SchedulingSolverMode.Heuristic;
        var objectiveMode = solverMode == SchedulingSolverMode.Csp ? _options.Csp.Mode.ToString() : null;
        if (solverMode == SchedulingSolverMode.Csp)
        {
            // R1a: lịch heuristic là incumbent ban đầu của CSP, nên kết quả CSP không bao giờ kém nó theo product rule.
            // Nó cũng là lưới an toàn khi CSP không trả về lịch: CSP không mô hình hóa điểm nghỉ, nên bật CSP không bao
            // giờ làm mất một lịch trình mà hệ thống trước đây tìm được.
            var heuristic = _optimizer.Optimize(
                input,
                mandatoryCandidates,
                matrix,
                matrixCandidates,
                candidateMatrixIndices,
                cancellationToken);
            var csp = new CspItinerarySolver(_evaluator, _options) { BeforeEvaluation = CspBeforeEvaluation }.Solve(
                input,
                matrix,
                matrixCandidates,
                candidateMatrixIndices,
                heuristic?.Schedule,
                weighted,
                cancellationToken);
            cspStatistics = csp.Statistics;

            if (csp.Statistics.TimeLimitReached)
            {
                // R5: lưới an toàn thời gian bị chạm thì CSP đã bỏ kết quả dở dang. Trả lịch ban đầu của lần tìm kiếm,
                // dựng trước khi tìm kiếm nên không phụ thuộc lúc dừng: lịch heuristic, hoặc ở chế độ Weighted là lịch tốt
                // hơn theo J giữa heuristic và lịch tham lam (ADR-002, G4a).
                var fallback = csp.TimeLimitFallback ?? heuristic?.Schedule;
                if (fallback is null)
                {
                    // The discarded CSP result may have held a plan, so this is not proof of infeasibility (ADR-002, G2).
                    RecordOutcome(solverMode, SchedulingSolverOutcomes.CspTimeLimitWithoutPlan, cspStatistics, objectiveMode);
                    return Result.Failure<GeneratedItineraryPlan>(
                        SchedulingErrorCodes.GenerationTimedOut,
                        SchedulingMessages.GenerationTimedOut);
                }

                if (heuristic is not null && ReferenceEquals(fallback, heuristic.Schedule))
                {
                    alternativeResult = heuristic;
                    outcome = SchedulingSolverOutcomes.HeuristicFallbackCspTimeLimit;
                }
                else
                {
                    alternativeResult = new OptimizationResult(
                        fallback,
                        heuristic?.Schedule ?? fallback,
                        EvaluationsCount: csp.Statistics.EvaluatorCalls,
                        SeedCount: 1,
                        ReconsideredAdmissionsCount: 0,
                        TwoOptMovesCount: 0,
                        RelocateMovesCount: 0,
                        BudgetExhausted: true,
                        ElapsedOptimization: csp.Statistics.Elapsed);
                    outcome = SchedulingSolverOutcomes.WeightedGreedyFallbackCspTimeLimit;
                }
            }
            else if (csp.Schedule is not null)
            {
                alternativeResult = ToOptimizationResult(csp, heuristic);
                outcome = SchedulingSolverOutcomes.Csp;
            }
            else if (heuristic is not null)
            {
                alternativeResult = heuristic;
                outcome = csp.ProvedInfeasible
                    ? SchedulingSolverOutcomes.HeuristicFallbackCspProvedInfeasible
                    : csp.Statistics.SolutionsFound > 0
                        ? SchedulingSolverOutcomes.HeuristicFallbackCspNoValidCandidate
                        : SchedulingSolverOutcomes.HeuristicFallbackCspSearchLimit;
            }
            else
            {
                attempt.SolverFoundNoFit = true;
                RecordOutcome(solverMode, SchedulingSolverOutcomes.Infeasible, cspStatistics, objectiveMode, !attempt.RetriesWhenNoFit);
                return Infeasible(input.MandatoryPoiIds.Count == 0
                    ? DescribeOpenRequestInfeasibility(input, matrix, candidateMatrixIndices)
                    : csp.ProvedInfeasible
                        ? DescribeCspInfeasibility(csp, candidatesById)
                        : SchedulingMessages.ChosenPlacesDoNotFit);
            }
        }
        else if (solverMode == SchedulingSolverMode.MiniRouting)
        {
            alternativeResult = TrySolveWithMiniRouting(
                input,
                matrix,
                matrixCandidates,
                candidateMatrixIndices,
                cancellationToken);
            outcome = alternativeResult is not null
                ? SchedulingSolverOutcomes.MiniRouting
                : SchedulingSolverOutcomes.HeuristicFallbackMiniRouting;
        }

        var optimizationResult = alternativeResult
            ?? _optimizer.Optimize(
                input,
                mandatoryCandidates,
                matrix,
                matrixCandidates,
                candidateMatrixIndices,
                cancellationToken);

        if (optimizationResult is null)
        {
            attempt.SolverFoundNoFit = true;
            RecordOutcome(solverMode, SchedulingSolverOutcomes.Infeasible, cspStatistics, objectiveMode, !attempt.RetriesWhenNoFit);
            return Infeasible(input.MandatoryPoiIds.Count == 0
                ? DescribeOpenRequestInfeasibility(input, matrix, candidateMatrixIndices)
                : SchedulingMessages.ChosenPlacesDoNotFit);
        }

        OnOptimizationCompleted?.Invoke(optimizationResult);

        _validator.Validate(input, matrix, matrixCandidates, optimizationResult.Schedule.Plan);
        if (cspStatistics is not null && outcome != SchedulingSolverOutcomes.Csp && outcome != SchedulingSolverOutcomes.WeightedGreedyFallbackCspTimeLimit)
        {
            cspStatistics.DiversityCapLevel = ResolveEffectiveDiversityCapLevel(
                input,
                matrix,
                matrixCandidates,
                candidateMatrixIndices,
                weighted,
                optimizationResult.Schedule.VisitPoiIds);
        }

        RecordOutcome(solverMode, outcome, cspStatistics, objectiveMode);

        var finalPlan = optimizationResult.Schedule.Plan with
        {
            Provenance = new SchedulingProvenance(
                outcome,
                objectiveMode,
                cspStatistics?.SearchCompleted,
                DiversityCapLevel: cspStatistics?.DiversityCapLevel),
        };
        if (_options.Csp.Mode == ObjectiveMode.WeightedUtility && weighted is not null)
        {
            var ctx = RoutingContext.Create(input, matrix, matrixCandidates, candidateMatrixIndices, _options, _options.MiniRouting);
            var objInputs = ObjectiveKernelFactory.BuildWeightedInputs(ctx, weighted);
            if (!finalPlan.ModelObjective.HasValue)
            {
                finalPlan = finalPlan with { ModelObjective = ObjectiveCalculator.Evaluate(objInputs, ctx, optimizationResult.Schedule) };
            }

            // G5: after validation, because the invariant validator pins the solver's reason codes.
            finalPlan = PersonalizedVisitReasons.Apply(finalPlan, ctx, objInputs);
        }

        // CSP không có lịch gốc để so sánh và không có bước "cải thiện": số liệu của nó nằm trong
        // SchedulingSolverOutcome. Ghi activity OptionalRouteOptimization ở đây chỉ cho ra các bộ đếm luôn bằng 0.
        if (outcome == SchedulingSolverOutcomes.Csp || !RecordsDiagnostics)
        {
            return Result.Success(finalPlan);
        }

        var baselineOptionalCount = optimizationResult.BaselineSchedule.VisitPoiIds.Count(id => !input.MandatoryPoiIds.Contains(id));
        var finalOptionalCount = optimizationResult.Schedule.VisitPoiIds.Count(id => !input.MandatoryPoiIds.Contains(id));

        RouteOptimizationDiagnostics.RecordOptimization(
            enabled: _options.EnableOptionalRouteOptimization,
            baselineOptionalCount: baselineOptionalCount,
            finalOptionalCount: finalOptionalCount,
            baselineTravelMinutes: optimizationResult.BaselineSchedule.TotalMatrixTravelMinutes,
            finalTravelMinutes: optimizationResult.Schedule.TotalMatrixTravelMinutes,
            evaluationsCount: optimizationResult.EvaluationsCount,
            seedCount: optimizationResult.SeedCount,
            reconsideredAdmissionsCount: optimizationResult.ReconsideredAdmissionsCount,
            twoOptMovesCount: optimizationResult.TwoOptMovesCount,
            relocateMovesCount: optimizationResult.RelocateMovesCount,
            budgetExhausted: optimizationResult.BudgetExhausted,
            elapsedOptimization: optimizationResult.ElapsedOptimization);

        return Result.Success(finalPlan);
    }

    public async Task<Result<GeneratedItineraryPlan>> GenerateFixedOrderAsync(
        GenerationInput input,
        IReadOnlyList<long> orderedVisitPoiIds,
        CancellationToken cancellationToken)
    {
        if (HasInvalidRequestConstraints(input))
        {
            return Infeasible(SchedulingMessages.InvalidRequest);
        }

        if (orderedVisitPoiIds.Count == 0
            || orderedVisitPoiIds.Distinct().Count() != orderedVisitPoiIds.Count)
        {
            return Infeasible(SchedulingMessages.NoDistinctVisit);
        }

        if (!TryBuildCandidateMap(input.Candidates, out var candidates)
            || orderedVisitPoiIds.Any(id => !candidates.ContainsKey(id)))
        {
            return Infeasible(SchedulingMessages.ChosenPlaceUnavailable);
        }

        if (input.MandatoryPoiIds.Any(id => !orderedVisitPoiIds.Contains(id)))
        {
            return Infeasible(SchedulingMessages.ChosenPlaceCannotBeRemoved);
        }

        var matrixCandidates = input.Candidates.ToArray();
        var routePoints = new List<RoutePoint> { input.Start };
        routePoints.AddRange(matrixCandidates.Select(candidate => candidate.Location));
        routePoints.Add(input.End);
        var matrix = await routeDurationProvider.GetMatrixAsync(
            routePoints,
            input.TransportMode,
            cancellationToken);
        if (matrix.PointCount != routePoints.Count)
        {
            throw new InvalidOperationException("Route provider returned a matrix with an unexpected size.");
        }

        if (!TryKeepRoutableCandidates(input, matrix, orderedVisitPoiIds, out input, out matrix, out var unroutable))
        {
            return Infeasible(unroutable!);
        }

        matrixCandidates = input.Candidates.ToArray();
        var candidateMatrixIndices = BuildCandidateMatrixIndices(matrixCandidates);
        var orderedCandidates = orderedVisitPoiIds.Select(id => candidates[id]).ToArray();
        var schedule = _evaluator.Evaluate(
            input,
            orderedCandidates,
            matrix,
            matrixCandidates,
            candidateMatrixIndices,
            cancellationToken);

        if (schedule is null)
        {
            return Infeasible(SchedulingMessages.VisitOrderDoesNotFit);
        }

        _validator.Validate(input, matrix, matrixCandidates, schedule.Plan);
        return Result.Success(schedule.Plan);
    }

    /// <param name="recorded">False for a failure that another attempt will follow, so one run records one outcome.</param>
    private void RecordOutcome(
        SchedulingSolverMode mode,
        string outcome,
        CspStatistics? csp,
        string? objectiveMode,
        bool recorded = true)
    {
        if (RecordsDiagnostics && recorded)
        {
            SchedulingSolverDiagnostics.RecordOutcome(mode, outcome, csp, objectiveMode);
        }
    }

    /// <summary>
    /// Chạy <see cref="MiniRoutingSolver"/> (bên gọi chỉ gọi khi chế độ hiệu lực là
    /// <see cref="SchedulingSolverMode.MiniRouting"/>). Trả về null để bên gọi dùng
    /// <see cref="OptionalRouteOptimizer"/> khi bộ giải không tìm được lời giải.
    /// </summary>
    private OptimizationResult? TrySolveWithMiniRouting(
        GenerationInput input,
        RouteDurationMatrix matrix,
        IReadOnlyList<GenerationCandidate> matrixCandidates,
        IReadOnlyDictionary<long, int> candidateMatrixIndices,
        CancellationToken cancellationToken)
    {
        var result = new MiniRoutingSolver(_evaluator, _options, _options.MiniRouting).Solve(
            input,
            matrix,
            matrixCandidates,
            candidateMatrixIndices,
            cancellationToken);

        if (result is null)
        {
            return null;
        }

        var moves = result.Statistics.AcceptedMoves;
        return new OptimizationResult(
            result.Schedule,
            result.InitialSchedule,
            EvaluationsCount: result.Statistics.MovesEvaluated,
            SeedCount: 1,
            ReconsideredAdmissionsCount: moves.GetValueOrDefault(RoutingMoveKind.InsertOptional),
            TwoOptMovesCount: moves.GetValueOrDefault(RoutingMoveKind.TwoOpt),
            RelocateMovesCount: moves.GetValueOrDefault(RoutingMoveKind.Relocate)
                + moves.GetValueOrDefault(RoutingMoveKind.OrOpt)
                + moves.GetValueOrDefault(RoutingMoveKind.Exchange),
            BudgetExhausted: result.Statistics.TimeLimitReached,
            ElapsedOptimization: result.Statistics.Elapsed);
    }

    private DiversityCapLevel ResolveEffectiveDiversityCapLevel(
        GenerationInput input,
        RouteDurationMatrix matrix,
        IReadOnlyList<GenerationCandidate> matrixCandidates,
        IReadOnlyDictionary<long, int> candidateMatrixIndices,
        WeightedRequestInputs? weighted,
        IReadOnlyList<long> visitPoiIds)
    {
        var ctx = RoutingContext.Create(input, matrix, matrixCandidates, candidateMatrixIndices, _options, _options.MiniRouting);
        var lovedCategories = weighted?.Params.LovedCategories ?? input.LovedCategories;
        if (ctx.SatisfiesDiversityCaps(ctx.BuildDiversityGroupCaps(lovedCategories, DiversityCapLevel.Personalized, _options.DiversityCaps), visitPoiIds))
        {
            return DiversityCapLevel.Personalized;
        }

        if (ctx.SatisfiesDiversityCaps(ctx.BuildDiversityGroupCaps(lovedCategories, DiversityCapLevel.Relaxed, _options.DiversityCaps), visitPoiIds))
        {
            return DiversityCapLevel.Relaxed;
        }

        return DiversityCapLevel.Off;
    }

    private static OptimizationResult ToOptimizationResult(CspResult result, OptimizationResult? heuristic)
    {
        var stats = result.Statistics;
        return new OptimizationResult(
            result.Schedule!,
            heuristic?.Schedule ?? result.Schedule!,
            EvaluationsCount: stats.EvaluatorCalls,
            SeedCount: 1,
            ReconsideredAdmissionsCount: 0,
            TwoOptMovesCount: 0,
            RelocateMovesCount: 0,
            BudgetExhausted: !stats.SearchCompleted,
            ElapsedOptimization: stats.Elapsed);
    }

    /// <summary>
    /// CSP đã duyệt hết cây mà không có lời giải: nêu tên các điểm bắt buộc bị forward checking loại
    /// nhiều nhất, để người dùng biết nên bỏ hoặc đổi điểm nào.
    /// </summary>
    private static string DescribeCspInfeasibility(
        CspResult result,
        IReadOnlyDictionary<long, GenerationCandidate> candidatesById)
    {
        var names = result.ConflictingMandatoryPoiIds
            .Where(candidatesById.ContainsKey)
            .Select(id => candidatesById[id].Name)
            .ToArray();

        return names.Length == 0
            ? SchedulingMessages.ChosenPlacesDoNotFit
            : $"{SchedulingMessages.ChosenPlacesDoNotFit} Vướng nhất: {string.Join(", ", names)}.";
    }

    /// <summary>
    /// UC-10 D6: why no plan fits when the traveler chose no place, from the input and the matrix already fetched (no
    /// routing call, no solver run). In order: every place is closed that day or during the window, the budget is below
    /// every known ticket or no price is known, even the nearest place needs a longer window; otherwise a neutral sentence.
    /// </summary>
    private string DescribeOpenRequestInfeasibility(
        GenerationInput input,
        RouteDurationMatrix matrix,
        IReadOnlyDictionary<long, int> candidateMatrixIndices)
    {
        var places = input.Candidates
            .Where(candidate => !ItineraryScheduleEvaluator.IsRestOnlyCandidate(candidate))
            .ToArray();
        if (places.Length == 0)
        {
            return SchedulingMessages.NoFittingPlan;
        }

        var localStart = TimeZoneInfo.ConvertTime(input.StartAtUtc, input.TimeZone).DateTime;
        var localEnd = TimeZoneInfo.ConvertTime(input.StartAtUtc.AddMinutes(input.AvailableMinutes), input.TimeZone).DateTime;
        var date = localStart.Date;
        var openThatDay = places
            .Select(place => (Place: place, Hours: place.OpeningHours.FirstOrDefault(hours => hours.DayOfWeek == (byte)date.DayOfWeek)))
            .Where(entry => entry.Hours is not null)
            .Select(entry => (
                entry.Place,
                Opens: date + entry.Hours!.OpenTime.ToTimeSpan(),
                Closes: date + entry.Hours.CloseTime.ToTimeSpan()))
            .ToArray();
        if (openThatDay.Length == 0)
        {
            return SchedulingMessages.NoPlaceOpenThatDay;
        }

        // A day plan keeps its stops on the start date (UC-10 D1).
        var lastStopEnd = localEnd.Date > date ? date.AddDays(1) : localEnd;
        var anyFits = openThatDay.Any(entry =>
        {
            var from = entry.Opens > localStart ? entry.Opens : localStart;
            var until = entry.Closes < lastStopEnd ? entry.Closes : lastStopEnd;
            return (until - from).TotalMinutes >= entry.Place.VisitDurationMinutes;
        });
        if (!anyFits)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                SchedulingMessages.NoPlaceOpenInWindowFormat,
                openThatDay.Min(entry => entry.Opens),
                openThatDay.Max(entry => entry.Closes));
        }

        if (input.BudgetVnd is { } budget)
        {
            var knownPrices = places
                .Where(place => place.EstimatedVisitCost.HasValue)
                .Select(place => place.EstimatedVisitCost!.Value)
                .ToArray();
            if (knownPrices.Length == 0)
            {
                return SchedulingMessages.BudgetWithoutKnownPrices;
            }

            if (knownPrices.All(price => price > budget))
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    SchedulingMessages.BudgetBelowCheapestFormat,
                    knownPrices.Min().ToString("N0", VietnameseCulture));
            }
        }

        var nearestNeeds = places.Min(place =>
        {
            var index = candidateMatrixIndices[place.Id];
            var arrival = input.StartAtUtc.AddMinutes(_evaluator.MinutesWithBuffer(matrix, 0, index, input.StartAtUtc, input));
            var departure = arrival.AddMinutes(place.VisitDurationMinutes);
            return (departure - input.StartAtUtc).TotalMinutes
                + _evaluator.ReturnMinutesWithBuffer(matrix, index, departure, input);
        });
        if (nearestNeeds > input.AvailableMinutes)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                SchedulingMessages.WindowTooShortFormat,
                (int)Math.Ceiling(nearestNeeds / RefusalStepMinutes) * (int)RefusalStepMinutes);
        }

        return SchedulingMessages.NoFittingPlan;
    }

    private const double RefusalStepMinutes = 15;

    private static readonly CultureInfo VietnameseCulture = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>
    /// Drops candidates the route provider could not reach (e.g. a mountain-top POI with no road), so one
    /// such place does not fail the whole itinerary. Places in <paramref name="requiredPoiIds"/> cannot be
    /// dropped: if one is unreachable the request is infeasible and the message names it.
    /// Matrix layout: 0 = start, 1..n = candidates, n + 1 = end.
    /// </summary>
    private static bool TryKeepRoutableCandidates(
        GenerationInput input,
        RouteDurationMatrix matrix,
        IReadOnlyCollection<long> requiredPoiIds,
        out GenerationInput routableInput,
        out RouteDurationMatrix routableMatrix,
        out string? failure)
    {
        routableInput = input;
        routableMatrix = matrix;
        failure = null;
        if (!matrix.HasUnreachablePairs)
        {
            return true;
        }

        var candidates = input.Candidates.ToArray();
        var endIndex = candidates.Length + 1;
        if (!matrix.IsReachable(0, endIndex))
        {
            failure = "Không có đường bộ từ điểm xuất phát tới điểm kết thúc.";
            return false;
        }

        var kept = Enumerable.Range(1, candidates.Length)
            .Where(index => matrix.IsReachable(0, index) && matrix.IsReachable(index, endIndex))
            .ToList();

        // Places cut off from each other (e.g. an island and the mainland): drop the one with the most
        // missing routes, never a required place while an optional one can go instead.
        while (true)
        {
            var worst = kept
                .Select(index => new
                {
                    Index = index,
                    Missing = kept.Count(other => !matrix.IsReachable(index, other) || !matrix.IsReachable(other, index)),
                    Required = requiredPoiIds.Contains(candidates[index - 1].Id),
                })
                .Where(entry => entry.Missing > 0)
                .OrderBy(entry => entry.Required)
                .ThenByDescending(entry => entry.Missing)
                .ThenByDescending(entry => entry.Index)
                .FirstOrDefault();
            if (worst is null)
            {
                break;
            }

            kept.Remove(worst.Index);
        }

        var keptIds = kept.Select(index => candidates[index - 1].Id).ToHashSet();
        var unreachableRequired = candidates
            .Where(candidate => requiredPoiIds.Contains(candidate.Id) && !keptIds.Contains(candidate.Id))
            .Select(candidate => candidate.Name)
            .ToArray();
        if (unreachableRequired.Length > 0)
        {
            failure = $"Không có đường bộ tới {string.Join(", ", unreachableRequired)}. Vui lòng chọn địa điểm khác.";
            return false;
        }

        routableInput = input with { Candidates = kept.Select(index => candidates[index - 1]).ToArray() };
        routableMatrix = matrix.Select([0, .. kept, endIndex]);
        return true;
    }

    private static bool HasInvalidRequestConstraints(GenerationInput input) =>
        input.AvailableMinutes is < SchedulingRequest.MinAvailableMinutes or > SchedulingRequest.MaxAvailableMinutes
        || input.BudgetVnd is <= 0
        || input.MandatoryPoiIds.Count > 6
        || input.MandatoryPoiIds.Distinct().Count() != input.MandatoryPoiIds.Count;

    private static Dictionary<long, int> BuildCandidateMatrixIndices(IReadOnlyList<GenerationCandidate> candidates)
    {
        var map = new Dictionary<long, int>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            map[candidates[i].Id] = i + 1;
        }

        return map;
    }

    private static bool TryBuildCandidateMap(
        IReadOnlyCollection<GenerationCandidate> candidates,
        out Dictionary<long, GenerationCandidate> candidateMap)
    {
        candidateMap = new Dictionary<long, GenerationCandidate>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (!candidateMap.TryAdd(candidate.Id, candidate))
            {
                candidateMap = null!;
                return false;
            }
        }

        return true;
    }

    private static Result<GeneratedItineraryPlan> Infeasible(string message) =>
        Result.Failure<GeneratedItineraryPlan>(ConstraintsInfeasible, message);
}