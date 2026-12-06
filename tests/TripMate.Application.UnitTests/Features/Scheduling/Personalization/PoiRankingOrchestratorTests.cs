using System.Collections.Frozen;
using System.Reflection;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Moq;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.Scheduling.Personalization;

public sealed class PoiRankingOrchestratorTests
{
    [Fact]
    public async Task BuildRankingAsync_WithNoCandidates_ReturnsEmptyProviderSkippedSnapshot()
    {
        var dbContext = new Mock<IApplicationDbContext>(MockBehavior.Strict);
        var provider = new RecordingProvider();
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var orchestrator = CreateOrchestrator(dbContext.Object, provider, providerEnabled: true, logger: logger);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, ["culture"], []),
            CancellationToken.None);

        snapshot.ProviderPoolPoiIds.Should().BeEmpty();
        snapshot.Entries.Should().BeEmpty();
        snapshot.OutcomeCategory.Should().Be(PoiRankingOutcomeCategory.ProviderSkipped);
        provider.CallCount.Should().Be(0);
        dbContext.VerifyNoOtherCalls();

        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Information);
        log.Properties["Outcome"].Should().Be("provider-skipped");
        log.Properties["FallbackUsed"].Should().Be(false);
        log.Properties["TimedOut"].Should().Be(false);
    }

    [Fact]
    public async Task BuildRankingAsync_WithCandidates_ExecutesOneAggregationBatchAndLocalPipeline()
    {
        await using var dbContext = CreateDbContext();
        var countingContext = new Mock<IApplicationDbContext>(MockBehavior.Strict);
        countingContext.SetupGet(context => context.RecommendationBehaviorEvents)
            .Returns(dbContext.RecommendationBehaviorEvents);
        countingContext.SetupGet(context => context.PointsOfInterest)
            .Returns(dbContext.PointsOfInterest);
        var orchestrator = CreateOrchestrator(
            countingContext.Object,
            new RecordingProvider(),
            providerEnabled: false);
        var candidate = Candidate(
            11L,
            categoryName: "Culture",
            tags: ["museum", "heritage", "history"],
            scenicScore: 10m,
            photoRating: 10m);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(
                17L,
                ["culture", "museum", "heritage", "history"],
                [candidate]),
            CancellationToken.None);

        snapshot.Entries[11L].TripMateBaseScore.Should().Be(0.950m);
        snapshot.Entries[11L].EffectiveDesirabilityScore.Should().Be(0.7925m);
        countingContext.VerifyGet(
            context => context.RecommendationBehaviorEvents,
            Times.Exactly(2));
        countingContext.VerifyGet(context => context.PointsOfInterest, Times.Once);
    }

    [Theory]
    [MemberData(nameof(PoolOrderingCases))]
    public async Task BuildRankingAsync_SelectsCandidateByDeterministicTotalOrder(
        string scenario)
    {
        await using var dbContext = CreateDbContext();
        var (preferenceTokens, first, second, expectedPoiId, useDefaultWeights) =
            PoolOrderingCase(scenario);
        var options = useDefaultWeights
            ? Options(maxProviderCandidates: 1)
            : TieOnlyOptions(maxProviderCandidates: 1);
        var orchestrator = CreateOrchestrator(
            dbContext,
            new RecordingProvider(),
            providerEnabled: false,
            options);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, preferenceTokens, [second, first]),
            CancellationToken.None);

        snapshot.ProviderPoolPoiIds.Should().Equal(expectedPoiId);
        snapshot.Entries.Keys.Should().Equal(expectedPoiId);
    }

    [Fact]
    public async Task BuildRankingAsync_WithShuffledInput_SelectsSamePool()
    {
        await using var firstContext = CreateDbContext();
        await using var secondContext = CreateDbContext();
        var candidates = Enumerable.Range(1, 6)
            .Select(id => Candidate(id, scenicScore: id))
            .ToArray();
        var options = TieOnlyOptions(maxProviderCandidates: 3);

        PoiRankingSnapshot first = await CreateOrchestrator(
                firstContext,
                new RecordingProvider(),
                providerEnabled: false,
                options)
            .BuildRankingAsync(new PoiRankingInput(17L, [], candidates), CancellationToken.None);
        PoiRankingSnapshot second = await CreateOrchestrator(
                secondContext,
                new RecordingProvider(),
                providerEnabled: false,
                options)
            .BuildRankingAsync(
                new PoiRankingInput(17L, [], candidates.Reverse().ToArray()),
                CancellationToken.None);

        first.ProviderPoolPoiIds.Should().BeEquivalentTo([4L, 5L, 6L]);
        second.ProviderPoolPoiIds.Should().BeEquivalentTo(first.ProviderPoolPoiIds);
    }

    [Fact]
    public async Task BuildRankingAsync_OverCap_SendsAndReturnsOnlyTopSixty()
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider();
        var candidates = Enumerable.Range(1, 61)
            .Select(id => Candidate(id, scenicScore: id <= 10 ? id : 10m))
            .ToArray();
        var orchestrator = CreateOrchestrator(
            dbContext,
            provider,
            providerEnabled: true,
            TieOnlyOptions(maxProviderCandidates: 60));

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, ["culture"], candidates),
            CancellationToken.None);

        snapshot.ProviderPoolPoiIds.Should().HaveCount(60);
        snapshot.Entries.Should().HaveCount(60);
        provider.LastRequest!.Candidates.Should().HaveCount(60);
        snapshot.ProviderPoolPoiIds.Should().NotContain(1L);
        provider.LastRequest.Candidates.Should().NotContain(candidate => candidate.PoiId == 1L);
        snapshot.Entries.Should().NotContainKey(1L);
        provider.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task BuildRankingAsync_WhenDisabled_StillCapsPoolAndUsesBase()
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider();
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var candidates = Enumerable.Range(1, 4)
            .Select(id => Candidate(id, scenicScore: id))
            .ToArray();
        var orchestrator = CreateOrchestrator(
            dbContext,
            provider,
            providerEnabled: false,
            TieOnlyOptions(maxProviderCandidates: 3),
            logger);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, [], candidates),
            CancellationToken.None);

        snapshot.OutcomeCategory.Should().Be(PoiRankingOutcomeCategory.ProviderSkipped);
        snapshot.Entries.Should().HaveCount(3);
        snapshot.Entries.Values.Should().OnlyContain(entry =>
            entry.EffectiveDesirabilityScore == (0.60m * entry.TripMateBaseScore) + (0.40m * 0.50m));
        snapshot.ProviderPoolPoiIds.Should().NotContain(1L);
        provider.CallCount.Should().Be(0);
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Information);
        log.Properties.Should().Contain(new Dictionary<string, object?>
        {
            ["Enabled"] = false,
            ["CandidateCount"] = 4,
            ["PoolCount"] = 3,
            ["Outcome"] = "provider-skipped",
            ["FallbackUsed"] = true,
            ["TimedOut"] = false,
        });
        log.Message.Should().NotContain("FAKE_SECRET_SHOULD_NOT_APPEAR");
    }

    // UC-10 TripMate AI provider spec, A2 / O1: no preference tokens means nothing to rank against.
    [Fact]
    public async Task BuildRankingAsync_WithNoPreferenceTokens_SkipsTheProviderAndReturnsBaseScores()
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider();
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var candidates = Enumerable.Range(1, 4)
            .Select(id => Candidate(id, scenicScore: id))
            .ToArray();
        var orchestrator = CreateOrchestrator(
            dbContext,
            provider,
            providerEnabled: true,
            Options(maxProviderCandidates: 3),
            logger);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, [], candidates),
            CancellationToken.None);

        provider.CallCount.Should().Be(0);
        snapshot.OutcomeCategory.Should().Be(PoiRankingOutcomeCategory.ProviderSkipped);
        snapshot.Entries.Should().HaveCount(3);
        snapshot.Entries.Values.Should().OnlyContain(entry =>
            entry.EffectiveDesirabilityScore == (0.55m * entry.TripMateBaseScore) + (0.45m * 0.50m));
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Information);
        log.Properties.Should().Contain(new Dictionary<string, object?>
        {
            ["CandidateCount"] = 4,
            ["PoolCount"] = 3,
            ["Outcome"] = "provider-skipped",
            ["FallbackUsed"] = true,
            ["TimedOut"] = false,
        });
    }

    [Fact]
    public async Task BuildRankingAsync_BuildsPoolOnlySemanticProviderPayload()
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider();
        var orchestrator = CreateOrchestrator(
            dbContext,
            provider,
            providerEnabled: true,
            TieOnlyOptions(maxProviderCandidates: 1));
        var selected = Candidate(
            2L,
            categoryId: 99,
            name: "Museum",
            categoryName: "Culture",
            tags: ["heritage"],
            scenicScore: 9m,
            photoRating: 8m,
            distance: 1.2m,
            cost: 25m);

        await orchestrator.BuildRankingAsync(
            new PoiRankingInput(123L, ["culture"], [Candidate(1L), selected]),
            CancellationToken.None);

        PoiRankingRequest request = provider.LastRequest!;
        request.Context.PreferenceTokens.Should().Equal("culture");
        request.Candidates.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new PoiRankingCandidate(2L, "Museum", "Culture", ["heritage"]));
        PublicPropertyNames<PoiRankingRequest>().Should().BeEquivalentTo("Candidates", "Context");
        // UC-10 item 6 added the behavior profile. It stays semantic: POI descriptions and a weight, never the
        // traveler's identity, scores, costs or coordinates.
        PublicPropertyNames<PoiRankingContext>().Should().BeEquivalentTo("PreferenceTokens", "Behavior");
        PublicPropertyNames<PoiRankingBehavior>().Should().BeEquivalentTo("Liked", "Disliked");
        PublicPropertyNames<PoiRankingBehaviorPoi>().Should().BeEquivalentTo(
            "PoiId", "Name", "CategoryName", "TagNames", "Weight");
        PublicPropertyNames<PoiRankingCandidate>().Should().BeEquivalentTo(
            "PoiId", "Name", "CategoryName", "TagNames");
        request.Context.Behavior.Should().BeNull("this orchestrator has no behavior profile builder");
        provider.CallCount.Should().Be(1);
    }

    [Theory]
    [InlineData(0.60, 0.40, 0.80, 0.62)]
    [InlineData(0.25, 0.75, 0.80, 0.725)]
    public async Task BuildRankingAsync_WithValidResponse_UsesConfiguredBlend(
        double baseWeight,
        double aiWeight,
        double aiScore,
        double expected)
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider
        {
            Handler = (request, _) => Task.FromResult(Result.Success(
                new PoiRankingResult(
                    request.Candidates.Reverse()
                        .Select(candidate => new PoiRankingItem(
                            candidate.PoiId,
                            (decimal)aiScore,
                            " reason "))
                        .ToArray()))),
        };
        var options = TieOnlyOptions(
            maxProviderCandidates: 2,
            baseWeight: (decimal)baseWeight,
            aiWeight: (decimal)aiWeight);
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var orchestrator = CreateOrchestrator(dbContext, provider, true, options, logger);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, ["culture"], [Candidate(1L), Candidate(2L)]),
            CancellationToken.None);

        snapshot.OutcomeCategory.Should().Be(PoiRankingOutcomeCategory.Success);
        snapshot.ProviderPoolPoiIds.Should().BeEquivalentTo([1L, 2L]);
        provider.LastRequest!.Candidates.Should().HaveCount(2);
        snapshot.Entries.Values.Should().OnlyContain(entry =>
            entry.EffectiveDesirabilityScore == (decimal)expected);
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Information);
        log.Properties["Provider"].Should().Be(nameof(RecordingProvider));
        log.Properties["Enabled"].Should().Be(true);
        log.Properties["CandidateCount"].Should().Be(2);
        log.Properties["PoolCount"].Should().Be(2);
        log.Properties["LatencyMs"].Should().BeOfType<long>().Which.Should().BeGreaterThanOrEqualTo(0);
        log.Properties["Outcome"].Should().Be("success");
        log.Properties["FallbackUsed"].Should().Be(false);
        log.Properties["TimedOut"].Should().Be(false);
    }

    [Fact]
    public async Task BuildRankingAsync_WithReorderedResponse_MapsAiScoresByPoiId()
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider
        {
            Handler = (_, _) => Task.FromResult(Result.Success(
                new PoiRankingResult(
                [
                    new PoiRankingItem(2L, 0.9m, "longer explanation"),
                    new PoiRankingItem(1L, 0.1m, null),
                ]))),
        };
        var orchestrator = CreateOrchestrator(
            dbContext,
            provider,
            true,
            TieOnlyOptions(maxProviderCandidates: 2));

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, ["culture"], [Candidate(1L), Candidate(2L)]),
            CancellationToken.None);

        snapshot.Entries[1L].EffectiveDesirabilityScore.Should().Be(0.34m);
        snapshot.Entries[2L].EffectiveDesirabilityScore.Should().Be(0.66m);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  useful reason  ", "useful reason")]
    public void TryValidateProviderResult_NormalizesOptionalReason(
        string? reason,
        string? expected)
    {
        FrozenSet<long> poolIds = new[] { 7L }.ToFrozenSet();

        bool valid = PoiRankingOrchestrator.TryValidateProviderResult(
            new PoiRankingResult([new PoiRankingItem(7L, 0.5m, reason)]),
            poolIds,
            out FrozenDictionary<long, ValidatedPoiRankingItem> items);

        valid.Should().BeTrue();
        items[7L].Reason.Should().Be(expected);
    }

    [Fact]
    public void TryValidateProviderResult_WithLongReason_TruncatesWithoutChangingScore()
    {
        FrozenSet<long> poolIds = new[] { 7L }.ToFrozenSet();

        bool valid = PoiRankingOrchestrator.TryValidateProviderResult(
            new PoiRankingResult([new PoiRankingItem(7L, 0.75m, new string('x', 700))]),
            poolIds,
            out FrozenDictionary<long, ValidatedPoiRankingItem> items);

        valid.Should().BeTrue();
        items[7L].Reason.Should().HaveLength(500);
        items[7L].AiScore.Should().Be(0.75m);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("below-range")]
    [InlineData("above-range")]
    [InlineData("null-value")]
    [InlineData("null-ranked")]
    public async Task BuildRankingAsync_WithInvalidProviderResponse_FallsBackForWholePool(
        string scenario)
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider
        {
            Handler = (_, _) => Task.FromResult(InvalidResult(scenario)),
        };
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var orchestrator = CreateOrchestrator(
            dbContext,
            provider,
            true,
            TieOnlyOptions(maxProviderCandidates: 2),
            logger);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, ["culture"], [Candidate(1L), Candidate(2L)]),
            CancellationToken.None);

        snapshot.OutcomeCategory.Should().Be(PoiRankingOutcomeCategory.InvalidResponse);
        snapshot.Entries.Values.Should().OnlyContain(entry =>
            entry.EffectiveDesirabilityScore == (0.60m * entry.TripMateBaseScore) + (0.40m * 0.60m));
        provider.CallCount.Should().Be(1);
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Warning);
        log.Properties["Outcome"].Should().Be("invalid-response");
        log.Properties["FallbackUsed"].Should().Be(true);
        log.Properties["TimedOut"].Should().Be(false);
    }

    [Theory]
    [InlineData(PoiRankingProviderErrorCodes.Quota, "Quota", "quota")]
    [InlineData(PoiRankingProviderErrorCodes.Network, "Network", "network")]
    [InlineData(PoiRankingProviderErrorCodes.ServerError, "ServerError", "server-error")]
    [InlineData(PoiRankingProviderErrorCodes.InvalidResponse, "InvalidResponse", "invalid-response")]
    [InlineData("provider.unknown", "InvalidResponse", "invalid-response")]
    [InlineData("", "InvalidResponse", "invalid-response")]
    public async Task BuildRankingAsync_WithProviderFailure_MapsOutcomeAndUsesBase(
        string errorCode,
        string expectedOutcome,
        string expectedLogOutcome)
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider
        {
            Handler = (_, _) => Task.FromResult(
                Result.Failure<PoiRankingResult>(errorCode, "Provider failure.")),
        };
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var orchestrator = CreateOrchestrator(dbContext, provider, true, logger: logger);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, ["culture"], [Candidate(1L)]),
            CancellationToken.None);

        snapshot.OutcomeCategory.ToString().Should().Be(expectedOutcome);
        snapshot.Entries[1L].EffectiveDesirabilityScore.Should().Be(
            (0.55m * snapshot.Entries[1L].TripMateBaseScore) + (0.45m * 0.60m));
        provider.CallCount.Should().Be(1);
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Warning);
        log.Properties["Outcome"].Should().Be(expectedLogOutcome);
        log.Properties["FallbackUsed"].Should().Be(true);
        log.Properties["TimedOut"].Should().Be(false);
    }

    [Fact]
    public async Task BuildRankingAsync_WhenProviderTimesOut_ReturnsTimeoutBaseSnapshot()
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider
        {
            Handler = async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return Result.Success(new PoiRankingResult([]));
            },
        };
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var orchestrator = CreateOrchestrator(
            dbContext,
            provider,
            true,
            Options(providerTimeout: TimeSpan.FromMilliseconds(20)),
            logger);
        using var callerCancellation = new CancellationTokenSource();

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, ["culture"], [Candidate(1L)]),
            callerCancellation.Token);

        snapshot.OutcomeCategory.Should().Be(PoiRankingOutcomeCategory.Timeout);
        snapshot.Entries[1L].EffectiveDesirabilityScore.Should().Be(
            (0.55m * snapshot.Entries[1L].TripMateBaseScore) + (0.45m * 0.60m));
        provider.CallCount.Should().Be(1);
        callerCancellation.IsCancellationRequested.Should().BeFalse();
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Warning);
        log.Properties["Outcome"].Should().Be("timeout");
        log.Properties["FallbackUsed"].Should().Be(true);
        log.Properties["TimedOut"].Should().Be(true);
    }

    [Fact]
    public async Task BuildRankingAsync_WithPreCancelledCaller_PropagatesCancellation()
    {
        await using var dbContext = CreateDbContext();
        var orchestrator = CreateOrchestrator(dbContext, new RecordingProvider(), true);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Func<Task> action = () => orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, [], [Candidate(1L)]),
            cancellation.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task BuildRankingAsync_WhenCallerCancelsProviderCall_PropagatesCancellation()
    {
        await using var dbContext = CreateDbContext();
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new RecordingProvider
        {
            Handler = async (_, cancellationToken) =>
            {
                called.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return Result.Success(new PoiRankingResult([]));
            },
        };
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var orchestrator = CreateOrchestrator(dbContext, provider, true, logger: logger);
        using var cancellation = new CancellationTokenSource();

        Task<PoiRankingSnapshot> operation = orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, ["culture"], [Candidate(1L)]),
            cancellation.Token);
        await called.Task;
        cancellation.Cancel();

        await operation.Invoking(task => task).Should().ThrowAsync<OperationCanceledException>();
        provider.CallCount.Should().Be(1);
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Information);
        log.Properties["Outcome"].Should().Be("cancelled");
        log.Properties["FallbackUsed"].Should().Be(false);
        log.Properties["TimedOut"].Should().Be(false);
    }

    [Fact]
    public async Task BuildRankingAsync_WithUnexpectedProviderException_Propagates()
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider
        {
            Handler = (_, _) => throw new InvalidOperationException("Unexpected provider defect."),
        };
        var orchestrator = CreateOrchestrator(dbContext, provider, true);

        Func<Task> action = () => orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, ["culture"], [Candidate(1L)]),
            CancellationToken.None);

        await action.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task BuildRankingAsync_LogsOnlyAggregateMetadataWithoutSensitivePayloads()
    {
        const string fakeSecret = "FAKE_SECRET_SHOULD_NOT_APPEAR";
        const string fakeJwt = "FAKE_JWT_SHOULD_NOT_APPEAR";
        const string fakeEmail = "FAKE_EMAIL_SHOULD_NOT_APPEAR";
        const string fakeResponse = "FAKE_RESPONSE_BODY_SHOULD_NOT_APPEAR";
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider
        {
            Handler = (_, _) => Task.FromResult(Result.Failure<PoiRankingResult>(
                PoiRankingProviderErrorCodes.Network,
                $"{fakeSecret} {fakeJwt} {fakeEmail} {fakeResponse}")),
        };
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var orchestrator = CreateOrchestrator(dbContext, provider, true, logger: logger);

        await orchestrator.BuildRankingAsync(
            new PoiRankingInput(
                987654L,
                [fakeJwt, fakeEmail],
                [Candidate(1L, name: fakeSecret, tags: [fakeResponse])]),
            CancellationToken.None);

        string renderedLogs = string.Join(Environment.NewLine, logger.Entries.Select(entry => entry.Message));
        renderedLogs.Should()
            .NotContain(fakeSecret)
            .And.NotContain(fakeJwt)
            .And.NotContain(fakeEmail)
            .And.NotContain(fakeResponse)
            .And.NotContain("987654");
    }

    [Fact]
    public async Task BuildRankingAsync_WhenLocalAggregationFails_PropagatesWithoutProviderFallback()
    {
        var dbContext = new Mock<IApplicationDbContext>(MockBehavior.Strict);
        dbContext.SetupGet(context => context.RecommendationBehaviorEvents)
            .Throws(new InvalidOperationException("Local database failure."));
        var provider = new RecordingProvider();
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var orchestrator = CreateOrchestrator(dbContext.Object, provider, true, logger: logger);

        Func<Task> action = () => orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, [], [Candidate(1L)]),
            CancellationToken.None);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Local database failure.");
        provider.CallCount.Should().Be(0);
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildRankingAsync_OwnsInputAndProducesFrozenSnapshotWithoutProviderMetadata()
    {
        await using var dbContext = CreateDbContext();
        var preferences = new List<string> { "culture" };
        var tags = new List<string> { "museum" };
        var candidates = new List<PoiRankingInputCandidate>
        {
            Candidate(
                7L,
                categoryName: "Culture",
                tags: tags,
                scenicScore: 8m,
                photoRating: 7m,
                distance: 1.5m,
                cost: 25m),
        };
        var providerCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseProvider = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new RecordingProvider
        {
            Handler = async (request, _) =>
            {
                providerCalled.SetResult();
                await releaseProvider.Task;
                return Result.Success(new PoiRankingResult(
                    request.Candidates.Select(candidate =>
                        new PoiRankingItem(candidate.PoiId, 0.9m, "unused")).ToArray()));
            },
        };
        var orchestrator = CreateOrchestrator(dbContext, provider, true);

        Task<PoiRankingSnapshot> operation = orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, preferences, candidates),
            CancellationToken.None);
        await providerCalled.Task;
        preferences.Add("nature");
        tags.Add("changed");
        candidates.Clear();
        releaseProvider.SetResult();
        PoiRankingSnapshot snapshot = await operation;

        snapshot.ProviderPoolPoiIds.Should().BeAssignableTo<FrozenSet<long>>();
        snapshot.Entries.Should()
            .BeAssignableTo<FrozenDictionary<long, PoiRankingSnapshotEntry>>();
        snapshot.ProviderPoolPoiIds.Should().Equal(7L);
        snapshot.Entries[7L].Should().Be(new PoiRankingSnapshotEntry(
            7L,
            0.5750m,
            0.72125m,
            8m,
            7m,
            1.5m,
            25m,
            "Culture"));
        provider.LastRequest!.Context.PreferenceTokens.Should().Equal("culture");
        provider.LastRequest.Candidates.Single().TagNames.Should().Equal("museum");
        PublicPropertyNames<PoiRankingSnapshotEntry>().Should().NotContain("AiScore", "Reason");
    }

    [Fact]
    public async Task BuildRankingAsync_WhenAiDisabled_PreservesTopKOfTopNForUnchangedEligibility()
    {
        await using var dbContext = CreateDbContext();
        var candidates = Enumerable.Range(1, 10)
            .Select(id => Candidate(id, scenicScore: id))
            .ToArray();
        var orchestrator = CreateOrchestrator(
            dbContext,
            new RecordingProvider(),
            providerEnabled: false,
            TieOnlyOptions(maxProviderCandidates: 5));

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, [], candidates),
            CancellationToken.None);
        long[] finalTopThree = snapshot.Entries.Values
            .OrderByDescending(entry => entry.TripMateBaseScore)
            .ThenByDescending(entry => entry.ScenicScoreForRanking ?? decimal.MinValue)
            .ThenByDescending(entry => entry.PhotoRatingForRanking ?? decimal.MinValue)
            .ThenBy(entry => entry.ExplorationDistanceForRanking)
            .ThenBy(entry => entry.EstimatedVisitCostForRanking ?? decimal.MaxValue)
            .ThenBy(entry => entry.PoiId)
            .Take(3)
            .Select(entry => entry.PoiId)
            .ToArray();

        snapshot.ProviderPoolPoiIds.Should().BeEquivalentTo([6L, 7L, 8L, 9L, 10L]);
        finalTopThree.Should().Equal(10L, 9L, 8L);
    }

    [Fact]
    public async Task BuildRankingAsync_WhenAiSucceeds_UsesActualAiScoreAndIgnoresFallback()
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider
        {
            Handler = (req, _) => Task.FromResult(Result.Success(new PoiRankingResult(
                req.Candidates.Select(c => new PoiRankingItem(c.PoiId, 0.90m, "Great match")).ToArray()))),
        };
        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var orchestrator = CreateOrchestrator(dbContext, provider, true, logger: logger);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, ["culture"], [Candidate(1L)]),
            CancellationToken.None);

        // BaseScore is 0.100m, actual AiScore is 0.90m
        // Expected: 0.55 * 0.100 + 0.45 * 0.90 = 0.055 + 0.405 = 0.460m
        snapshot.OutcomeCategory.Should().Be(PoiRankingOutcomeCategory.Success);
        snapshot.Entries[1L].EffectiveDesirabilityScore.Should().Be(0.460m);
        provider.CallCount.Should().Be(1);

        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Information);
        log.Properties["Outcome"].Should().Be("success");
        log.Properties["FallbackUsed"].Should().Be(false);
        log.Properties["TimedOut"].Should().Be(false);
    }

    public static TheoryData<PoiRankingOutcomeCategory, bool, decimal, int, string> ReachableNonSuccessOutcomes => new()
    {
        // Failure outcomes (require preferences so provider is actually called and fails):
        { PoiRankingOutcomeCategory.Timeout, true, ExpectedBlendedScore(0.100m, 0.60m), 1, "timeout" },
        { PoiRankingOutcomeCategory.Quota, true, ExpectedBlendedScore(0.100m, 0.60m), 1, "quota" },
        { PoiRankingOutcomeCategory.Network, true, ExpectedBlendedScore(0.100m, 0.60m), 1, "network" },
        { PoiRankingOutcomeCategory.ServerError, true, ExpectedBlendedScore(0.100m, 0.60m), 1, "server-error" },
        { PoiRankingOutcomeCategory.InvalidResponse, true, ExpectedBlendedScore(0.100m, 0.60m), 1, "invalid-response" },
        // ProviderSkipped case A: Provider disabled with preferences -> fallback 0.60, provider not called
        { PoiRankingOutcomeCategory.ProviderSkipped, true, ExpectedBlendedScore(0.100m, 0.60m), 0, "provider-skipped" },
        // ProviderSkipped case B: Cold start (no preferences, provider enabled) -> fallback 0.50, provider not called
        { PoiRankingOutcomeCategory.ProviderSkipped, false, ExpectedBlendedScore(0.100m, 0.50m), 0, "provider-skipped" },
    };

    [Theory]
    [MemberData(nameof(ReachableNonSuccessOutcomes))]
    public async Task BuildRankingAsync_AllReachableNonSuccessOutcomes_ApplyConsistentFallbackAndTelemetry(
        PoiRankingOutcomeCategory outcomeCategory,
        bool hasPreferences,
        decimal expectedScore,
        int expectedCallCount,
        string expectedLogOutcome)
    {
        await using var dbContext = CreateDbContext();
        RecordingProvider provider;
        bool providerEnabled = true;
        PersonalizationRankingOptions? options = null;

        switch (outcomeCategory)
        {
            case PoiRankingOutcomeCategory.Timeout:
                provider = new RecordingProvider
                {
                    Handler = async (_, cancellationToken) =>
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                        return Result.Success(new PoiRankingResult([]));
                    },
                };
                options = Options(providerTimeout: TimeSpan.FromMilliseconds(20));
                break;
            case PoiRankingOutcomeCategory.Quota:
                provider = new RecordingProvider
                {
                    Handler = (_, _) => Task.FromResult(
                        Result.Failure<PoiRankingResult>(PoiRankingProviderErrorCodes.Quota, "Quota")),
                };
                break;
            case PoiRankingOutcomeCategory.Network:
                provider = new RecordingProvider
                {
                    Handler = (_, _) => Task.FromResult(
                        Result.Failure<PoiRankingResult>(PoiRankingProviderErrorCodes.Network, "Network")),
                };
                break;
            case PoiRankingOutcomeCategory.ServerError:
                provider = new RecordingProvider
                {
                    Handler = (_, _) => Task.FromResult(
                        Result.Failure<PoiRankingResult>(PoiRankingProviderErrorCodes.ServerError, "Server error")),
                };
                break;
            case PoiRankingOutcomeCategory.InvalidResponse:
                provider = new RecordingProvider
                {
                    Handler = (_, _) => Task.FromResult(
                        Result.Failure<PoiRankingResult>(PoiRankingProviderErrorCodes.InvalidResponse, "Invalid response")),
                };
                break;
            case PoiRankingOutcomeCategory.ProviderSkipped:
                provider = new RecordingProvider();
                providerEnabled = !hasPreferences; // if hasPreferences=true, disabled to trigger skipped; if false, enabled but cold start triggers skipped
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(outcomeCategory));
        }

        var logger = new RecordingLogger<PoiRankingOrchestrator>();
        var orchestrator = CreateOrchestrator(dbContext, provider, providerEnabled, options, logger);
        var preferenceTokens = hasPreferences ? new[] { "culture" } : Array.Empty<string>();

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(17L, preferenceTokens, [Candidate(1L)]),
            CancellationToken.None);

        snapshot.OutcomeCategory.Should().Be(outcomeCategory);
        snapshot.Entries[1L].EffectiveDesirabilityScore.Should().Be(expectedScore);
        provider.CallCount.Should().Be(expectedCallCount);

        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Properties["Outcome"].Should().Be(expectedLogOutcome);
        log.Properties["FallbackUsed"].Should().Be(true);
        log.Properties["TimedOut"].Should().Be(outcomeCategory == PoiRankingOutcomeCategory.Timeout);
    }

    private static decimal ExpectedBlendedScore(decimal baseScore, decimal aiFallback) =>
        (new PersonalizationRankingOptions().BaseWeight * baseScore)
        + (new PersonalizationRankingOptions().AiWeight * aiFallback);

    public static TheoryData<string> PoolOrderingCases => new()
    {
        "base",
        "scenic",
        "photo",
        "distance",
        "cost",
        "poi-id",
        "null-scenic",
        "null-photo",
        "null-cost",
    };

    private static (
        IReadOnlyCollection<string> PreferenceTokens,
        PoiRankingInputCandidate First,
        PoiRankingInputCandidate Second,
        long ExpectedPoiId,
        bool UseDefaultWeights) PoolOrderingCase(string scenario) => scenario switch
        {
            "base" => (["culture"], Candidate(1L, categoryName: "Culture"), Candidate(2L), 1L, true),
            "scenic" => ([], Candidate(1L, scenicScore: 9m), Candidate(2L, scenicScore: 8m), 1L, false),
            "photo" => ([], Candidate(1L, photoRating: 9m), Candidate(2L, photoRating: 8m), 1L, false),
            "distance" => ([], Candidate(1L, distance: 1m), Candidate(2L, distance: 2m), 1L, false),
            "cost" => ([], Candidate(1L, cost: 1m), Candidate(2L, cost: 2m), 1L, false),
            "poi-id" => ([], Candidate(1L), Candidate(2L), 1L, false),
            "null-scenic" => ([], Candidate(1L, scenicScore: 1m), Candidate(2L, scenicScore: null), 1L, false),
            "null-photo" => ([], Candidate(1L, photoRating: 1m), Candidate(2L, photoRating: null), 1L, false),
            "null-cost" => ([], Candidate(1L, cost: 1m), Candidate(2L, cost: null), 1L, false),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

    // UC-10 item 6 (spec .scratch/uc10-behavior-learning §3.3): the behavior profile reaches the provider.

    [Fact]
    public async Task BuildRankingAsync_SendsTheBehaviorProfileWithTheDeclaredInterests()
    {
        await using var dbContext = CreateDbContext();
        PointOfInterest liked = await SeedPoiWithLikeAsync(dbContext, travelerUserId: 123L, "Cham Museum");
        var provider = new RecordingProvider();
        var orchestrator = CreateOrchestrator(dbContext, provider, providerEnabled: true, withBehaviorProfile: true);

        await orchestrator.BuildRankingAsync(
            new PoiRankingInput(123L, ["culture"], [Candidate(900L)]),
            CancellationToken.None);

        PoiRankingContext context = provider.LastRequest!.Context;
        context.PreferenceTokens.Should().Equal("culture");
        PoiRankingBehaviorPoi sent = context.Behavior!.Liked.Should().ContainSingle().Subject;
        sent.PoiId.Should().Be(liked.Id);
        sent.Name.Should().Be("Cham Museum");
        sent.Weight.Should().Be(1.0m);
        context.Behavior.Disliked.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildRankingAsync_WithBehaviorButNoDeclaredInterests_StillCallsTheProvider()
    {
        await using var dbContext = CreateDbContext();
        await SeedPoiWithLikeAsync(dbContext, travelerUserId: 123L, "Cham Museum");
        var provider = new RecordingProvider();
        var orchestrator = CreateOrchestrator(dbContext, provider, providerEnabled: true, withBehaviorProfile: true);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(123L, [], [Candidate(900L)]),
            CancellationToken.None);

        provider.CallCount.Should().Be(1);
        provider.LastRequest!.Context.PreferenceTokens.Should().BeEmpty();
        provider.LastRequest.Context.Behavior!.Liked.Should().ContainSingle();
        snapshot.OutcomeCategory.Should().Be(PoiRankingOutcomeCategory.Success);
    }

    [Fact]
    public async Task BuildRankingAsync_WithNeitherInterestsNorBehavior_SkipsTheProvider()
    {
        await using var dbContext = CreateDbContext();
        await SeedPoiWithLikeAsync(dbContext, travelerUserId: 999L, "Someone else's museum");
        var provider = new RecordingProvider();
        var orchestrator = CreateOrchestrator(dbContext, provider, providerEnabled: true, withBehaviorProfile: true);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(123L, [], [Candidate(900L)]),
            CancellationToken.None);

        provider.CallCount.Should().Be(0);
        snapshot.OutcomeCategory.Should().Be(PoiRankingOutcomeCategory.ProviderSkipped);
    }

    [Fact]
    public async Task BuildRankingAsync_WithoutBehavior_SendsNoProfile()
    {
        await using var dbContext = CreateDbContext();
        var provider = new RecordingProvider();
        var orchestrator = CreateOrchestrator(dbContext, provider, providerEnabled: true, withBehaviorProfile: true);

        await orchestrator.BuildRankingAsync(
            new PoiRankingInput(123L, ["culture"], [Candidate(900L)]),
            CancellationToken.None);

        provider.LastRequest!.Context.Behavior.Should().BeNull();
    }

    // Decision D8 (2026-11-11): a stop the traveler removed is not suggested again for 14 days.

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BuildRankingAsync_LeavesOutAStopTheTravelerRemovedRecently_WhateverTheProviderState(
        bool providerEnabled)
    {
        await using var dbContext = CreateDbContext();
        await AddRemovalAsync(dbContext, travelerUserId: 123L, poiId: 1L, daysAgo: 3);
        var provider = new RecordingProvider();
        var orchestrator = CreateOrchestrator(dbContext, provider, providerEnabled, withBehaviorProfile: true);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(123L, ["culture"], [Candidate(1L), Candidate(2L)]),
            CancellationToken.None);

        snapshot.ProviderPoolPoiIds.Should().BeEquivalentTo([2L]);
        snapshot.Entries.Keys.Should().BeEquivalentTo([2L]);
        if (providerEnabled)
        {
            provider.LastRequest!.Candidates.Select(candidate => candidate.PoiId).Should().Equal(2L);
        }

        // The generation snapshot hash is rebuilt from every candidate at finalize, so the counts must cover the
        // removed stop too; otherwise the request would be rejected as "planning data changed".
        snapshot.BehaviorAggregation.PoiCounts.Should().ContainKey(1L);
    }

    [Fact]
    public async Task BuildRankingAsync_SuggestsARemovedStopAgainAfterTheCooldown()
    {
        await using var dbContext = CreateDbContext();
        await AddRemovalAsync(dbContext, travelerUserId: 123L, poiId: 1L, daysAgo: 15);
        var orchestrator = CreateOrchestrator(
            dbContext, new RecordingProvider(), providerEnabled: true, withBehaviorProfile: true);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(123L, ["culture"], [Candidate(1L), Candidate(2L)]),
            CancellationToken.None);

        snapshot.Entries.Keys.Should().BeEquivalentTo([1L, 2L]);
    }

    [Fact]
    public async Task BuildRankingAsync_WhenEveryCandidateWasRemovedRecently_StillSuggestsThem()
    {
        // An empty day helps nobody: with nothing else to offer, the cooldown gives way.
        await using var dbContext = CreateDbContext();
        await AddRemovalAsync(dbContext, travelerUserId: 123L, poiId: 1L, daysAgo: 1);
        await AddRemovalAsync(dbContext, travelerUserId: 123L, poiId: 2L, daysAgo: 1);
        var orchestrator = CreateOrchestrator(
            dbContext, new RecordingProvider(), providerEnabled: true, withBehaviorProfile: true);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(123L, ["culture"], [Candidate(1L), Candidate(2L)]),
            CancellationToken.None);

        snapshot.Entries.Keys.Should().BeEquivalentTo([1L, 2L]);
    }

    // D20 (2026-11-11): a place the traveler has just been to rests for 14 days, as long as enough other places
    // are left to fill a day.

    [Fact]
    public async Task BuildRankingAsync_LeavesOutAStopTheTravelerVisitedRecently()
    {
        await using var dbContext = CreateDbContext();
        await AddVisitAsync(dbContext, travelerUserId: 123L, poiId: 1L, daysAgo: 3);
        var orchestrator = CreateOrchestrator(
            dbContext, new RecordingProvider(), providerEnabled: true, withBehaviorProfile: true);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(123L, ["culture"], Candidates(1L, 7L)),
            CancellationToken.None);

        snapshot.Entries.Keys.Should().BeEquivalentTo([2L, 3L, 4L, 5L, 6L, 7L]);
        snapshot.BehaviorAggregation.PoiCounts.Should().ContainKey(1L);
    }

    [Fact]
    public async Task BuildRankingAsync_WhenFewPlacesAreLeft_VisitedStopsComeBackButRemovedOnesDoNot()
    {
        // Hiding the removed stop and both visited stops would leave 3 places, too few for a day.
        await using var dbContext = CreateDbContext();
        await AddRemovalAsync(dbContext, travelerUserId: 123L, poiId: 1L, daysAgo: 1);
        await AddVisitAsync(dbContext, travelerUserId: 123L, poiId: 2L, daysAgo: 1);
        await AddVisitAsync(dbContext, travelerUserId: 123L, poiId: 3L, daysAgo: 1);
        var orchestrator = CreateOrchestrator(
            dbContext, new RecordingProvider(), providerEnabled: true, withBehaviorProfile: true);

        PoiRankingSnapshot snapshot = await orchestrator.BuildRankingAsync(
            new PoiRankingInput(123L, ["culture"], Candidates(1L, 6L)),
            CancellationToken.None);

        snapshot.Entries.Keys.Should().BeEquivalentTo([2L, 3L, 4L, 5L, 6L]);
    }

    private static PoiRankingInputCandidate[] Candidates(long first, long last) =>
        Enumerable.Range((int)first, (int)(last - first + 1)).Select(id => Candidate(id)).ToArray();

    private static async Task AddVisitAsync(
        ApplicationDbContext dbContext,
        long travelerUserId,
        long poiId,
        int daysAgo)
    {
        dbContext.RecommendationBehaviorEvents.Add(RecommendationBehaviorEvent.Create(
            travelerUserId, poiId, 30L, RecommendationEventType.Like, null, null, false,
            RecommendationCaptureSource.Navigation, BehaviorNow.AddDays(-daysAgo), Guid.NewGuid()));
        await dbContext.SaveChangesAsync();
    }

    private static async Task AddRemovalAsync(
        ApplicationDbContext dbContext,
        long travelerUserId,
        long poiId,
        int daysAgo)
    {
        dbContext.RecommendationBehaviorEvents.Add(RecommendationBehaviorEvent.Create(
            travelerUserId, poiId, 30L, RecommendationEventType.Dislike, null, null, false,
            RecommendationCaptureSource.ItineraryEdit, BehaviorNow.AddDays(-daysAgo), Guid.NewGuid()));
        await dbContext.SaveChangesAsync();
    }

    private static async Task<PointOfInterest> SeedPoiWithLikeAsync(
        ApplicationDbContext dbContext,
        long travelerUserId,
        string name)
    {
        var poi = PointOfInterest.Create(PoiCategory.Create($"Category-{Guid.NewGuid():N}", null), name, 16m, 108m, 1, BehaviorNow);
        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        dbContext.RecommendationBehaviorEvents.Add(RecommendationBehaviorEvent.Create(
            travelerUserId, poi.Id, null, RecommendationEventType.Like, null, null, null,
            RecommendationCaptureSource.Explore, BehaviorNow, Guid.NewGuid()));
        await dbContext.SaveChangesAsync();
        return poi;
    }

    private static readonly DateTimeOffset BehaviorNow = new(2026, 11, 11, 4, 0, 0, TimeSpan.Zero);

    private static PoiRankingOrchestrator CreateOrchestrator(
        IApplicationDbContext dbContext,
        IPoiRankingProvider provider,
        bool providerEnabled,
        PersonalizationRankingOptions? options = null,
        ILogger<PoiRankingOrchestrator>? logger = null,
        bool withBehaviorProfile = false) =>
        new(
            new PersonalBehaviorFeatureAggregator(dbContext),
            provider,
            options ?? Options(),
            providerEnabled,
            logger ?? new RecordingLogger<PoiRankingOrchestrator>(),
            withBehaviorProfile
                ? new BehaviorProfileBuilder(
                    dbContext,
                    new FakeDateTimeProvider { UtcNow = BehaviorNow },
                    options ?? Options())
                : null);

    private static ApplicationDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private static PersonalizationRankingOptions Options(
        int maxProviderCandidates = 60,
        TimeSpan? providerTimeout = null) =>
        new()
        {
            MaxProviderCandidates = maxProviderCandidates,
            ProviderTimeout = providerTimeout ?? TimeSpan.FromSeconds(5),
        };

    private static PersonalizationRankingOptions TieOnlyOptions(
        int maxProviderCandidates,
        decimal baseWeight = 0.60m,
        decimal aiWeight = 0.40m) =>
        new()
        {
            CategoryAffinityWeight = 0m,
            TagAffinityWeight = 0m,
            BehaviorAffinityWeight = 1m,
            ScenicQualityWeight = 0m,
            PhotoQualityWeight = 0m,
            BaseWeight = baseWeight,
            AiWeight = aiWeight,
            MaxProviderCandidates = maxProviderCandidates,
        };

    private static PoiRankingInputCandidate Candidate(
        long poiId,
        int categoryId = 10,
        string? name = null,
        string categoryName = "Other",
        IReadOnlyCollection<string>? tags = null,
        decimal? scenicScore = 5m,
        decimal? photoRating = 5m,
        decimal distance = 5m,
        decimal? cost = 50m) =>
        new(
            poiId,
            categoryId,
            name ?? $"POI {poiId}",
            categoryName,
            tags ?? [],
            scenicScore,
            photoRating,
            distance,
            cost);

    private static Result<PoiRankingResult> InvalidResult(string scenario) => scenario switch
    {
        "duplicate" => Result.Success(new PoiRankingResult(
            [new PoiRankingItem(1L, 0.4m, null), new PoiRankingItem(1L, 0.5m, null)])),
        "unknown" => Result.Success(new PoiRankingResult(
            [new PoiRankingItem(1L, 0.4m, null), new PoiRankingItem(99L, 0.5m, null)])),
        "missing" => Result.Success(new PoiRankingResult(
            [new PoiRankingItem(1L, 0.4m, null)])),
        "extra" => Result.Success(new PoiRankingResult(
            [
                new PoiRankingItem(1L, 0.4m, null),
                new PoiRankingItem(2L, 0.5m, null),
                new PoiRankingItem(99L, 0.6m, null),
            ])),
        "below-range" => Result.Success(new PoiRankingResult(
            [new PoiRankingItem(1L, 0.4m, null), new PoiRankingItem(2L, -0.1m, null)])),
        "above-range" => Result.Success(new PoiRankingResult(
            [new PoiRankingItem(1L, 0.4m, null), new PoiRankingItem(2L, 1.1m, null)])),
        "null-value" => Result.Success<PoiRankingResult>(null!),
        "null-ranked" => Result.Success(new PoiRankingResult(null!)),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
    };

    private static string[] PublicPropertyNames<T>() =>
        typeof(T)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Select(property => property.Name)
            .ToArray();

    private sealed class RecordingProvider : IPoiRankingProvider
    {
        public Func<
            PoiRankingRequest,
            CancellationToken,
            Task<Result<PoiRankingResult>>>? Handler
        { get; init; }

        public int CallCount { get; private set; }

        public PoiRankingRequest? LastRequest { get; private set; }

        public Task<Result<PoiRankingResult>> RankAsync(
            PoiRankingRequest request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            return Handler?.Invoke(request, cancellationToken)
                ?? Task.FromResult(Result.Success(new PoiRankingResult(
                    request.Candidates
                        .Select(candidate => new PoiRankingItem(candidate.PoiId, 0.5m, null))
                        .ToArray())));
        }
    }

    private sealed record LogEntry(
        LogLevel Level,
        string Message,
        IReadOnlyDictionary<string, object?> Properties);

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var properties = state is IEnumerable<KeyValuePair<string, object?>> values
                ? values.ToDictionary(value => value.Key, value => value.Value)
                : new Dictionary<string, object?>();
            Entries.Add(new LogEntry(logLevel, formatter(state, exception), properties));
        }
    }
}