using System.Collections.Frozen;
using System.Diagnostics;

using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Geo;
using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Scheduling.Personalization;

internal sealed record PoiRankingInput(
    long TravelerUserId,
    IReadOnlyCollection<string> PreferenceTokens,
    IReadOnlyCollection<PoiRankingInputCandidate> Candidates);

internal sealed record PoiRankingInputCandidate(
    long PoiId,
    int CategoryId,
    string Name,
    string CategoryName,
    IReadOnlyCollection<string> TagNames,
    decimal? ScenicScore,
    decimal? PhotoRating,
    decimal ExplorationDistanceForRanking,
    decimal? EstimatedVisitCostForRanking)
{
    /// <summary>The ranking view of a POI, shared by create and regenerate so both rank the same way.</summary>
    internal static PoiRankingInputCandidate From(
        PointOfInterest poi,
        decimal explorationLatitude,
        decimal explorationLongitude) =>
        new(
            poi.Id,
            poi.CategoryId,
            poi.Name,
            poi.Category.Name,
            poi.PoiTags.Select(mapping => mapping.Tag.Name).ToArray(),
            poi.ScenicScore,
            poi.PhotoRating,
            GeoDistance.EquirectangularKilometers(
                explorationLatitude,
                explorationLongitude,
                poi.Latitude,
                poi.Longitude),
            poi.EstimatedVisitCost);
}

internal sealed record ValidatedPoiRankingItem(
    long PoiId,
    decimal AiScore,
    string? Reason);

public sealed class PoiRankingOrchestrator
{
    private const int MaximumReasonLength = 500;

    // About a day's worth of stops: with fewer other places left, recently visited ones are suggested again (D20).
    private const int MinimumSuggestionsBeforeRevisit = 5;

    private readonly PersonalBehaviorFeatureAggregator _behaviorAggregator;
    private readonly IPoiRankingProvider _provider;
    private readonly PersonalizationRankingOptions _options;
    private readonly bool _providerEnabled;
    private readonly ILogger<PoiRankingOrchestrator> _logger;
    private readonly PersonalBehaviorAffinityScorer _behaviorScorer;
    private readonly PersonalizationBaseScorer _baseScorer;
    private readonly BehaviorProfileBuilder? _behaviorProfileBuilder;

    /// <param name="behaviorProfileBuilder">
    /// UC-10 item 6: builds the liked/disliked profile sent to the provider. Without it the provider only gets
    /// the declared interests, as before.
    /// </param>
    public PoiRankingOrchestrator(
        PersonalBehaviorFeatureAggregator behaviorAggregator,
        IPoiRankingProvider provider,
        PersonalizationRankingOptions options,
        bool providerEnabled,
        ILogger<PoiRankingOrchestrator> logger,
        BehaviorProfileBuilder? behaviorProfileBuilder = null)
    {
        _behaviorAggregator = behaviorAggregator
            ?? throw new ArgumentNullException(nameof(behaviorAggregator));
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _providerEnabled = providerEnabled;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _behaviorScorer = new PersonalBehaviorAffinityScorer(options);
        _baseScorer = new PersonalizationBaseScorer(options);
        _behaviorProfileBuilder = behaviorProfileBuilder;
    }

    internal async Task<PoiRankingSnapshot> BuildRankingAsync(
        PoiRankingInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();

        string[] preferenceTokens = input.PreferenceTokens.ToArray();
        PoiRankingInputCandidate[] candidates = input.Candidates
            .Select(candidate => candidate with { TagNames = candidate.TagNames.ToArray() })
            .ToArray();

        if (candidates.Length == 0)
        {
            LogOutcome(
                LogLevel.Information,
                candidateCount: 0,
                poolCount: 0,
                latencyMilliseconds: 0,
                outcome: "provider-skipped",
                fallbackUsed: false,
                timedOut: false);
            return EmptySnapshot();
        }

        PersonalBehaviorAggregation aggregation = await _behaviorAggregator.AggregateAsync(
            input.TravelerUserId,
            candidates.Select(candidate => candidate.PoiId).Distinct().ToArray(),
            candidates.Select(candidate => candidate.CategoryId).Distinct().ToArray(),
            cancellationToken);

        // Decision D8: a stop the traveler removed or skipped recently is not suggested again while it cools
        // down. The counts above still cover every candidate, because the generation snapshot hash is rebuilt
        // from all of them. With nothing else to offer the cooldown gives way: an empty day helps nobody.
        // Decision D20: a place the traveler has just been to rests too, but it is no dislike, so it comes back
        // first, as soon as fewer than a day's worth of other places would be left.
        PoiRankingInputCandidate[] suggestible = candidates;
        if (_behaviorProfileBuilder is not null)
        {
            IReadOnlySet<long> removedRecently = await _behaviorProfileBuilder.RemovedRecentlyAsync(
                input.TravelerUserId,
                cancellationToken);
            IReadOnlySet<long> visitedRecently = await _behaviorProfileBuilder.VisitedRecentlyAsync(
                input.TravelerUserId,
                cancellationToken);
            PoiRankingInputCandidate[] notRemoved = candidates
                .Where(candidate => !removedRecently.Contains(candidate.PoiId))
                .ToArray();
            PoiRankingInputCandidate[] remaining = notRemoved
                .Where(candidate => !visitedRecently.Contains(candidate.PoiId))
                .ToArray();
            if (remaining.Length < MinimumSuggestionsBeforeRevisit)
            {
                remaining = notRemoved;
            }

            if (remaining.Length > 0)
            {
                suggestible = remaining;
            }
        }

        ProviderPoolSelection poolSelection = ProviderPoolSelector.Select(
            suggestible
                .Select(candidate => ScoreCandidate(candidate, preferenceTokens, aggregation))
                .ToArray(),
            _options.MaxProviderCandidates);
        IReadOnlyList<ProviderPoolSelectionCandidate> providerPool = poolSelection.Candidates;
        FrozenSet<long> providerPoolPoiIds = providerPool
            .Select(candidate => candidate.Candidate.PoiId)
            .ToFrozenSet();

        decimal fallbackAiScore = preferenceTokens.Length > 0
            ? _options.PersonalizedAiFallbackScore
            : _options.DefaultAiFallbackScore;

        // UC-10 item 6: what the traveler liked and disliked so far. Only read when the provider can use it.
        PoiRankingBehavior? behavior = _providerEnabled && _behaviorProfileBuilder is not null
            ? await _behaviorProfileBuilder.BuildAsync(input.TravelerUserId, cancellationToken)
            : null;

        // The provider needs something to rank by: declared interests or a behavior profile. Without either,
        // or when it is disabled, skip it and apply the fallback score.
        if (!_providerEnabled || (preferenceTokens.Length == 0 && behavior is null))
        {
            LogOutcome(
                LogLevel.Information,
                candidates.Length,
                providerPool.Count,
                latencyMilliseconds: 0,
                outcome: "provider-skipped",
                fallbackUsed: true,
                timedOut: false);
            return CreateBaseSnapshot(
                providerPool,
                providerPoolPoiIds,
                PoiRankingOutcomeCategory.ProviderSkipped,
                aggregation,
                fallbackAiScore);
        }

        var request = new PoiRankingRequest(
            providerPool
                .Select(candidate => new PoiRankingCandidate(
                    candidate.Candidate.PoiId,
                    candidate.Candidate.Name,
                    candidate.Candidate.CategoryName,
                    candidate.Candidate.TagNames.ToArray()))
                .ToArray(),
            new PoiRankingContext(preferenceTokens.ToArray(), behavior));

        Result<PoiRankingResult> providerResult;
        Stopwatch providerLatency = Stopwatch.StartNew();
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(_options.ProviderTimeout);

            try
            {
                providerResult = await _provider.RankAsync(request, timeout.Token);
                providerLatency.Stop();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                providerLatency.Stop();
                LogOutcome(
                    LogLevel.Information,
                    candidates.Length,
                    providerPool.Count,
                    providerLatency.ElapsedMilliseconds,
                    outcome: "cancelled",
                    fallbackUsed: false,
                    timedOut: false);
                throw;
            }
            catch (OperationCanceledException)
            {
                providerLatency.Stop();
                LogOutcome(
                    LogLevel.Warning,
                    candidates.Length,
                    providerPool.Count,
                    providerLatency.ElapsedMilliseconds,
                    outcome: "timeout",
                    fallbackUsed: true,
                    timedOut: true);
                return CreateBaseSnapshot(
                    providerPool,
                    providerPoolPoiIds,
                    PoiRankingOutcomeCategory.Timeout,
                    aggregation,
                    fallbackAiScore);
            }
        }

        if (providerResult is null || providerResult.IsFailure)
        {
            PoiRankingOutcomeCategory outcomeCategory = MapFailure(providerResult?.ErrorCode);
            LogOutcome(
                LogLevel.Warning,
                candidates.Length,
                providerPool.Count,
                providerLatency.ElapsedMilliseconds,
                OutcomeName(outcomeCategory),
                fallbackUsed: true,
                timedOut: false);
            return CreateBaseSnapshot(
                providerPool,
                providerPoolPoiIds,
                outcomeCategory,
                aggregation,
                fallbackAiScore);
        }

        if (!TryValidateProviderResult(
                providerResult.Value,
                providerPoolPoiIds,
                out FrozenDictionary<long, ValidatedPoiRankingItem> validatedItems))
        {
            LogOutcome(
                LogLevel.Warning,
                candidates.Length,
                providerPool.Count,
                providerLatency.ElapsedMilliseconds,
                outcome: "invalid-response",
                fallbackUsed: true,
                timedOut: false);
            return CreateBaseSnapshot(
                providerPool,
                providerPoolPoiIds,
                PoiRankingOutcomeCategory.InvalidResponse,
                aggregation,
                fallbackAiScore);
        }

        LogOutcome(
            LogLevel.Information,
            candidates.Length,
            providerPool.Count,
            providerLatency.ElapsedMilliseconds,
            outcome: "success",
            fallbackUsed: false,
            timedOut: false);

        return new PoiRankingSnapshot(
            providerPoolPoiIds,
            providerPool.ToFrozenDictionary(
                candidate => candidate.Candidate.PoiId,
                candidate => CreateSnapshotEntry(
                    candidate,
                    BlendScore(
                        candidate.BaseScore,
                        validatedItems[candidate.Candidate.PoiId].AiScore))),
            PoiRankingOutcomeCategory.Success,
            aggregation);
    }

    internal static bool TryValidateProviderResult(
        PoiRankingResult? result,
        FrozenSet<long> providerPoolPoiIds,
        out FrozenDictionary<long, ValidatedPoiRankingItem> validatedItems)
    {
        ArgumentNullException.ThrowIfNull(providerPoolPoiIds);
        var items = new Dictionary<long, ValidatedPoiRankingItem>();

        if (result?.Ranked is null || result.Ranked.Count != providerPoolPoiIds.Count)
        {
            validatedItems = items.ToFrozenDictionary();
            return false;
        }

        foreach (PoiRankingItem? item in result.Ranked)
        {
            if (item is null
                || !providerPoolPoiIds.Contains(item.PoiId)
                || item.AiScore < 0m
                || item.AiScore > 1m)
            {
                validatedItems = items.ToFrozenDictionary();
                return false;
            }

            string? reason = item.Reason?.Trim();
            if (reason?.Length > MaximumReasonLength)
            {
                reason = reason[..MaximumReasonLength];
            }

            if (!items.TryAdd(
                    item.PoiId,
                    new ValidatedPoiRankingItem(item.PoiId, item.AiScore, reason)))
            {
                validatedItems = items.ToFrozenDictionary();
                return false;
            }
        }

        validatedItems = items.ToFrozenDictionary();
        return items.Count == providerPoolPoiIds.Count;
    }

    private ProviderPoolSelectionCandidate ScoreCandidate(
        PoiRankingInputCandidate candidate,
        IReadOnlyCollection<string> preferenceTokens,
        PersonalBehaviorAggregation aggregation)
    {
        PersonalizationPoiFeatures features = PersonalizationFeatureBuilder.Build(
            preferenceTokens,
            candidate.CategoryName,
            candidate.TagNames,
            candidate.ScenicScore,
            candidate.PhotoRating);
        decimal behaviorAffinity = _behaviorScorer.Score(
            candidate.PoiId,
            candidate.CategoryId,
            aggregation);

        return new ProviderPoolSelectionCandidate(
            candidate,
            _baseScorer.Score(features, behaviorAffinity));
    }

    private static PoiRankingSnapshot EmptySnapshot() => new(
        Array.Empty<long>().ToFrozenSet(),
        new Dictionary<long, PoiRankingSnapshotEntry>().ToFrozenDictionary(),
        PoiRankingOutcomeCategory.ProviderSkipped,
        new PersonalBehaviorAggregation(
            new Dictionary<long, PersonalBehaviorCounts>(),
            new Dictionary<int, CategoryBehaviorCounts>()));

    private decimal BlendScore(decimal baseScore, decimal aiScore) =>
        (_options.BaseWeight * baseScore) + (_options.AiWeight * aiScore);

    private PoiRankingSnapshot CreateBaseSnapshot(
        IReadOnlyCollection<ProviderPoolSelectionCandidate> providerPool,
        FrozenSet<long> providerPoolPoiIds,
        PoiRankingOutcomeCategory outcomeCategory,
        PersonalBehaviorAggregation behaviorAggregation,
        decimal fallbackAiScore) =>
        new(
            providerPoolPoiIds,
            providerPool.ToFrozenDictionary(
                candidate => candidate.Candidate.PoiId,
                candidate => CreateSnapshotEntry(
                    candidate,
                    BlendScore(candidate.BaseScore, fallbackAiScore))),
            outcomeCategory,
            behaviorAggregation);

    private static PoiRankingSnapshotEntry CreateSnapshotEntry(
        ProviderPoolSelectionCandidate scoredCandidate,
        decimal effectiveDesirabilityScore) =>
        new(
            scoredCandidate.Candidate.PoiId,
            scoredCandidate.BaseScore,
            effectiveDesirabilityScore,
            scoredCandidate.Candidate.ScenicScore,
            scoredCandidate.Candidate.PhotoRating,
            scoredCandidate.Candidate.ExplorationDistanceForRanking,
            scoredCandidate.Candidate.EstimatedVisitCostForRanking,
            scoredCandidate.Candidate.CategoryName);

    private static PoiRankingOutcomeCategory MapFailure(string? errorCode) => errorCode switch
    {
        PoiRankingProviderErrorCodes.Quota => PoiRankingOutcomeCategory.Quota,
        PoiRankingProviderErrorCodes.Network => PoiRankingOutcomeCategory.Network,
        PoiRankingProviderErrorCodes.ServerError => PoiRankingOutcomeCategory.ServerError,
        PoiRankingProviderErrorCodes.InvalidResponse =>
            PoiRankingOutcomeCategory.InvalidResponse,
        _ => PoiRankingOutcomeCategory.InvalidResponse,
    };

    private static string OutcomeName(PoiRankingOutcomeCategory outcomeCategory) =>
        outcomeCategory switch
        {
            PoiRankingOutcomeCategory.Success => "success",
            PoiRankingOutcomeCategory.ProviderSkipped => "provider-skipped",
            PoiRankingOutcomeCategory.Timeout => "timeout",
            PoiRankingOutcomeCategory.Quota => "quota",
            PoiRankingOutcomeCategory.Network => "network",
            PoiRankingOutcomeCategory.ServerError => "server-error",
            PoiRankingOutcomeCategory.InvalidResponse => "invalid-response",
            _ => throw new ArgumentOutOfRangeException(nameof(outcomeCategory)),
        };

    private void LogOutcome(
        LogLevel level,
        int candidateCount,
        int poolCount,
        long latencyMilliseconds,
        string outcome,
        bool fallbackUsed,
        bool timedOut) =>
        _logger.Log(
            level,
            "POI ranking provider {Provider}; enabled={Enabled}; candidates={CandidateCount}; pool={PoolCount}; latencyMs={LatencyMs}; outcome={Outcome}; fallbackUsed={FallbackUsed}; timedOut={TimedOut}.",
            _provider.GetType().Name,
            _providerEnabled,
            candidateCount,
            poolCount,
            latencyMilliseconds,
            outcome,
            fallbackUsed,
            timedOut);
}