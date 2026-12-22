using System.Diagnostics.Metrics;
using System.Globalization;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Diagnostics;
using TripMate.Application.Features.Scheduling.Explanation;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.Preview;
using TripMate.Application.Features.Scheduling.Routing;
using TripMate.Application.Features.Scheduling.Shadow;
using TripMate.Application.Features.Scheduling.TimeOfDay;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;
using TripMate.Infrastructure.Routing;

namespace TripMate.Application.UnitTests.Features.Scheduling.Create;

[Collection("SchedulingFunnelTelemetry")]
public sealed class CreateSchedulingRequestCommandHandlerTests
{
    private readonly FakeDateTimeProvider _clock = new()
    {
        UtcNow = new DateTimeOffset(2026, 10, 20, 1, 0, 0, TimeSpan.Zero),
    };

    [Fact]
    public void ComputeRequestHash_WhenStartLocationNameIsOmittedOrWhitespace_MatchesPinnedLegacySha256()
    {
        // Pinned SHA-256 of the pre-ADR-0007 canonical payload (origin/develop, before StartLocationName existed):
        // "2026-10-20T01:00:00.0000000+00:00|Asia/Ho_Chi_Minh|16.0544|108.2022|16.0471|108.2068||True|480|Motorbike|10|500000|2,5|Auto"
        const string pinnedLegacyHash = "e7ef04a843daaba759211053aa2aa797ca45742113fa19e9cbaf075c876990f8";

        var legacyCommand = CreateCommand(Guid.Parse("11111111-1111-1111-1111-111111111111")) with
        {
            BudgetVnd = 500_000m,
            MandatoryPoiIds = [5L, 2L],
            RestPreference = RestPreference.Auto,
            StartLocationName = null,
        };

        var omittedHash = CreateSchedulingRequestCommandHandler.ComputeRequestHash(legacyCommand);
        var whitespaceHash = CreateSchedulingRequestCommandHandler.ComputeRequestHash(
            legacyCommand with { StartLocationName = "   \t  " });
        var namedHash = CreateSchedulingRequestCommandHandler.ComputeRequestHash(
            legacyCommand with { StartLocationName = "Chợ Cồn" });
        var paddedNamedHash = CreateSchedulingRequestCommandHandler.ComputeRequestHash(
            legacyCommand with { StartLocationName = "  Chợ Cồn  " });

        omittedHash.Should().Be(pinnedLegacyHash);
        whitespaceHash.Should().Be(pinnedLegacyHash);
        namedHash.Should().NotBe(pinnedLegacyHash);
        paddedNamedHash.Should().Be(namedHash);
    }

    [Fact]
    public void ComputeRequestHash_ChangesOnlyWhenAFlexibilityChoiceIsOn()
    {
        // Both literals were produced by the code as it was before the two choices existed.
        const string pinnedLegacyHash = "e7ef04a843daaba759211053aa2aa797ca45742113fa19e9cbaf075c876990f8";
        const string pinnedNamedHash = "74183dece24eb53cd11bda13863803f2331222a47c52f4d16cdc5fc907d5b731";

        var legacy = CreateCommand(Guid.Parse("11111111-1111-1111-1111-111111111111")) with
        {
            BudgetVnd = 500_000m,
            MandatoryPoiIds = [5L, 2L],
            RestPreference = RestPreference.Auto,
        };
        var named = legacy with { StartLocationName = "Chợ Cồn" };

        CreateSchedulingRequestCommandHandler.ComputeRequestHash(
                legacy with { AllowShorterVisits = false, LunchBreak = false })
            .Should().Be(pinnedLegacyHash);
        CreateSchedulingRequestCommandHandler.ComputeRequestHash(
                named with { AllowShorterVisits = false, LunchBreak = false })
            .Should().Be(pinnedNamedHash);

        string[] chosenHashes =
        [
            CreateSchedulingRequestCommandHandler.ComputeRequestHash(legacy with { AllowShorterVisits = true }),
            CreateSchedulingRequestCommandHandler.ComputeRequestHash(legacy with { LunchBreak = true }),
            CreateSchedulingRequestCommandHandler.ComputeRequestHash(
                legacy with { AllowShorterVisits = true, LunchBreak = true }),
        ];
        chosenHashes.Should().OnlyHaveUniqueItems().And.NotContain(pinnedLegacyHash);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task Handle_SimulatedReservationDeadlock_BoundsRetryWithoutProviderReplay(int failures, bool succeeds)
    {
        // This unit test checks retry policy only. Actual SQL 1205 is covered by the SQL Server suite.
        await using var context = TestDbContext.Create();
        await SeedSelectablePoiAsync(context);
        var requestLock = new DeadlockingSchedulingRequestLock(failures);
        var result = await CreateHandler(context, schedulingRequestLock: requestLock)
            .Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().Be(succeeds);
        requestLock.CallCount.Should().Be(succeeds ? failures + 2 : 3);
        if (!succeeds)
        {
            result.ErrorCode.Should().Be("planning.generation_contended");
            (await context.SchedulingRequests.CountAsync()).Should().Be(0);
        }
    }

    private sealed class DeadlockingSchedulingRequestLock(int failures) : ISchedulingRequestLock
    {
        public int CallCount { get; private set; }
        public Task AcquireAsync(long travelerUserId, Guid idempotencyKey, CancellationToken cancellationToken)
        {
            CallCount++;
            return CallCount <= failures
                ? Task.FromException(new InvalidOperationException("Wrapped persistence error", new SimulatedDeadlockException()))
                : Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Handle_ExplanationProviderSucceeds_PersistsAndReturnsValidatedText()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            BeforeCall = () => dbContext.IsExecutingSerializableTransaction.Should().BeFalse(),
            ResultFactory = input => Result.Success(new ItineraryExplanationResult(
                input.Items.Select(item => new ItineraryExplanationItemResult(
                    item.SequenceNo,
                    item.PoiId,
                    $"Giải thích cho mục {item.SequenceNo}.")).ToArray())),
        };
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [mandatoryPoi.Id],
        };
        int savesBeforeHandle = dbContext.SaveChangesAsyncCallCount;

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: EnabledExplanationOptions())
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        explanationProvider.CallCount.Should().Be(1);
        // Reservation, itinerary, the mandatory-POI behavior signal (UC-10 item 6), then the explanations.
        dbContext.SaveChangesAsyncCallCount.Should().Be(savesBeforeHandle + 4);
        RecommendationBehaviorEvent signal = await dbContext.RecommendationBehaviorEvents.AsNoTracking().SingleAsync();
        signal.EventType.Should().Be(RecommendationEventType.Like);
        signal.Source.Should().Be(RecommendationCaptureSource.SchedulingRequest);
        signal.PointOfInterestId.Should().Be(mandatoryPoi.Id);
        signal.TravelerUserId.Should().Be(command.TravelerUserId);
        signal.ItineraryId.Should().BeNull();
        signal.WasMandatory.Should().BeTrue();
        result.Value.Items.Should().OnlyContain(item =>
            item.FriendlyExplanation == $"Giải thích cho mục {item.SequenceNo}.");
        ItineraryItem persisted = await dbContext.ItineraryItems.SingleAsync();
        persisted.FriendlyExplanation.Should().Be("Giải thích cho mục 1.");
        persisted.RecommendationReason.Should().Be(
            result.Value.Items.Single().RecommendationReason);
    }

    [Fact]
    public async Task Handle_ExplanationProviderDisabled_PersistsAndReturnsFallbackWithoutCallingProvider()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider();
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationLogger: logger)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        explanationProvider.CallCount.Should().Be(0);
        string fallback = result.Value.Items.Should().ContainSingle().Subject.FriendlyExplanation!;
        fallback.Should().NotBeNullOrWhiteSpace().And.Contain(mandatoryPoi.Name);
        (await dbContext.ItineraryItems.SingleAsync()).FriendlyExplanation.Should().Be(fallback);
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Information);
        log.Properties["Outcome"].Should().Be("provider-skipped");
    }

    // Background mode (specs/UC-10-background-explanation-spec.md, B1 and B6-B8): the request answers with the
    // template sentences and hands the itinerary to the waiting list; it never waits for the AI.

    [Fact]
    public async Task Handle_BackgroundMode_AnswersWithTemplatesAndQueuesTheItinerary()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = ValidExplanationResult,
        };
        var queue = new RecordingExplanationQueue();
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: BackgroundExplanationOptions(),
                explanationLogger: logger,
                explanationQueue: queue)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        explanationProvider.CallCount.Should().Be(0, "the request never waits for the AI in background mode");
        result.Value.ExplanationPending.Should().BeTrue();
        string template = result.Value.Items.Should().ContainSingle().Subject.FriendlyExplanation!;
        template.Should().NotBeNullOrWhiteSpace().And.Contain(mandatoryPoi.Name);
        ItineraryItem persisted = await dbContext.ItineraryItems.AsNoTracking().SingleAsync();
        persisted.FriendlyExplanation.Should().Be(template);

        // B4: the job carries each item's id and the template sentence saved for it.
        ItineraryExplanationJob job = queue.Jobs.Should().ContainSingle().Subject;
        job.ItineraryId.Should().Be(result.Value.ItineraryId);
        job.Input.Items.Should().ContainSingle().Which.PoiId.Should().Be(mandatoryPoi.Id);
        job.Items.Should().Equal(
            new ItineraryExplanationJobItem(persisted.Id, persisted.SequenceNo, template));
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Information);
        log.Properties["Outcome"].Should().Be("queued");
        log.Properties["FallbackUsed"].Should().Be(true);
    }

    [Fact]
    public async Task Handle_BackgroundMode_WhenTheWaitingListIsFull_KeepsTheTemplatesAndIsNotPending()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = ValidExplanationResult,
        };
        var queue = new RecordingExplanationQueue { Accept = false };
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: BackgroundExplanationOptions(),
                explanationLogger: logger,
                explanationQueue: queue)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ExplanationPending.Should().BeFalse();
        queue.Offered.Should().Be(1);
        queue.Jobs.Should().BeEmpty();
        explanationProvider.CallCount.Should().Be(0);
        string template = result.Value.Items.Should().ContainSingle().Subject.FriendlyExplanation!;
        (await dbContext.ItineraryItems.AsNoTracking().SingleAsync()).FriendlyExplanation.Should().Be(template);
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Warning);
        log.Properties["Outcome"].Should().Be("queue-full");
    }

    [Fact]
    public async Task Handle_BackgroundModeWhileExplanationsAreDisabled_QueuesNothing()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = ValidExplanationResult,
        };
        var queue = new RecordingExplanationQueue();
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: new ItineraryExplanationExecutionOptions
                {
                    Enabled = false,
                    BackgroundEnabled = true,
                },
                explanationLogger: logger,
                explanationQueue: queue)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ExplanationPending.Should().BeFalse();
        queue.Offered.Should().Be(0);
        explanationProvider.CallCount.Should().Be(0);
        result.Value.Items.Should().ContainSingle().Which.FriendlyExplanation.Should().NotBeNullOrWhiteSpace();
        logger.Entries.Should().ContainSingle().Which.Properties["Outcome"].Should().Be("provider-skipped");
    }

    [Fact]
    public async Task Handle_BackgroundModeWithoutAWaitingList_KeepsTheTemplatesAndStillDoesNotWaitForTheAi()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = ValidExplanationResult,
        };
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: BackgroundExplanationOptions(),
                explanationLogger: logger)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ExplanationPending.Should().BeFalse();
        explanationProvider.CallCount.Should().Be(0);
        result.Value.Items.Should().ContainSingle().Which.FriendlyExplanation.Should().NotBeNullOrWhiteSpace();
        logger.Entries.Should().ContainSingle().Which.Properties["Outcome"].Should().Be("provider-skipped");
    }

    [Fact]
    public async Task Handle_InlineMode_IsNeverPendingAndLeavesTheWaitingListAlone()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = ValidExplanationResult,
        };
        var queue = new RecordingExplanationQueue();

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: EnabledExplanationOptions(),
                explanationQueue: queue)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ExplanationPending.Should().BeFalse();
        explanationProvider.CallCount.Should().Be(1);
        queue.Offered.Should().Be(0);
        result.Value.Items.Should().ContainSingle().Which.FriendlyExplanation.Should().Be("Nội dung AI cho mục 1.");
    }

    [Fact]
    public async Task Handle_BackgroundMode_AReplayIsNotQueuedAgain()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = ValidExplanationResult,
        };
        var queue = new RecordingExplanationQueue();
        var handler = CreateHandler(
            dbContext,
            explanationProvider: explanationProvider,
            explanationOptions: BackgroundExplanationOptions(),
            explanationQueue: queue);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [mandatoryPoi.Id],
        };

        var first = await handler.Handle(command, CancellationToken.None);
        var replay = await handler.Handle(command, CancellationToken.None);

        first.Value.ExplanationPending.Should().BeTrue();
        replay.IsSuccess.Should().BeTrue();
        replay.Value.ItineraryId.Should().Be(first.Value.ItineraryId);
        replay.Value.ExplanationPending.Should().BeFalse();
        replay.Value.Items.Select(item => item.FriendlyExplanation)
            .Should().Equal(first.Value.Items.Select(item => item.FriendlyExplanation));
        queue.Offered.Should().Be(1);
        explanationProvider.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_BackgroundMode_WhenTheTemplatesCannotBeSaved_QueuesNothing()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var queue = new RecordingExplanationQueue();
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();
        // Reservation, itinerary and the mandatory-POI behavior signal save first; the fourth save writes the
        // template sentences.
        int explanationSave = dbContext.SaveChangesAsyncCallCount + 4;
        dbContext.SaveChangesAttemptFailureFactory = attempt =>
            attempt == explanationSave ? new DbUpdateException("The database is unavailable.") : null;

        var result = await CreateHandler(
                dbContext,
                explanationProvider: new RecordingItineraryExplanationProvider(),
                explanationOptions: BackgroundExplanationOptions(),
                explanationLogger: logger,
                explanationQueue: queue)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        dbContext.SaveChangesAttemptFailureFactory = null;
        result.IsSuccess.Should().BeTrue();
        result.Value.ExplanationPending.Should().BeFalse();
        queue.Offered.Should().Be(0, "a sentence that was never saved cannot be recognized by the worker later");
        (await dbContext.ItineraryItems.AsNoTracking().SingleAsync()).FriendlyExplanation.Should().BeNull();
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Warning);
        log.Properties["Outcome"].Should().Be("persistence-failed");
    }

    [Theory]
    [InlineData(ExplanationProviderErrorCodes.Network, "network")]
    [InlineData(ExplanationProviderErrorCodes.Quota, "quota")]
    [InlineData(ExplanationProviderErrorCodes.ServerError, "server-error")]
    [InlineData(ExplanationProviderErrorCodes.InvalidResponse, "invalid-response")]
    public async Task Handle_ExplanationProviderFailure_UsesWholeItineraryFallback(
        string errorCode,
        string expectedOutcome)
    {
        await using var dbContext = TestDbContext.Create();
        await using var disabledContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var disabledPoi = await SeedSelectablePoiAsync(disabledContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = _ => Result.Failure<ItineraryExplanationResult>(
                errorCode,
                "api-key-sentinel provider-request-payload-sentinel"),
        };
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();
        Guid key = Guid.NewGuid();

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: EnabledExplanationOptions(),
                explanationLogger: logger)
            .Handle(CreateCommand(key) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);
        var disabled = await CreateHandler(
                disabledContext,
                explanationProvider: new RecordingItineraryExplanationProvider())
            .Handle(CreateCommand(key) with
            {
                MandatoryPoiIds = [disabledPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        disabled.IsSuccess.Should().BeTrue();
        explanationProvider.CallCount.Should().Be(1);
        result.Value.Items.Select(SchedulingInvariant).Should().Equal(
            disabled.Value.Items.Select(SchedulingInvariant));
        string fallback = result.Value.Items.Should().ContainSingle().Subject.FriendlyExplanation!;
        fallback.Should().NotBeNullOrWhiteSpace().And.Contain(mandatoryPoi.Name);
        (await dbContext.ItineraryItems.SingleAsync()).FriendlyExplanation.Should().Be(fallback);
        disabled.Value.Items.Single().FriendlyExplanation.Should().Be(fallback);
        LogEntry entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Properties["Outcome"].Should().Be(expectedOutcome);
        entry.Properties["FallbackUsed"].Should().Be(true);
        entry.Properties["TimedOut"].Should().Be(false);
        entry.Message.Should().NotContain("api-key-sentinel")
            .And.NotContain("provider-request-payload-sentinel");
    }

    [Fact]
    public async Task Handle_ExplanationSuccess_LogsOnlySafeOutcomeMetadata()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(
            42,
            "[\"api-key-sentinel\",\"provider-request-payload-sentinel\"]",
            _clock.UtcNow));
        await dbContext.SaveChangesAsync();
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = input => Result.Success(new ItineraryExplanationResult(
                input.Items.Select(item => new ItineraryExplanationItemResult(
                    item.SequenceNo,
                    item.PoiId,
                    "private-explanation-text")).ToArray())),
        };

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: EnabledExplanationOptions(),
                explanationLogger: logger)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        LogEntry entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Information);
        entry.Properties.Keys.Where(key => key != "{OriginalFormat}").Should().BeEquivalentTo(
            "Provider",
            "Enabled",
            "ItemCount",
            "LatencyMs",
            "Outcome",
            "FallbackUsed",
            "TimedOut");
        entry.Properties["Outcome"].Should().Be("success");
        entry.Message.Should().NotContain("private-explanation-text")
            .And.NotContain("api-key-sentinel")
            .And.NotContain("provider-request-payload-sentinel")
            .And.NotContain("42");
    }

    [Fact]
    public async Task Handle_ExplanationProviderTimesOut_UsesFallback()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            AsyncResultFactory = async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("Unreachable after timeout.");
            },
        };
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: new ItineraryExplanationExecutionOptions
                {
                    Enabled = true,
                    ProviderTimeout = TimeSpan.FromMilliseconds(20),
                },
                explanationLogger: logger)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        explanationProvider.CallCount.Should().Be(1);
        result.Value.Items.Should().ContainSingle().Which.FriendlyExplanation
            .Should().NotBeNullOrWhiteSpace().And.Contain(mandatoryPoi.Name);
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Warning);
        log.Properties["Outcome"].Should().Be("timeout");
        log.Properties["FallbackUsed"].Should().Be(true);
        log.Properties["TimedOut"].Should().Be(true);
    }

    [Fact]
    public async Task Handle_CallerCancelsDuringExplanation_PropagatesCancellation()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var providerStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            AsyncResultFactory = async (_, cancellationToken) =>
            {
                providerStarted.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("Unreachable after cancellation.");
            },
        };
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();
        using var callerCancellation = new CancellationTokenSource();
        int savesBeforeHandle = dbContext.SaveChangesAsyncCallCount;
        Task<Result<SchedulingResponseDto>> operation = CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: new ItineraryExplanationExecutionOptions
                {
                    Enabled = true,
                    ProviderTimeout = TimeSpan.FromSeconds(30),
                },
                explanationLogger: logger)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, callerCancellation.Token);
        await providerStarted.Task;

        // Caller token is cancelled only AFTER T1 completion (provider was invoked in T2)
        callerCancellation.Cancel();

        // OperationCanceledException propagates
        Func<Task> action = () => operation;
        await action.Should().ThrowAsync<OperationCanceledException>();
        explanationProvider.CallCount.Should().Be(1);

        // Cancellation is NOT converted into timeout, fallback, or invalid-response
        logger.Entries.Should().BeEmpty();

        // SchedulingRequest remains Completed in committed T1 transaction
        dbContext.TransactionExecutionCount.Should().Be(2);
        var persistedRequest = await dbContext.SchedulingRequests.SingleAsync();
        persistedRequest.Status.Should().Be(SchedulingRequestStatus.Completed);

        // Itinerary remains persisted (no scheduling rollback)
        var persistedItinerary = await dbContext.Itineraries.Include(i => i.Items).SingleAsync();
        persistedItinerary.Should().NotBeNull();
        persistedItinerary.Items.Should().HaveCount(1);

        // FriendlyExplanation remains NULL; no fallback persistence occurred
        persistedItinerary.Items.Single().FriendlyExplanation.Should().BeNull();
        // Reservation, itinerary and the mandatory-POI behavior signal (UC-10 item 6); nothing after the cancel.
        dbContext.SaveChangesAsyncCallCount.Should().Be(savesBeforeHandle + 3);
    }

    [Fact]
    public async Task Handle_ExplanationPersistenceException_LogsWarningAndDoesNotFailSchedulingResult()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            BeforeCall = () => dbContext.ThrowOnSaveConcurrency = true,
            ResultFactory = input => Result.Success(new ItineraryExplanationResult(
                input.Items.Select(item => new ItineraryExplanationItemResult(
                    item.SequenceNo,
                    item.PoiId,
                    "Generated explanation.")).ToArray())),
        };
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();
        int savesBeforeHandle = dbContext.SaveChangesAsyncCallCount;

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: EnabledExplanationOptions(),
                explanationLogger: logger)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        // 1 & 2. T1 SaveChanges succeeded and transaction committed
        dbContext.TransactionExecutionCount.Should().Be(2);
        // 11 & 12. Exactly one T2 persistence attempt occurred; NO retry (reservation = 1 save; T1 = the itinerary
        // and the mandatory-POI behavior signal of UC-10 item 6 = 2 saves; T2 = 1 failed save)
        dbContext.SaveChangesAsyncCallCount.Should().Be(savesBeforeHandle + 4);

        // 4. Handler still preserves the successful scheduling result
        result.IsSuccess.Should().BeTrue();
        // 9. Original create result still contains the already-computed explanation
        result.Value.Items.Should().ContainSingle().Which.FriendlyExplanation.Should().Be("Generated explanation.");

        // 13. Failed tracked T2 state is cleared / does not poison later DB reads
        dbContext.ChangeTracker.Entries().Should().BeEmpty();
        dbContext.ThrowOnSaveConcurrency = false;

        // 5. SchedulingRequest remains Completed
        var persistedRequest = await dbContext.SchedulingRequests.AsNoTracking().SingleAsync();
        persistedRequest.Status.Should().Be(SchedulingRequestStatus.Completed);

        // 6. Itinerary remains persisted
        var persistedItinerary = await dbContext.Itineraries.AsNoTracking().Include(i => i.Items).SingleAsync();
        persistedItinerary.Id.Should().Be(result.Value.ItineraryId);
        persistedItinerary.Items.Should().HaveCount(1);

        // 7. Scheduling item values remain unchanged
        var persistedItem = persistedItinerary.Items.Single();
        var responseItem = result.Value.Items.Single();
        persistedItem.PointOfInterestId.Should().Be(responseItem.PoiId);
        persistedItem.SequenceNo.Should().Be(responseItem.SequenceNo);
        persistedItem.PlannedArrivalUtc.Should().Be(responseItem.PlannedArrival);
        persistedItem.PlannedDepartureUtc.Should().Be(responseItem.PlannedDeparture);
        persistedItem.StayDurationMinutes.Should().Be(responseItem.StayDurationMinutes);
        persistedItem.EstimatedCost.Should().Be(responseItem.EstimatedCost);
        persistedItem.IsMandatory.Should().Be(responseItem.IsMandatory);
        persistedItem.TravelDurationToNextMinutes.Should().Be(responseItem.TravelDurationToNextMinutes);
        persistedItem.RecommendationReason.Should().Be(responseItem.RecommendationReason);

        // 8. FriendlyExplanation remains NULL in persisted state
        persistedItem.FriendlyExplanation.Should().BeNull();

        // 10. Outcome persistence-failed is logged at Warning
        logger.Entries.Should().HaveCount(2);
        LogEntry entry = logger.Entries.Last();
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Properties["Outcome"].Should().Be("persistence-failed");
        entry.Properties["FallbackUsed"].Should().Be(false);

        var freshRead = await dbContext.ItineraryItems.AsNoTracking().SingleAsync();
        freshRead.FriendlyExplanation.Should().BeNull();
        freshRead.PointOfInterestId.Should().Be(mandatoryPoi.Id);
    }

    [Fact]
    public async Task Handle_ExplanationValidatorRejectsResult_UsesFallbackForEveryItem()
    {
        await using var dbContext = TestDbContext.Create();
        var firstPoi = await SeedSelectablePoiAsync(dbContext, "First", 16.0471m, 108.2068m);
        var secondPoi = await SeedSelectablePoiAsync(dbContext, "Second", 16.0472m, 108.2069m);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = input => Result.Success(new ItineraryExplanationResult(
                input.Items.Select((item, index) => new ItineraryExplanationItemResult(
                    item.SequenceNo,
                    index == 0 ? item.PoiId : 999_999L,
                    $"Provider text {index}.")).ToArray())),
        };

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: EnabledExplanationOptions())
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [firstPoi.Id, secondPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().HaveCount(2)
            .And.OnlyContain(item => !string.IsNullOrWhiteSpace(item.FriendlyExplanation));
        (await dbContext.ItineraryItems.ToArrayAsync()).Should().OnlyContain(item =>
            !string.IsNullOrWhiteSpace(item.FriendlyExplanation));
    }

    [Fact]
    public async Task Handle_ExplanationInput_MapsAvailableMissingAndPoiLessRestMetadata()
    {
        await using var dbContext = TestDbContext.Create();
        var availablePoi = CreateSelectablePoi(
            PoiCategory.Create("Nature", null),
            "Riverside park",
            16.0471m,
            108.2068m,
            "https://example.com/riverside");
        availablePoi.AddTag(Tag.Create(" River Walk "));
        availablePoi.AddTag(Tag.Create("RIVER WALK"));
        var missingMetadataPoi = CreateSelectablePoi(
            PoiCategory.Create("Culture", null),
            "Late activation",
            16.0472m,
            108.2069m,
            "https://example.com/late");
        var rankingTrigger = CreateSelectablePoi(
            PoiCategory.Create("Culture", null),
            "Ranking trigger",
            16.0473m,
            108.2070m,
            "https://example.com/trigger");
        dbContext.PointsOfInterest.AddRange(availablePoi, missingMetadataPoi, rankingTrigger);
        await dbContext.SaveChangesAsync();
        dbContext.Entry(availablePoi).Property(poi => poi.AverageVisitDurationMinutes)
            .CurrentValue = 120;
        dbContext.Entry(missingMetadataPoi).Property(poi => poi.AverageVisitDurationMinutes)
            .CurrentValue = 120;
        await dbContext.SaveChangesAsync();
        var rankingProvider = new RecordingPoiRankingProvider();
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = ValidExplanationResult,
        };

        var result = await CreateHandler(
                dbContext,
                rankingProvider: rankingProvider,
                explanationProvider: explanationProvider,
                explanationOptions: EnabledExplanationOptions())
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                AvailableMinutes = 480,
                MandatoryPoiIds = [availablePoi.Id, missingMetadataPoi.Id],
                RestPreference = RestPreference.Frequent,
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        ItineraryExplanationInput input = explanationProvider.LastInput!;
        ItineraryExplanationItem available = input.Items.Single(item =>
            item.PoiId == availablePoi.Id && item.Kind == ItineraryItemKind.Visit);
        available.PoiName.Should().Be("Riverside park");
        available.CategoryName.Should().Be("Nature");
        available.TagNames.Should().ContainSingle();
        TravelerPreferenceScoring.NormalizePreferenceToken(available.TagNames.Single())
            .Should().Be("river walk");
        ItineraryExplanationItem missing = input.Items.Single(item =>
            item.PoiId == missingMetadataPoi.Id);
        missing.CategoryName.Should().Be("Culture");
        missing.TagNames.Should().BeEmpty();
        ItineraryExplanationItem freeRest = input.Items.First(item =>
            item.Kind == ItineraryItemKind.Rest && item.PoiId is null);
        freeRest.PoiName.Should().BeNull();
        freeRest.CategoryName.Should().BeNull();
        freeRest.TagNames.Should().BeEmpty();
        result.Value.Items.Select(item => item.PoiId)
            .Should().Contain([availablePoi.Id, missingMetadataPoi.Id]);
    }

    [Fact]
    public async Task Handle_RestStop_ShowsItsReasonInVietnamese_InTheResponseAndTheSavedItinerary()
    {
        // Decision 2026-11-11: visit reasons are Vietnamese, so the rest reason must not be the solver's English code.
        await using var dbContext = TestDbContext.Create();
        var first = CreateSelectablePoi(
            PoiCategory.Create("Nature", null), "Riverside park", 16.0471m, 108.2068m, "https://example.com/riverside");
        var second = CreateSelectablePoi(
            PoiCategory.Create("Culture", null), "Old quarter", 16.0472m, 108.2069m, "https://example.com/quarter");
        dbContext.PointsOfInterest.AddRange(first, second);
        await dbContext.SaveChangesAsync();
        dbContext.Entry(first).Property(poi => poi.AverageVisitDurationMinutes).CurrentValue = 120;
        dbContext.Entry(second).Property(poi => poi.AverageVisitDurationMinutes).CurrentValue = 120;
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                AvailableMinutes = 480,
                MandatoryPoiIds = [first.Id, second.Id],
                RestPreference = RestPreference.Frequent,
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var shownRests = result.Value.Items.Where(item => item.ItemKind == ItineraryItemKind.Rest).ToArray();
        shownRests.Should().NotBeEmpty();
        shownRests.Should().OnlyContain(item => item.RecommendationReason == "Nghỉ tự do");
        var savedRests = await dbContext.ItineraryItems
            .AsNoTracking()
            .Where(item => item.Kind == ItineraryItemKind.Rest)
            .ToListAsync();
        savedRests.Should().HaveSameCount(shownRests);
        savedRests.Should().OnlyContain(item => item.RecommendationReason == "Nghỉ tự do");
    }

    [Fact]
    public async Task Handle_InfeasibleScheduling_DoesNotCallExplanationProvider()
    {
        await using var dbContext = TestDbContext.Create();
        var explanationProvider = new RecordingItineraryExplanationProvider();

        var result = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: EnabledExplanationOptions())
            .Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        explanationProvider.CallCount.Should().Be(0);
    }

    [Theory]
    [InlineData(RouteDurationProviderFailureKind.Timeout)]
    [InlineData(RouteDurationProviderFailureKind.Unavailable)]
    public async Task Handle_WhenRoutingProviderFails_ReturnsControlledFailureWithoutPartialPersistence(
        RouteDurationProviderFailureKind failureKind)
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();
        int savesBeforeHandle = dbContext.SaveChangesAsyncCallCount;

        var result = await CreateHandler(
                dbContext,
                routeDurationProvider: new FailingRouteDurationProvider(failureKind),
                explanationLogger: logger)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(SchedulingErrorCodes.RoutingProviderUnavailable);
        result.ErrorMessage.Should().Be("Dịch vụ chỉ đường đang tạm thời không khả dụng. Vui lòng thử lại sau.");
        dbContext.SaveChangesAsyncCallCount.Should().Be(savesBeforeHandle + 2);
        var releasedRequest = await dbContext.SchedulingRequests.SingleAsync();
        releasedRequest.Status.Should().Be(SchedulingRequestStatus.Pending);
        releasedRequest.GenerationOwnerId.Should().BeNull();
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
        (await dbContext.ItineraryItems.CountAsync()).Should().Be(0);
        dbContext.ClearTrackedEntities();
        dbContext.ChangeTracker.Entries().Should().BeEmpty();
        LogEntry log = logger.Entries.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Warning);
        log.Properties["Provider"].Should().Be("Mapbox");
        log.Properties["Operation"].Should().Be("duration-matrix");
        log.Properties["Category"].Should().Be(failureKind);
    }

    [Fact]
    public async Task Handle_RoutingFailureWithCallerCancellation_ReleasesReservationAndPropagatesCancellation()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        using var callerCancellation = new CancellationTokenSource();
        var handler = CreateHandler(
            dbContext,
            routeDurationProvider: new CallerCancelingFailingRouteDurationProvider(callerCancellation));

        Func<Task> act = async () => await handler.Handle(
            CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            },
            callerCancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        var releasedRequest = await dbContext.SchedulingRequests.SingleAsync();
        releasedRequest.Status.Should().Be(SchedulingRequestStatus.Pending);
        releasedRequest.GenerationOwnerId.Should().BeNull();
        releasedRequest.GenerationLeaseExpiresAtUtc.Should().BeNull();
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_UnexpectedPreparationFailure_ReleasesReservationAndRethrowsOriginalException()
    {
        using var metrics = new FunnelMetricCapture();
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var originalException = new InvalidOperationException("unexpected preparation failure");
        var handler = CreateHandler(
            dbContext,
            routeDurationProvider: new UnexpectedFailureRouteDurationProvider(originalException));

        Func<Task> act = async () => await handler.Handle(
            CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            },
            CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which
            .Should().BeSameAs(originalException);
        var releasedRequest = await dbContext.SchedulingRequests.SingleAsync();
        releasedRequest.Status.Should().Be(SchedulingRequestStatus.Pending);
        releasedRequest.GenerationOwnerId.Should().BeNull();
        releasedRequest.GenerationLeaseExpiresAtUtc.Should().BeNull();
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
        metrics.Attempts.Should().ContainSingle()
            .Which.Should().Be("initial:unexpected_failure");
    }

    [Fact]
    public async Task Handle_NonCallerOperationCanceledException_ReleasesReservationAndRethrowsOriginalException()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var originalException = new OperationCanceledException("provider canceled independently");
        var handler = CreateHandler(
            dbContext,
            routeDurationProvider: new UnexpectedFailureRouteDurationProvider(originalException));

        Func<Task> act = async () => await handler.Handle(
            CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            },
            CancellationToken.None);

        (await act.Should().ThrowAsync<OperationCanceledException>()).Which
            .Should().BeSameAs(originalException);
        var releasedRequest = await dbContext.SchedulingRequests.SingleAsync();
        releasedRequest.Status.Should().Be(SchedulingRequestStatus.Pending);
        releasedRequest.GenerationOwnerId.Should().BeNull();
        releasedRequest.GenerationLeaseExpiresAtUtc.Should().BeNull();
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_CallerCancellationDuringPreparation_ReleasesReservationAndRethrowsCancellation()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        using var callerCancellation = new CancellationTokenSource();
        var handler = CreateHandler(
            dbContext,
            routeDurationProvider: new CallerCancelingRouteDurationProvider(callerCancellation));

        Func<Task> act = async () => await handler.Handle(
            CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            },
            callerCancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        var releasedRequest = await dbContext.SchedulingRequests.SingleAsync();
        releasedRequest.Status.Should().Be(SchedulingRequestStatus.Pending);
        releasedRequest.GenerationOwnerId.Should().BeNull();
        releasedRequest.GenerationLeaseExpiresAtUtc.Should().BeNull();
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_UnexpectedPreparationFailure_WhenReleaseFails_PreservesOriginalException()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var originalException = new InvalidOperationException("unexpected preparation failure");
        var schedulingLock = new FailOnSecondAcquireSchedulingRequestLock();
        var handler = CreateHandler(
            dbContext,
            routeDurationProvider: new UnexpectedFailureRouteDurationProvider(originalException),
            schedulingRequestLock: schedulingLock);

        Func<Task> act = async () => await handler.Handle(
            CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            },
            CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which
            .Should().BeSameAs(originalException);
        schedulingLock.CallCount.Should().Be(2);
        var leasedRequest = await dbContext.SchedulingRequests.AsNoTracking().SingleAsync();
        leasedRequest.Status.Should().Be(SchedulingRequestStatus.Processing);
        leasedRequest.GenerationOwnerId.Should().NotBeNull();
        leasedRequest.GenerationLeaseExpiresAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task Handle_UnexpectedFinalizeFailure_ReleasesReservationAndRethrowsOriginalException()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var originalException = new InvalidOperationException("unexpected finalize failure");
        var schedulingLock = new FailSecondAcquireOnceSchedulingRequestLock(originalException);
        var handler = CreateHandler(
            dbContext,
            schedulingRequestLock: schedulingLock);

        Func<Task> act = async () => await handler.Handle(
            CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            },
            CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which
            .Should().BeSameAs(originalException);
        schedulingLock.CallCount.Should().Be(3);
        var releasedRequest = await dbContext.SchedulingRequests.AsNoTracking().SingleAsync();
        releasedRequest.Status.Should().Be(SchedulingRequestStatus.Pending);
        releasedRequest.GenerationOwnerId.Should().BeNull();
        releasedRequest.GenerationLeaseExpiresAtUtc.Should().BeNull();
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_FinalizeCommitFailure_DoesNotEmitSuccessAndEmitsUnexpectedFailure()
    {
        using var metrics = new FunnelMetricCapture();
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var commitFailure = new InvalidOperationException("finalize commit failure");
        dbContext.SerializableTransactionCompletionFailureFactory = executionCount =>
            executionCount == 2 ? commitFailure : null;
        var handler = CreateHandler(dbContext);

        Func<Task> act = async () => await handler.Handle(
            CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            },
            CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which
            .Should().BeSameAs(commitFailure);
        metrics.Attempts.Should().ContainSingle()
            .Which.Should().Be("initial:unexpected_failure");
        metrics.Attempts.Should().NotContain("initial:success");
    }

    [Fact]
    public async Task Handle_CallerCancellationDuringFinalize_ReleasesReservationAndRethrowsCancellation()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        using var callerCancellation = new CancellationTokenSource();
        var schedulingLock = new CancelSecondAcquireOnceSchedulingRequestLock(callerCancellation);
        var handler = CreateHandler(
            dbContext,
            schedulingRequestLock: schedulingLock);

        Func<Task> act = async () => await handler.Handle(
            CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            },
            callerCancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        schedulingLock.CallCount.Should().Be(3);
        var releasedRequest = await dbContext.SchedulingRequests.AsNoTracking().SingleAsync();
        releasedRequest.Status.Should().Be(SchedulingRequestStatus.Pending);
        releasedRequest.GenerationOwnerId.Should().BeNull();
        releasedRequest.GenerationLeaseExpiresAtUtc.Should().BeNull();
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_AfterTransientRoutingFailure_SameKeyCanBeRetriedSuccessfully()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var routeProvider = new FailOnceRouteDurationProvider();
        var handler = CreateHandler(dbContext, routeDurationProvider: routeProvider);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [mandatoryPoi.Id],
        };

        var first = await handler.Handle(command, CancellationToken.None);
        var retry = await handler.Handle(command, CancellationToken.None);

        first.IsFailure.Should().BeTrue();
        first.ErrorCode.Should().Be(SchedulingErrorCodes.RoutingProviderUnavailable);
        retry.IsSuccess.Should().BeTrue();
        routeProvider.CallCount.Should().Be(2);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(1);
        (await dbContext.Itineraries.CountAsync()).Should().Be(1);
        (await dbContext.ItineraryItems.CountAsync()).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Handle_Replay_ReturnsPersistedExplanationWithoutSecondProviderCall()
    {
        await using var dbContext = TestDbContext.Create();
        await AddUnmatchedTravelerInterestAsync(dbContext);
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        await SeedSelectablePoiAsync(dbContext, "Optional riverside", 16.0472m, 108.2069m);
        var routeProvider = new RecordingRouteDurationProvider();
        var rankingProvider = new RecordingPoiRankingProvider();
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = ValidExplanationResult,
        };
        var handler = CreateHandler(
            dbContext,
            routeDurationProvider: routeProvider,
            rankingProvider: rankingProvider,
            explanationProvider: explanationProvider,
            explanationOptions: EnabledExplanationOptions());
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [mandatoryPoi.Id],
        };

        var first = await handler.Handle(command, CancellationToken.None);
        int savesAfterFirst = dbContext.SaveChangesAsyncCallCount;
        int schedulingRequestsAfterFirst = await dbContext.SchedulingRequests.CountAsync();
        int itinerariesAfterFirst = await dbContext.Itineraries.CountAsync();
        int itineraryItemsAfterFirst = await dbContext.ItineraryItems.CountAsync();
        var replay = await handler.Handle(command, CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        replay.IsSuccess.Should().BeTrue();
        replay.Value.Should().BeEquivalentTo(first.Value, options => options.WithStrictOrdering());
        replay.Value.SchedulingRequestId.Should().Be(first.Value.SchedulingRequestId);
        replay.Value.ItineraryId.Should().Be(first.Value.ItineraryId);
        routeProvider.CallCount.Should().Be(1);
        rankingProvider.CallCount.Should().Be(1);
        explanationProvider.CallCount.Should().Be(1);
        dbContext.SaveChangesAsyncCallCount.Should().Be(savesAfterFirst);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(schedulingRequestsAfterFirst);
        (await dbContext.Itineraries.CountAsync()).Should().Be(itinerariesAfterFirst);
        (await dbContext.ItineraryItems.CountAsync()).Should().Be(itineraryItemsAfterFirst);
        replay.Value.Items.Select(item => item.FriendlyExplanation)
            .Should().Equal(first.Value.Items.Select(item => item.FriendlyExplanation));
    }

    [Fact]
    public async Task Handle_Replay_WhenPersistedFriendlyExplanationIsNull_ReturnsNullWithoutCallingProviderOrBackfilling()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            BeforeCall = () => dbContext.ThrowOnSaveConcurrency = true,
            ResultFactory = ValidExplanationResult,
        };
        var logger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();
        Guid key = Guid.NewGuid();
        var command = CreateCommand(key) with
        {
            MandatoryPoiIds = [mandatoryPoi.Id],
        };

        // First handle: T2 persistence fails so FriendlyExplanation remains NULL in DB
        var firstResult = await CreateHandler(
                dbContext,
                explanationProvider: explanationProvider,
                explanationOptions: EnabledExplanationOptions(),
                explanationLogger: logger)
            .Handle(command, CancellationToken.None);

        firstResult.IsSuccess.Should().BeTrue();
        explanationProvider.CallCount.Should().Be(1);
        (await dbContext.ItineraryItems.SingleAsync()).FriendlyExplanation.Should().BeNull();

        // Clear concurrency exception flag and prepare replay handler
        dbContext.ThrowOnSaveConcurrency = false;
        var replayProvider = new RecordingItineraryExplanationProvider();
        var replayLogger = new RecordingLogger<CreateSchedulingRequestCommandHandler>();
        int saveCountBeforeReplay = dbContext.SaveChangesAsyncCallCount;

        var replayResult = await CreateHandler(
                dbContext,
                explanationProvider: replayProvider,
                explanationOptions: EnabledExplanationOptions(),
                explanationLogger: replayLogger)
            .Handle(command, CancellationToken.None);

        // 1. return the existing scheduling result
        replayResult.IsSuccess.Should().BeTrue();
        replayResult.Value.ItineraryId.Should().Be(firstResult.Value.ItineraryId);
        // 2. FriendlyExplanation remains null
        replayResult.Value.Items.Should().ContainSingle().Which.FriendlyExplanation.Should().BeNull();
        // 3. explanation provider call count = 0
        replayProvider.CallCount.Should().Be(0);
        // 4. no deterministic fallback is generated
        // 5. no LLM explanation is regenerated
        // 6. persisted row remains unchanged
        (await dbContext.ItineraryItems.SingleAsync()).FriendlyExplanation.Should().BeNull();
        // 7. RecommendationReason remains unchanged
        replayResult.Value.Items.Single().RecommendationReason.Should().Be(
            firstResult.Value.Items.Single().RecommendationReason);
        // 8. no T2 persistence attempt occurs during replay
        dbContext.SaveChangesAsyncCallCount.Should().Be(saveCountBeforeReplay);
        replayLogger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ProviderEnabledAndDisabled_ChangesOnlyFriendlyExplanation()
    {
        await using var enabledContext = TestDbContext.Create();
        await using var disabledContext = TestDbContext.Create();
        var enabledPoi = await SeedSelectablePoiAsync(enabledContext);
        var disabledPoi = await SeedSelectablePoiAsync(disabledContext);
        var enabledProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = ValidExplanationResult,
        };
        var disabledProvider = new RecordingItineraryExplanationProvider();
        Guid key = Guid.NewGuid();

        var enabled = await CreateHandler(
                enabledContext,
                explanationProvider: enabledProvider,
                explanationOptions: EnabledExplanationOptions())
            .Handle(CreateCommand(key) with
            {
                MandatoryPoiIds = [enabledPoi.Id],
            }, CancellationToken.None);
        var disabled = await CreateHandler(
                disabledContext,
                explanationProvider: disabledProvider)
            .Handle(CreateCommand(key) with
            {
                MandatoryPoiIds = [disabledPoi.Id],
            }, CancellationToken.None);

        enabled.IsSuccess.Should().BeTrue();
        disabled.IsSuccess.Should().BeTrue();
        enabled.Value.Items.Select(SchedulingInvariant).Should().Equal(
            disabled.Value.Items.Select(SchedulingInvariant));
        enabled.Value.Items.Select(item => item.FriendlyExplanation).Should().NotEqual(
            disabled.Value.Items.Select(item => item.FriendlyExplanation));
        enabledProvider.CallCount.Should().Be(1);
        disabledProvider.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_SameKeyAndPayload_ReplaysOriginalItinerary()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        await SeedSelectablePoiAsync(dbContext, "Dragon Bridge", 16.0615m, 108.2277m);
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid());

        var first = await handler.Handle(command, CancellationToken.None);
        var replay = await handler.Handle(command, CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        replay.IsSuccess.Should().BeTrue();
        replay.Value.ItineraryId.Should().Be(first.Value.ItineraryId);
        first.Value.Items.Select(item => item.TravelDurationToNextMinutes)
            .Should().Contain(duration => duration.HasValue);
        replay.Value.Items.Select(item => item.TravelDurationToNextMinutes)
            .Should().Equal(first.Value.Items.Select(item => item.TravelDurationToNextMinutes));
        (await dbContext.Itineraries.CountAsync()).Should().Be(1);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_AttractionStops_ReturnAdmissionTicketCostKindOnFreshAndReplay()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid());

        var first = await handler.Handle(command, CancellationToken.None);
        var replay = await handler.Handle(command, CancellationToken.None);

        first.Value.Items.Where(item => item.ItemKind == ItineraryItemKind.Visit)
            .Should().NotBeEmpty()
            .And.OnlyContain(item => item.CostKind == CostKind.AdmissionTicket);
        replay.Value.Items.Select(item => item.CostKind)
            .Should().Equal(first.Value.Items.Select(item => item.CostKind));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Handle_PersistsFlexibilityChoicesOnTheRequest(bool allowShorterVisits, bool lunchBreak)
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            AllowShorterVisits = allowShorterVisits,
            LunchBreak = lunchBreak,
        };

        var result = await CreateHandler(dbContext).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var persisted = await dbContext.SchedulingRequests.SingleAsync();
        persisted.AllowShorterVisits.Should().Be(allowShorterVisits);
        persisted.LunchBreak.Should().Be(lunchBreak);
    }

    [Fact]
    public async Task Handle_PersistsAndReturnsRoadDistanceAndTransportModeOfEachLeg()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        await SeedSelectablePoiAsync(dbContext, "Dragon Bridge", 16.0615m, 108.2277m);
        var command = CreateCommand(Guid.NewGuid());

        var result = await CreateHandler(dbContext).Handle(command, CancellationToken.None);

        var returned = result.Value.Items.OrderBy(item => item.SequenceNo).ToArray();
        returned[0].TravelDistanceToNextMeters.Should().Be(6000);
        returned[0].TransportModeToNext.Should().Be(command.TransportMode);
        returned[^1].TravelDistanceToNextMeters.Should().BeNull();
        var persisted = (await dbContext.Itineraries.Include(item => item.Items).SingleAsync())
            .Items.OrderBy(item => item.SequenceNo).ToArray();
        persisted[0].TravelDistanceToNextMeters.Should().Be(6000);
        persisted[0].TransportModeToNext.Should().Be(command.TransportMode);
        persisted[^1].TransportModeToNext.Should().BeNull();
    }

    [Fact]
    public async Task Handle_NeverAutoSchedulesFoodAndDrink()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var restaurant = CreateSelectablePoi(
            PoiCategory.Create(PoiCategoryNames.FoodAndDrink, null),
            "Mi Quang Ba Mua",
            16.0472m,
            108.2069m,
            "https://example.com/mi-quang");
        dbContext.PointsOfInterest.Add(restaurant);
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext).Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(item => item.PoiId).Should().NotContain(restaurant.Id);
    }

    [Theory]
    [InlineData(PoiCategoryNames.FoodAndDrink)]
    [InlineData("Cafe")]
    public async Task Handle_FoodAndDrinkAsMandatory_SucceedsAndSchedulesStop(string categoryName)
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var restaurant = CreateSelectablePoi(
            PoiCategory.Create(categoryName, null),
            "Mi Quang Ba Mua",
            16.0472m,
            108.2069m,
            "https://example.com/mi-quang");
        dbContext.PointsOfInterest.Add(restaurant);
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with { MandatoryPoiIds = [restaurant.Id] };

        var first = await handler.Handle(command, CancellationToken.None);
        var replay = await handler.Handle(command, CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        first.Value.Items.Should().Contain(item => item.PoiId == restaurant.Id && item.IsMandatory);
        replay.IsSuccess.Should().BeTrue();
        replay.Value.Items.Should().Contain(item => item.PoiId == restaurant.Id && item.IsMandatory);
        (await dbContext.Itineraries.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_PutsTheOutdoorPlaceInTheCoolMorning()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = PointOfInterest.Create(
            PoiCategory.Create("Museum", null), "Cham Museum", 16.0471m, 108.2068m, 1, _clock.UtcNow,
            indoorOutdoor: IndoorOutdoorType.Indoor, averageVisitDurationMinutes: 180, hasShelter: true);
        var mountain = PointOfInterest.Create(
            PoiCategory.Create("Natural attraction", null), "Marble Mountains", 16.0472m, 108.2069m, 1, _clock.UtcNow,
            averageVisitDurationMinutes: 10);
        foreach (var poi in new[] { museum, mountain })
        {
            poi.ConfigurePlanningMetadata(0m, "https://example.com/" + poi.Name.Length, _clock.UtcNow);
            poi.AddOpeningHour(PoiOpeningHour.Create(2, new TimeOnly(7, 0), new TimeOnly(20, 0), false));
        }

        dbContext.PointsOfInterest.AddRange(museum, mountain);
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext).Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitPoiIds(result.Value).Should().Equal(mountain.Id, museum.Id);
        result.Value.Items.Single(item => item.PoiId == mountain.Id).RecommendationReason
            .Should().Be("Xếp vào buổi sáng khi trời mát, ít đông");
    }

    [Fact]
    public async Task Handle_InfeasibleEndPoi_ReplaysStoredFailureForSameKey()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            EndPoiId = 999_999,
            ReturnToStart = false,
        };

        var first = await handler.Handle(command, CancellationToken.None);
        var replay = await handler.Handle(command, CancellationToken.None);

        first.IsFailure.Should().BeTrue();
        first.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        first.ErrorMessage.Should().Be("The selected ending location is unavailable.");
        replay.IsFailure.Should().BeTrue();
        replay.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        replay.ErrorMessage.Should().Be(first.ErrorMessage);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(1);
        var persisted = await dbContext.SchedulingRequests.SingleAsync();
        persisted.Status.Should().Be(SchedulingRequestStatus.Failed);
        persisted.FailureCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_MandatoryPoiOutsideSearchArea_IsScheduledWhenItFits()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var farPoi = await SeedSelectablePoiAsync(dbContext, "Outside area", 16.3000m, 108.3000m);

        var result = await CreateHandler(dbContext)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [farPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitPoiIds(result.Value).Should().Contain(farPoi.Id);
    }

    [Fact]
    public async Task Handle_OptionalPoiOutsideRadius_IsNeverSuggested()
    {
        await using var dbContext = TestDbContext.Create();
        var insidePoi = await SeedSelectablePoiAsync(dbContext);
        // About 12 km from the exploration point: inside the 10 km bounding box (so it is loaded),
        // but outside the radius itself.
        var outsidePoi = await SeedSelectablePoiAsync(dbContext, "Outside radius", 16.1271m, 108.2868m);

        var result = await CreateHandler(dbContext)
            .Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitPoiIds(result.Value).Should().Contain(insidePoi.Id).And.NotContain(outsidePoi.Id);
    }

    [Fact]
    public async Task Handle_DeactivatedMandatoryPoi_ReplaysStoredFailureForSameKey()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var deactivatedPoi = await SeedSelectablePoiAsync(dbContext, "Closed down", 16.0472m, 108.2069m);
        deactivatedPoi.TryDeactivate(_clock.UtcNow);
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [deactivatedPoi.Id],
        };

        await AssertInfeasibleReplayAsync(handler, command, dbContext);
        (await dbContext.SchedulingRequests.SingleAsync()).FailureMessage
            .Should().Be("Có địa điểm đã chọn hiện không dùng được.");
    }

    [Fact]
    public async Task Handle_NoSelectablePoi_ReplaysStoredFailureForSameKey()
    {
        await using var dbContext = TestDbContext.Create();
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid());

        await AssertInfeasibleReplayAsync(handler, command, dbContext);

        (await dbContext.SchedulingRequests.SingleAsync()).FailureMessage
            .Should().Be("Không tìm thấy địa điểm phù hợp trong khu vực đã chọn.");
    }

    [Fact]
    public async Task Handle_ColocatedDistinctPois_UseTheirStoredRouteMetricsByIdentity()
    {
        await using var dbContext = TestDbContext.Create();
        var from = await SeedSelectablePoiAsync(dbContext, "Origin", 16.0471m, 108.2068m);
        var to = await SeedSelectablePoiAsync(dbContext, "Destination", from.Latitude, from.Longitude);
        dbContext.RouteSegments.AddRange(
            RouteSegment.Create(from, to, 12.5m, 23, TransportMode.PublicTransit, null,
                1, Guid.NewGuid(), _clock.UtcNow),
            RouteSegment.Create(to, from, 11m, 31, TransportMode.PublicTransit, null,
                1, Guid.NewGuid(), _clock.UtcNow));
        await dbContext.SaveChangesAsync();
        var fallback = new RecordingRouteDurationProvider();
        var command = CreateCommand(Guid.NewGuid()) with
        {
            StartLatitude = from.Latitude,
            StartLongitude = from.Longitude,
            EndPoiId = to.Id,
            ReturnToStart = false,
            TransportMode = TransportMode.PublicTransit,
            MandatoryPoiIds = [from.Id, to.Id],
        };

        var result = await CreateHandler(dbContext,
            routeDurationProvider: new CatalogRouteDurationProvider(dbContext, fallback))
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var origin = result.Value.Items.Single(item => item.PoiId == from.Id);
        origin.TravelDurationToNextMinutes.Should().Be(23);
        origin.TravelDistanceToNextMeters.Should().Be(12500);
        fallback.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_ActiveCatalogTransitRoutes_AreUsedAndPersistedByTheSchedulingWorkflow()
    {
        await using var dbContext = TestDbContext.Create();
        var from = await SeedSelectablePoiAsync(dbContext, "Origin", 16.0471m, 108.2068m);
        var to = await SeedSelectablePoiAsync(dbContext, "Destination", 16.0481m, 108.2078m);
        dbContext.RouteSegments.AddRange(
            RouteSegment.Create(from, to, 12.5m, 23, TransportMode.PublicTransit, null,
                1, Guid.NewGuid(), _clock.UtcNow),
            RouteSegment.Create(to, from, 11m, 31, TransportMode.PublicTransit, null,
                1, Guid.NewGuid(), _clock.UtcNow));
        await dbContext.SaveChangesAsync();
        var fallback = new RecordingRouteDurationProvider();
        var provider = new CatalogRouteDurationProvider(dbContext, fallback);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            StartLatitude = from.Latitude,
            StartLongitude = from.Longitude,
            EndPoiId = to.Id,
            ReturnToStart = false,
            TransportMode = TransportMode.PublicTransit,
            MandatoryPoiIds = [from.Id, to.Id],
        };

        var result = await CreateHandler(dbContext, routeDurationProvider: provider)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var origin = result.Value.Items.Single(item => item.PoiId == from.Id);
        origin.TravelDurationToNextMinutes.Should().Be(23);
        origin.TravelDistanceToNextMeters.Should().Be(12500);
        origin.TransportModeToNext.Should().Be(TransportMode.PublicTransit);
        var persisted = await dbContext.ItineraryItems.SingleAsync(item => item.PointOfInterestId == from.Id);
        persisted.TravelDurationToNextMinutes.Should().Be(23);
        persisted.TravelDistanceToNextMeters.Should().Be(12500);
        fallback.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_MaximumCatalogDuration_RejectsInfeasibleDirectionButAllowsShortReverse()
    {
        await using var dbContext = TestDbContext.Create();
        var from = await SeedSelectablePoiAsync(dbContext, "Origin", 16.0471m, 108.2068m);
        var to = await SeedSelectablePoiAsync(dbContext, "Destination", 16.0481m, 108.2078m);
        dbContext.RouteSegments.AddRange(
            RouteSegment.Create(from, to, 12.5m, int.MaxValue, TransportMode.PublicTransit, null,
                1, Guid.NewGuid(), _clock.UtcNow),
            RouteSegment.Create(to, from, 11m, 31, TransportMode.PublicTransit, null,
                1, Guid.NewGuid(), _clock.UtcNow));
        await dbContext.SaveChangesAsync();
        var fallback = new RecordingRouteDurationProvider();
        var handler = CreateHandler(dbContext,
            routeDurationProvider: new CatalogRouteDurationProvider(dbContext, fallback));
        var forward = CreateCommand(Guid.NewGuid()) with
        {
            StartLatitude = from.Latitude,
            StartLongitude = from.Longitude,
            EndPoiId = to.Id,
            ReturnToStart = false,
            TransportMode = TransportMode.PublicTransit,
            MandatoryPoiIds = [from.Id, to.Id],
        };

        var infeasible = await handler.Handle(forward, CancellationToken.None);
        infeasible.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        var reverse = await handler.Handle(forward with
        {
            IdempotencyKey = Guid.NewGuid(),
            StartLatitude = to.Latitude,
            StartLongitude = to.Longitude,
            EndPoiId = from.Id,
        }, CancellationToken.None);

        reverse.IsSuccess.Should().BeTrue();
        reverse.Value.Items.Single(item => item.PoiId == to.Id).TravelDurationToNextMinutes.Should().Be(31);
        (await dbContext.RouteSegments.SingleAsync(route => route.FromPoiId == from.Id))
            .EstimatedDurationMinutes.Should().Be(int.MaxValue);
        fallback.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_IncompleteCatalogTransitNetwork_PreservesInfeasibleReplayWithoutInventingRoadMetrics()
    {
        await using var dbContext = TestDbContext.Create();
        var from = await SeedSelectablePoiAsync(dbContext, "Origin", 16.0471m, 108.2068m);
        var to = await SeedSelectablePoiAsync(dbContext, "Destination", 16.0481m, 108.2078m);
        dbContext.RouteSegments.Add(RouteSegment.Create(from, to, 12.5m, 23,
            TransportMode.PublicTransit, null, 1, Guid.NewGuid(), _clock.UtcNow));
        await dbContext.SaveChangesAsync();
        var fallback = new RecordingRouteDurationProvider();
        var command = CreateCommand(Guid.NewGuid()) with
        {
            StartLatitude = from.Latitude,
            StartLongitude = from.Longitude,
            EndPoiId = to.Id,
            ReturnToStart = false,
            TransportMode = TransportMode.PublicTransit,
            MandatoryPoiIds = [from.Id, to.Id],
        };

        var handler = CreateHandler(dbContext,
            routeDurationProvider: new CatalogRouteDurationProvider(dbContext, fallback));
        await AssertInfeasibleReplayAsync(handler, command, dbContext);
        var request = await dbContext.SchedulingRequests.SingleAsync();
        request.FailureMessage.Should().Be(
            "Public transit routing is not available yet. Choose walking, motorbike, or car.");
        request.GenerationOwnerId.Should().BeNull();
        fallback.CallCount.Should().Be(0);
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(RouteDurationProviderFailureKind.Timeout)]
    [InlineData(RouteDurationProviderFailureKind.Unavailable)]
    public async Task Handle_CatalogTransitFallbackOutage_ReleasesReservationForRetry(
        RouteDurationProviderFailureKind failureKind)
    {
        await using var dbContext = TestDbContext.Create();
        var poi = await SeedSelectablePoiAsync(dbContext);
        var provider = new CatalogRouteDurationProvider(dbContext,
            new FailingRouteDurationProvider(failureKind, supportsTransit: true));
        var result = await CreateHandler(dbContext, routeDurationProvider: provider)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                TransportMode = TransportMode.PublicTransit,
                MandatoryPoiIds = [poi.Id],
            }, CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.RoutingProviderUnavailable);
        var request = await dbContext.SchedulingRequests.SingleAsync();
        request.Status.Should().Be(SchedulingRequestStatus.Pending);
        request.GenerationOwnerId.Should().BeNull();
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
        (await dbContext.ItineraryItems.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_PublicTransit_ReplaysStoredFailureForSameKey()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            TransportMode = TransportMode.PublicTransit,
        };

        await AssertInfeasibleReplayAsync(handler, command, dbContext);
    }

    [Fact]
    public async Task Handle_SameKeyWithDifferentPayload_ReturnsConflict()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var routeProvider = new RecordingRouteDurationProvider();
        var rankingProvider = new RecordingPoiRankingProvider();
        var explanationProvider = new RecordingItineraryExplanationProvider
        {
            ResultFactory = ValidExplanationResult,
        };
        var handler = CreateHandler(
            dbContext,
            routeDurationProvider: routeProvider,
            rankingProvider: rankingProvider,
            explanationProvider: explanationProvider,
            explanationOptions: EnabledExplanationOptions());
        var command = CreateCommand(Guid.NewGuid());

        var first = await handler.Handle(command, CancellationToken.None);
        int routeCallsAfterFirst = routeProvider.CallCount;
        int rankingCallsAfterFirst = rankingProvider.CallCount;
        int explanationCallsAfterFirst = explanationProvider.CallCount;
        var mismatch = await handler.Handle(
            command with { AvailableMinutes = 420 },
            CancellationToken.None);
        var replay = await handler.Handle(command, CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        mismatch.IsFailure.Should().BeTrue();
        mismatch.ErrorCode.Should().Be(SchedulingErrorCodes.IdempotencyKeyPayloadMismatch);
        replay.IsSuccess.Should().BeTrue();
        replay.Value.Should().BeEquivalentTo(first.Value, options => options.WithStrictOrdering());
        routeProvider.CallCount.Should().Be(routeCallsAfterFirst);
        rankingProvider.CallCount.Should().Be(rankingCallsAfterFirst);
        explanationProvider.CallCount.Should().Be(explanationCallsAfterFirst);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(1);
        (await dbContext.Itineraries.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_SameKeyWithDifferentMandatoryPois_ReturnsConflict()
    {
        await using var dbContext = TestDbContext.Create();
        var firstMandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var secondMandatoryPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Dragon Bridge",
            16.0615m,
            108.2277m);
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [firstMandatoryPoi.Id],
        };

        var first = await handler.Handle(command, CancellationToken.None);
        var mismatch = await handler.Handle(
            command with { MandatoryPoiIds = [secondMandatoryPoi.Id] },
            CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        mismatch.IsFailure.Should().BeTrue();
        mismatch.ErrorCode.Should().Be(SchedulingErrorCodes.IdempotencyKeyPayloadMismatch);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(1);
        (await dbContext.Itineraries.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_DifferentKeyWithSamePayload_CreatesIndependentOperations()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var handler = CreateHandler(dbContext);

        var first = await handler.Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);
        var second = await handler.Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        second.Value.SchedulingRequestId.Should().NotBe(first.Value.SchedulingRequestId);
        second.Value.ItineraryId.Should().NotBe(first.Value.ItineraryId);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(2);
        (await dbContext.Itineraries.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Handle_DifferentTravelerWithSameKey_CreatesIndependentOperations()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var handler = CreateHandler(dbContext);
        var key = Guid.NewGuid();

        var first = await handler.Handle(CreateCommand(key), CancellationToken.None);
        var second = await handler.Handle(
            CreateCommand(key) with { TravelerUserId = 43 },
            CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        second.Value.SchedulingRequestId.Should().NotBe(first.Value.SchedulingRequestId);
        second.Value.ItineraryId.Should().NotBe(first.Value.ItineraryId);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(2);
        (await dbContext.Itineraries.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Handle_EquivalentNormalizedCoordinates_ReplaysInsteadOfReturningConflict()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid());
        var equivalent = command with
        {
            StartLatitude = 16.0544004m,
            StartLongitude = 108.2022004m,
            ExplorationLatitude = 16.0471004m,
            ExplorationLongitude = 108.2068004m,
            SearchRadiusKm = 10.0004m,
            BudgetVnd = 800_000.0004m,
        };

        var first = await handler.Handle(command, CancellationToken.None);
        var replay = await handler.Handle(equivalent, CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        replay.IsSuccess.Should().BeTrue();
        replay.Value.ItineraryId.Should().Be(first.Value.ItineraryId);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_FourthSuccessfulRequestOnSameLocalDate_IsAllowed()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var handler = CreateHandler(dbContext);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var result = await handler.Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);
            result.IsSuccess.Should().BeTrue();
        }

        var fourth = await handler.Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        fourth.IsSuccess.Should().BeTrue();
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(4);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "")]
    [InlineData(true, "   ")]
    [InlineData(true, "not-json")]
    [InlineData(true, "[\"unknown\"]")]
    public async Task Handle_ProfileWithoutMatchingInterest_PreservesFallbackOrdering(
        bool profileExists,
        string? interestTagsJson)
    {
        await using var dbContext = TestDbContext.Create();
        var (fallbackPoi, _) = await SeedPreferenceRankingPoisAsync(dbContext);
        if (profileExists)
        {
            dbContext.TravelerProfiles.Add(TravelerProfile.Create(
                42,
                interestTagsJson,
                _clock.UtcNow));
            await dbContext.SaveChangesAsync();
        }

        var result = await CreateHandler(dbContext).Handle(
            CreateCommand(Guid.NewGuid()) with { AvailableMinutes = 150 },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitPoiIds(result.Value).Should().Equal(fallbackPoi.Id);
    }

    [Fact]
    public async Task Handle_UsesSavedTravelerInterestTagsToRankOptionalPois()
    {
        await using var dbContext = TestDbContext.Create();
        var (_, preferredPoi) = await SeedPreferenceRankingPoisAsync(dbContext);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(
            42,
            "[\"culture\"]",
            _clock.UtcNow));
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext).Handle(
            CreateCommand(Guid.NewGuid()) with { AvailableMinutes = 150 },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        // This fixture isolates the positive BaseScore contribution from saved InterestTags;
        // it does not assert universal dominance over behavior, quality, AI, or feasibility.
        VisitPoiIds(result.Value).Should().Equal(preferredPoi.Id);
    }

    [Fact]
    public async Task Handle_SameKeyAndPayload_WhenTravelerProfileAdded_ReplaysOriginalItinerary()
    {
        await using var dbContext = TestDbContext.Create();
        var (fallbackPoi, _) = await SeedPreferenceRankingPoisAsync(dbContext);
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with { AvailableMinutes = 150 };

        var first = await handler.Handle(command, CancellationToken.None);
        first.IsSuccess.Should().BeTrue();
        var originalOrder = VisitPoiIds(first.Value);
        originalOrder.Should().Equal(fallbackPoi.Id);

        dbContext.TravelerProfiles.Add(TravelerProfile.Create(
            42,
            "[\"culture\"]",
            _clock.UtcNow));
        await dbContext.SaveChangesAsync();

        var replay = await handler.Handle(command, CancellationToken.None);

        replay.IsSuccess.Should().BeTrue();
        await AssertSuccessfulReplayAsync(dbContext, first.Value, replay.Value, originalOrder);
    }

    [Fact]
    public async Task Handle_SameKeyAndPayload_WhenTravelerProfileChanged_ReplaysOriginalItinerary()
    {
        await using var dbContext = TestDbContext.Create();
        var (fallbackPoi, _) = await SeedPreferenceRankingPoisAsync(dbContext);
        var profile = TravelerProfile.Create(42, "[\"unknown\"]", _clock.UtcNow);
        dbContext.TravelerProfiles.Add(profile);
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with { AvailableMinutes = 150 };

        var first = await handler.Handle(command, CancellationToken.None);
        first.IsSuccess.Should().BeTrue();
        var originalOrder = VisitPoiIds(first.Value);
        originalOrder.Should().Equal(fallbackPoi.Id);

        dbContext.Entry(profile).Property(item => item.InterestTagsJson).CurrentValue = "[\"culture\"]";
        await dbContext.SaveChangesAsync();

        var replay = await handler.Handle(command, CancellationToken.None);

        replay.IsSuccess.Should().BeTrue();
        await AssertSuccessfulReplayAsync(dbContext, first.Value, replay.Value, originalOrder);
    }

    [Fact]
    public async Task Handle_SameKeyAndPayload_WhenTravelerProfileRemoved_ReplaysOriginalItinerary()
    {
        await using var dbContext = TestDbContext.Create();
        var (_, preferredPoi) = await SeedPreferenceRankingPoisAsync(dbContext);
        var profile = TravelerProfile.Create(42, "[\"culture\"]", _clock.UtcNow);
        dbContext.TravelerProfiles.Add(profile);
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with { AvailableMinutes = 150 };

        var first = await handler.Handle(command, CancellationToken.None);
        first.IsSuccess.Should().BeTrue();
        var originalOrder = VisitPoiIds(first.Value);
        originalOrder.Should().Equal(preferredPoi.Id);

        dbContext.TravelerProfiles.Remove(profile);
        await dbContext.SaveChangesAsync();

        var replay = await handler.Handle(command, CancellationToken.None);

        replay.IsSuccess.Should().BeTrue();
        await AssertSuccessfulReplayAsync(dbContext, first.Value, replay.Value, originalOrder);
    }

    [Fact]
    public async Task Handle_MoreThanSixtyEligiblePois_BoundsMatrixAndRetainsMandatoryPois()
    {
        await using var dbContext = TestDbContext.Create();
        var pois = new List<PointOfInterest>();
        for (var index = 0; index < 65; index++)
        {
            pois.Add(await SeedSelectablePoiAsync(
                dbContext,
                $"Candidate {index:D2}",
                16.0471m + (index * 0.0001m),
                108.2068m + (index * 0.0001m)));
        }

        var routeProvider = new RecordingRouteDurationProvider();
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [pois[^2].Id, pois[^1].Id],
        };

        var result = await CreateHandler(dbContext, routeProvider).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        routeProvider.LastPointCount.Should().BeLessOrEqualTo(42);
        result.Value.Items.Select(item => item.PoiId)
            .Should().Contain([pois[^2].Id, pois[^1].Id]);
    }

    [Fact]
    public async Task Handle_ReplayPrecheckHit_SkipsRankingAndUsesAuthoritativeReplay()
    {
        await using var dbContext = TestDbContext.Create();
        await AddUnmatchedTravelerInterestAsync(dbContext);
        await SeedSelectablePoiAsync(dbContext);
        var rankingProvider = new RecordingPoiRankingProvider();
        var handler = CreateHandler(dbContext, rankingProvider: rankingProvider);
        var command = CreateCommand(Guid.NewGuid());

        var first = await handler.Handle(command, CancellationToken.None);
        var replay = await handler.Handle(
            command with { AvailableMinutes = 420 },
            CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        replay.IsFailure.Should().BeTrue();
        replay.ErrorCode.Should().Be(SchedulingErrorCodes.IdempotencyKeyPayloadMismatch);
        rankingProvider.CallCount.Should().Be(1);
        dbContext.TransactionExecutionCount.Should().Be(3);
    }

    [Fact]
    public async Task Handle_FirstOwner_CommitsReservationBeforeProvidersAndRunsThemOutsideTransactions()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Mandatory museum",
            16.0471m,
            108.2068m);
        var optionalPoi = CreateSelectablePoi(
            PoiCategory.Create("Nature", null),
            "Optional garden",
            16.0472m,
            108.2069m,
            "https://example.com/garden");
        optionalPoi.AddTag(Tag.Create("River Walk"));
        dbContext.PointsOfInterest.Add(optionalPoi);
        await dbContext.SaveChangesAsync();
        dbContext.Entry(optionalPoi).Property(poi => poi.ScenicScore).CurrentValue = 8.5m;
        dbContext.Entry(optionalPoi).Property(poi => poi.PhotoRating).CurrentValue = 7.5m;
        dbContext.Entry(optionalPoi).Property(poi => poi.EstimatedVisitCost).CurrentValue = 75_000m;
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(
            42,
            "[\" NATURE \" , \"river walk\"]",
            _clock.UtcNow));
        await dbContext.SaveChangesAsync();

        var schedulingLock = new RecordingSchedulingRequestLock();
        var rankingProvider = new RecordingPoiRankingProvider
        {
            BeforeReturn = () =>
            {
                dbContext.TransactionExecutionCount.Should().Be(1);
                schedulingLock.CallCount.Should().Be(1);
                dbContext.IsExecutingSerializableTransaction.Should().BeFalse();
                dbContext.SchedulingRequests.AsNoTracking().Single().Status
                    .Should().Be(SchedulingRequestStatus.Processing);
            },
        };
        var handler = CreateHandler(
            dbContext,
            rankingProvider: rankingProvider,
            schedulingRequestLock: schedulingLock);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [mandatoryPoi.Id],
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        rankingProvider.CallCount.Should().Be(1);
        rankingProvider.LastRequest.Should().NotBeNull();
        rankingProvider.LastRequest!.Context.PreferenceTokens.Should()
            .BeEquivalentTo(["nature", "river walk"]);
        rankingProvider.LastRequest.Candidates.Should().ContainSingle();
        rankingProvider.LastRequest.Candidates.Single().Should().BeEquivalentTo(
            new PoiRankingCandidate(
                optionalPoi.Id,
                "Optional garden",
                "Nature",
                ["River Walk"]));
        rankingProvider.LastRequest.Candidates.Should()
            .NotContain(candidate => candidate.PoiId == mandatoryPoi.Id);
        schedulingLock.CallCount.Should().Be(2);
    }

    [Fact]
    public async Task Handle_PrecheckMissWithNoOptionalPois_UsesCurrentMandatorySemantics()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var rankingProvider = new RecordingPoiRankingProvider();
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [mandatoryPoi.Id],
        };

        var result = await CreateHandler(dbContext, rankingProvider: rankingProvider)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        rankingProvider.CallCount.Should().Be(0);
        result.Value.Items.Select(item => item.PoiId).Should().Contain(mandatoryPoi.Id);
    }

    [Theory]
    [InlineData("scenic")]
    [InlineData("photo")]
    [InlineData("distance")]
    [InlineData("cost")]
    public async Task Handle_PrecheckMiss_MapsRankingTieBreakerScalars(string scenario)
    {
        await using var dbContext = TestDbContext.Create();
        await AddUnmatchedTravelerInterestAsync(dbContext);
        var preferredPoi = CreateSelectablePoi(
            PoiCategory.Create("Nature", null),
            "Preferred candidate",
            16.0472m,
            108.2069m,
            "https://example.com/preferred");
        var otherPoi = CreateSelectablePoi(
            PoiCategory.Create("Nature", null),
            "Other candidate",
            scenario == "distance" ? 16.0572m : 16.0473m,
            scenario == "distance" ? 108.2169m : 108.2070m,
            "https://example.com/other");
        dbContext.PointsOfInterest.AddRange(preferredPoi, otherPoi);
        await dbContext.SaveChangesAsync();
        dbContext.Entry(preferredPoi).Property(poi => poi.ScenicScore).CurrentValue =
            scenario == "scenic" ? 9m : 5m;
        dbContext.Entry(otherPoi).Property(poi => poi.ScenicScore).CurrentValue =
            scenario == "scenic" ? 8m : 5m;
        dbContext.Entry(preferredPoi).Property(poi => poi.PhotoRating).CurrentValue =
            scenario == "photo" ? 9m : 5m;
        dbContext.Entry(otherPoi).Property(poi => poi.PhotoRating).CurrentValue =
            scenario == "photo" ? 8m : 5m;
        dbContext.Entry(preferredPoi).Property(poi => poi.EstimatedVisitCost).CurrentValue =
            scenario == "cost" ? 50_000m : 60_000m;
        dbContext.Entry(otherPoi).Property(poi => poi.EstimatedVisitCost).CurrentValue =
            scenario == "cost" ? 70_000m : 60_000m;
        await dbContext.SaveChangesAsync();

        var rankingProvider = new RecordingPoiRankingProvider();
        var result = await CreateHandler(
                dbContext,
                rankingProvider: rankingProvider,
                rankingOptions: TieBreakerOnlyOptions())
            .Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        rankingProvider.LastRequest!.Candidates.Should().ContainSingle();
        rankingProvider.LastRequest.Candidates.Single().PoiId.Should().Be(preferredPoi.Id);
    }

    [Fact]
    public async Task Handle_ProviderPoolBoundary_ExcludesOutsidePoolWithoutBackfillAndRetainsMandatory()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Mandatory museum",
            16.0471m,
            108.2068m);
        var pooledPoi = CreateSelectablePoi(
            PoiCategory.Create("Nature", null),
            "Pooled garden",
            16.0472m,
            108.2069m,
            "https://example.com/pooled");
        var outsidePoolPois = Enumerable.Range(1, 3)
            .Select(index => CreateSelectablePoi(
                PoiCategory.Create("Culture", null),
                $"Outside pool {index}",
                16.0472m + (index * 0.0001m),
                108.2069m + (index * 0.0001m),
                $"https://example.com/outside-{index}"))
            .ToArray();
        outsidePoolPois[0].AddTag(Tag.Create("Favorite"));
        dbContext.PointsOfInterest.AddRange([pooledPoi, .. outsidePoolPois]);
        await dbContext.SaveChangesAsync();
        dbContext.Entry(pooledPoi).Property(poi => poi.ScenicScore).CurrentValue = 10m;
        for (var index = 0; index < outsidePoolPois.Length; index++)
        {
            dbContext.Entry(outsidePoolPois[index]).Property(poi => poi.ScenicScore).CurrentValue =
                9m - index;
        }

        dbContext.TravelerProfiles.Add(TravelerProfile.Create(
            42,
            "[\"favorite\"]",
            _clock.UtcNow));
        await dbContext.SaveChangesAsync();
        var rankingProvider = new RecordingPoiRankingProvider();
        var command = CreateCommand(Guid.NewGuid()) with
        {
            AvailableMinutes = 600,
            MandatoryPoiIds = [mandatoryPoi.Id],
        };

        var result = await CreateHandler(
                dbContext,
                rankingProvider: rankingProvider,
                rankingOptions: TieBreakerOnlyOptions())
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        rankingProvider.CallCount.Should().Be(1);
        rankingProvider.LastRequest!.Candidates.Select(candidate => candidate.PoiId)
            .Should().Equal(pooledPoi.Id);
        VisitPoiIds(result.Value).Should().Contain([mandatoryPoi.Id, pooledPoi.Id]);
        VisitPoiIds(result.Value).Should()
            .NotContain(outsidePoolPois.Select(poi => (long?)poi.Id));
    }

    [Fact]
    public async Task Handle_MatrixCapacityPrefersEffectiveScoreOverLegacyPreferenceScore()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPois = await SeedMandatoryMatrixPoisAsync(dbContext);
        var higherEffectivePoi = CreateSelectablePoi(
            PoiCategory.Create("Nature", null),
            "Higher effective candidate",
            16.0472m,
            108.2069m,
            "https://example.com/higher-effective");
        var higherLegacyPreferencePoi = CreateSelectablePoi(
            PoiCategory.Create("Culture", null),
            "Higher legacy preference candidate",
            16.0473m,
            108.2070m,
            "https://example.com/higher-legacy-preference");
        higherLegacyPreferencePoi.AddTag(Tag.Create("Favorite"));
        dbContext.PointsOfInterest.AddRange(higherEffectivePoi, higherLegacyPreferencePoi);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(
            42,
            "[\"favorite\"]",
            _clock.UtcNow));
        await dbContext.SaveChangesAsync();
        dbContext.Entry(higherEffectivePoi).Property(poi => poi.ScenicScore).CurrentValue = 1m;
        dbContext.Entry(higherLegacyPreferencePoi).Property(poi => poi.ScenicScore).CurrentValue = 10m;
        await dbContext.SaveChangesAsync();

        var rankingProvider = new RecordingPoiRankingProvider
        {
            RankedItemsFactory = request => request.Candidates
                .Select(candidate => new PoiRankingItem(
                    candidate.PoiId,
                    candidate.PoiId == higherEffectivePoi.Id ? 0.9m : 0.1m,
                    null))
                .ToArray(),
        };
        var command = CreateCommand(Guid.NewGuid()) with
        {
            AvailableMinutes = 720,
            MandatoryPoiIds = mandatoryPois.Select(poi => poi.Id).ToArray(),
        };

        var result = await CreateHandler(
                dbContext,
                rankingProvider: rankingProvider,
                rankingOptions: MatrixOrderingOptions(),
                generationOptions: new SchedulingGenerationOptions { MaxMatrixCandidates = 6 })
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitPoiIds(result.Value).Should().Contain(higherEffectivePoi.Id);
        VisitPoiIds(result.Value).Should().NotContain(higherLegacyPreferencePoi.Id);
        VisitPoiIds(result.Value).Should().Contain(mandatoryPois.Select(poi => (long?)poi.Id));
    }

    [Theory]
    [InlineData("scenic")]
    [InlineData("scenic-null")]
    [InlineData("photo")]
    [InlineData("photo-null")]
    [InlineData("distance")]
    [InlineData("cost")]
    [InlineData("cost-null")]
    [InlineData("poi-id")]
    public async Task Handle_MatrixCapacityUsesFrozenSnapshotTieBreakers(string scenario)
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPois = await SeedMandatoryMatrixPoisAsync(dbContext);
        var preferredPoi = CreateSelectablePoi(
            PoiCategory.Create("Nature", null),
            "Frozen preferred candidate",
            16.0472m,
            108.2069m,
            "https://example.com/frozen-preferred");
        var equalDistance = scenario is "cost" or "cost-null" or "poi-id";
        var otherPoi = CreateSelectablePoi(
            PoiCategory.Create("Nature", null),
            "Current preferred candidate",
            scenario == "distance" ? 16.0572m : equalDistance ? 16.0472m : 16.0473m,
            scenario == "distance" ? 108.2169m : equalDistance ? 108.2069m : 108.2070m,
            "https://example.com/current-preferred");
        dbContext.PointsOfInterest.AddRange(preferredPoi, otherPoi);
        await dbContext.SaveChangesAsync();

        dbContext.Entry(preferredPoi).Property(poi => poi.ScenicScore).CurrentValue =
            scenario is "scenic" or "scenic-null" ? 9m : 5m;
        dbContext.Entry(otherPoi).Property(poi => poi.ScenicScore).CurrentValue =
            scenario == "scenic" ? 8m : scenario == "scenic-null" ? null : 5m;
        dbContext.Entry(preferredPoi).Property(poi => poi.PhotoRating).CurrentValue =
            scenario is "photo" or "photo-null" ? 9m : 5m;
        dbContext.Entry(otherPoi).Property(poi => poi.PhotoRating).CurrentValue =
            scenario == "photo" ? 8m : scenario == "photo-null" ? null : 5m;
        dbContext.Entry(preferredPoi).Property(poi => poi.EstimatedVisitCost).CurrentValue =
            scenario is "cost" or "cost-null" ? 50_000m : 60_000m;
        dbContext.Entry(otherPoi).Property(poi => poi.EstimatedVisitCost).CurrentValue =
            scenario == "cost" ? 70_000m : scenario == "cost-null" ? null : 60_000m;
        await dbContext.SaveChangesAsync();

        var rankingProvider = new RecordingPoiRankingProvider
        {
            BeforeReturn = () =>
            {
                switch (scenario)
                {
                    case "scenic":
                    case "scenic-null":
                        dbContext.Entry(preferredPoi).Property(poi => poi.ScenicScore).CurrentValue = null;
                        dbContext.Entry(otherPoi).Property(poi => poi.ScenicScore).CurrentValue = 10m;
                        break;
                    case "photo":
                    case "photo-null":
                        dbContext.Entry(preferredPoi).Property(poi => poi.PhotoRating).CurrentValue = null;
                        dbContext.Entry(otherPoi).Property(poi => poi.PhotoRating).CurrentValue = 10m;
                        break;
                    case "distance":
                        dbContext.Entry(preferredPoi).Property(poi => poi.Latitude).CurrentValue = 16.08m;
                        dbContext.Entry(otherPoi).Property(poi => poi.Latitude).CurrentValue = 16.04715m;
                        break;
                    case "cost":
                    case "cost-null":
                        dbContext.Entry(preferredPoi).Property(poi => poi.EstimatedVisitCost).CurrentValue = null;
                        dbContext.Entry(otherPoi).Property(poi => poi.EstimatedVisitCost).CurrentValue = 10_000m;
                        break;
                    case "poi-id":
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(scenario));
                }

                dbContext.SaveChanges();
            },
        };
        var routeProvider = new RecordingRouteDurationProvider();
        var command = CreateCommand(Guid.NewGuid()) with
        {
            AvailableMinutes = 720,
            BudgetVnd = null,
            MandatoryPoiIds = mandatoryPois.Select(poi => poi.Id).ToArray(),
        };

        var result = await CreateHandler(
                dbContext,
                routeProvider,
                rankingProvider,
                rankingOptions: MatrixOrderingOptions(),
                generationOptions: new SchedulingGenerationOptions { MaxMatrixCandidates = 6 })
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        routeProvider.LastPointCount.Should().Be(8);
        VisitPoiIds(result.Value).Should().Contain(preferredPoi.Id);
        VisitPoiIds(result.Value).Should().NotContain(otherPoi.Id);
    }

    [Fact]
    public async Task Handle_AiDisabledMatrixPreselectionMatchesFrozenBaseTopK()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPois = await SeedMandatoryMatrixPoisAsync(dbContext);
        var optionals = Enumerable.Range(0, 3)
            .Select(index => CreateSelectablePoi(
                PoiCategory.Create("Nature", null),
                $"Base candidate {index}",
                16.0472m + (index * 0.0001m),
                108.2069m + (index * 0.0001m),
                $"https://example.com/base-{index}"))
            .ToArray();
        dbContext.PointsOfInterest.AddRange(optionals);
        await dbContext.SaveChangesAsync();
        for (var index = 0; index < optionals.Length; index++)
        {
            dbContext.Entry(optionals[index]).Property(poi => poi.ScenicScore).CurrentValue =
                10m - index;
        }

        await dbContext.SaveChangesAsync();
        var rankingProvider = new RecordingPoiRankingProvider();
        var routeProvider = new RecordingRouteDurationProvider();
        var command = CreateCommand(Guid.NewGuid()) with
        {
            AvailableMinutes = 720,
            MandatoryPoiIds = mandatoryPois.Select(poi => poi.Id).ToArray(),
        };

        var result = await CreateHandler(
                dbContext,
                routeProvider,
                rankingProvider,
                rankingOptions: BaseOnlyScenicOptions(),
                generationOptions: new SchedulingGenerationOptions { MaxMatrixCandidates = 6 },
                providerEnabled: false)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        rankingProvider.CallCount.Should().Be(0);
        routeProvider.LastPoints.Should().Contain(new RoutePoint(
            optionals[0].Latitude,
            optionals[0].Longitude, optionals[0].Id));
        routeProvider.LastPoints.Should().NotContain(new RoutePoint(
            optionals[1].Latitude,
            optionals[1].Longitude, optionals[1].Id));
        routeProvider.LastPoints.Should().NotContain(new RoutePoint(
            optionals[2].Latitude,
            optionals[2].Longitude, optionals[2].Id));
    }

    [Fact]
    public void ToCandidate_OptionalUsesFrozenScoresAndCurrentFeasibilityValues()
    {
        var poi = CreateSelectablePoi(
            PoiCategory.Create("Nature", null),
            "Current optional",
            16.0472m,
            108.2069m,
            "https://example.com/current-optional");
        poi.AddTag(Tag.Create("Favorite"));
        using var currentContext = TestDbContext.Create();
        currentContext.PointsOfInterest.Add(poi);
        currentContext.SaveChanges();
        currentContext.Entry(poi).Property(item => item.ScenicScore).CurrentValue = 1m;
        currentContext.Entry(poi).Property(item => item.PhotoRating).CurrentValue = 2m;
        currentContext.Entry(poi).Property(item => item.EstimatedVisitCost).CurrentValue = 200_000m;
        var frozenEntry = new PoiRankingSnapshotEntry(
            poi.Id,
            TripMateBaseScore: 0.321m,
            EffectiveDesirabilityScore: 0.654m,
            ScenicScoreForRanking: 9m,
            PhotoRatingForRanking: 8m,
            ExplorationDistanceForRanking: 1.25m,
            EstimatedVisitCostForRanking: 50_000m);

        GenerationCandidate candidate = CreateSchedulingRequestCommandHandler.ToCandidate(
            poi,
            new HashSet<string>(["favorite"]),
            frozenEntry);

        candidate.TripMateBaseScore.Should().Be(0.321m);
        candidate.EffectiveDesirabilityScore.Should().Be(0.654m);
        candidate.ScenicScoreForRanking.Should().Be(9m);
        candidate.PhotoRatingForRanking.Should().Be(8m);
        candidate.EstimatedVisitCostForRanking.Should().Be(50_000m);
        candidate.PreferenceScore.Should().Be(100);
        candidate.ScenicScore.Should().Be(1m);
        candidate.PhotoRating.Should().Be(2m);
        candidate.EstimatedVisitCost.Should().Be(200_000m);
    }

    [Fact]
    public void ToCandidate_MandatoryUsesExplicitNeutralScores()
    {
        var poi = CreateSelectablePoi(
            PoiCategory.Create("Culture", null),
            "Mandatory candidate",
            16.0471m,
            108.2068m,
            "https://example.com/mandatory");

        GenerationCandidate candidate = CreateSchedulingRequestCommandHandler.ToCandidate(
            poi,
            new HashSet<string>(),
            rankingEntry: null);

        candidate.TripMateBaseScore.Should().BeNull();
        candidate.EffectiveDesirabilityScore.Should().BeNull();
        candidate.ScenicScoreForRanking.Should().BeNull();
        candidate.PhotoRatingForRanking.Should().BeNull();
        candidate.EstimatedVisitCostForRanking.Should().BeNull();
    }

    [Fact]
    public void ToCandidate_CarriesIndoorAndSunriseTagIntoTimeFit()
    {
        var poi = PointOfInterest.Create(
            PoiCategory.Create("Culture", null), "Gallery", 16.0471m, 108.2068m, 1, _clock.UtcNow,
            indoorOutdoor: IndoorOutdoorType.Indoor);
        poi.AddTag(Tag.Create("sunrise"));

        GenerationCandidate candidate = CreateSchedulingRequestCommandHandler.ToCandidate(
            poi, new HashSet<string>(), rankingEntry: null);

        candidate.IndoorOutdoor.Should().Be(IndoorOutdoorType.Indoor);
        candidate.Tags.Should().ContainSingle().Which.Should().Be("sunrise");
    }

    [Fact]
    public async Task Handle_WeightedIndoorSunrisePoi_ReachesRealTimeFitProvider()
    {
        await using var dbContext = TestDbContext.Create();
        var poi = PointOfInterest.Create(
            PoiCategory.Create("Culture", null), "Indoor gallery", 16.0471m, 108.2068m,
            1, _clock.UtcNow, indoorOutdoor: IndoorOutdoorType.Indoor);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/gallery", _clock.UtcNow);
        poi.AddOpeningHour(PoiOpeningHour.Create(2, new TimeOnly(7, 0), new TimeOnly(20, 0), false));
        poi.AddTag(Tag.Create("sunrise"));
        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();

        var probe = new RecordingTimeFitFactory(poi.Id);
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
        };
        var command = CreateCommand(Guid.NewGuid()) with { MandatoryPoiIds = [poi.Id] };

        var result = await CreateHandler(dbContext, generationOptions: options,
                weightedInputsFactory: new WeightedRequestInputsFactory(timeFitFactory: probe))
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        probe.ObservedCandidate.Should().NotBeNull();
        probe.ObservedCandidate!.IndoorOutdoor.Should().Be(IndoorOutdoorType.Indoor);
        probe.ObservedCandidate.Tags.Should().Contain("sunrise");
        probe.SunriseWindowObserved.Should().BeTrue();
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("not-planning-ready")]
    [InlineData("outside-radius")]
    [InlineData("missing")]
    public async Task Handle_GenerationSnapshotChanges_RegeneratesOnceFromCurrentData(
        string invalidation)
    {
        using var metrics = new FunnelMetricCapture();

        await using var dbContext = TestDbContext.Create();
        await AddUnmatchedTravelerInterestAsync(dbContext);
        var mandatoryPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Mandatory museum",
            16.0471m,
            108.2068m);
        var pooledPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Pooled candidate",
            16.0472m,
            108.2069m);
        var outsidePoolPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Outside-pool backfill candidate",
            16.0473m,
            108.2070m);
        dbContext.Entry(pooledPoi).Property(poi => poi.ScenicScore).CurrentValue = 10m;
        dbContext.Entry(outsidePoolPoi).Property(poi => poi.ScenicScore).CurrentValue = 9m;
        await dbContext.SaveChangesAsync();

        var invalidationCount = 0;
        var rankingProvider = new RecordingPoiRankingProvider
        {
            BeforeReturn = () =>
            {
                invalidationCount++;
                if (invalidationCount > 1)
                {
                    return;
                }

                switch (invalidation)
                {
                    case "inactive":
                        dbContext.Entry(pooledPoi).Property(poi => poi.Status).CurrentValue =
                            PointOfInterestStatus.Inactive;
                        dbContext.Entry(pooledPoi).Property(poi => poi.Status).IsModified = true;
                        break;
                    case "not-planning-ready":
                        dbContext.Entry(pooledPoi).Property(poi => poi.SourceUrl).CurrentValue = null;
                        dbContext.Entry(pooledPoi).Property(poi => poi.SourceUrl).IsModified = true;
                        break;
                    case "outside-radius":
                        dbContext.Entry(pooledPoi).Property(poi => poi.Latitude).CurrentValue = 17m;
                        dbContext.Entry(pooledPoi).Property(poi => poi.Latitude).IsModified = true;
                        break;
                    case "missing":
                        dbContext.PointsOfInterest.Remove(pooledPoi);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(invalidation));
                }

                dbContext.SaveChanges();
            },
        };
        var command = CreateCommand(Guid.NewGuid()) with
        {
            AvailableMinutes = 600,
            MandatoryPoiIds = [mandatoryPoi.Id],
        };

        var result = await CreateHandler(
                dbContext,
                rankingProvider: rankingProvider,
                rankingOptions: TieBreakerOnlyOptions())
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        rankingProvider.CallCount.Should().Be(1);
        metrics.Attempts.Should().ContainInOrder(
            "initial:snapshot_mismatch_retryable",
            "snapshot_retry:success");
        metrics.FinalizeCounts.Should().Contain(item =>
            item.Attempt == "initial" && item.Value == 0);
        VisitPoiIds(result.Value).Should().Contain(mandatoryPoi.Id);
        VisitPoiIds(result.Value).Should().NotContain(pooledPoi.Id);
        VisitPoiIds(result.Value).Should().NotContain(outsidePoolPoi.Id);
    }

    [Fact]
    public async Task Handle_MetadataOnlySnapshotChange_RetriesWithoutChangingValidPoolObservation()
    {
        using var metrics = new FunnelMetricCapture();
        await using var dbContext = TestDbContext.Create();
        await AddUnmatchedTravelerInterestAsync(dbContext);
        var mandatoryPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Mandatory museum",
            16.0471m,
            108.2068m);
        var optionalPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Optional museum",
            16.0472m,
            108.2069m);
        var rankingProvider = new RecordingPoiRankingProvider
        {
            BeforeReturn = () =>
            {
                dbContext.Entry(optionalPoi).Property(poi => poi.Name).CurrentValue =
                    "Renamed optional museum";
                dbContext.Entry(optionalPoi).Property(poi => poi.Name).IsModified = true;
                dbContext.SaveChanges();
            },
        };
        var routeProvider = new RecordingRouteDurationProvider();

        var result = await CreateHandler(
                dbContext,
                routeProvider,
                rankingProvider)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        rankingProvider.CallCount.Should().Be(1);
        routeProvider.CallCount.Should().Be(2);
        metrics.Attempts.Should().ContainInOrder(
            "initial:snapshot_mismatch_retryable",
            "snapshot_retry:success");
        metrics.FinalizeCounts.Should().Contain(item =>
            item.Attempt == "initial" && item.Value == 1);
        VisitPoiIds(result.Value).Should().Contain(optionalPoi.Id);
    }

    [Fact]
    public async Task Handle_BehaviorSnapshotChangesOnce_RetriesWithCurrentBehaviorAndFrozenRanking()
    {
        await using var dbContext = TestDbContext.Create();
        await AddUnmatchedTravelerInterestAsync(dbContext);
        var mandatoryPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Mandatory museum",
            16.0471m,
            108.2068m);
        var optionalPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Optional museum",
            16.0472m,
            108.2069m);
        var rankingProvider = new RecordingPoiRankingProvider
        {
            BeforeReturn = () =>
            {
                dbContext.RecommendationBehaviorEvents.Add(RecommendationBehaviorEvent.Create(
                    travelerUserId: 42,
                    poiId: optionalPoi.Id,
                    itineraryId: null,
                    RecommendationEventType.Like,
                    originalPosition: null,
                    newPosition: null,
                    wasMandatory: null,
                    RecommendationCaptureSource.PoiDetail,
                    _clock.UtcNow,
                    Guid.NewGuid()));
                dbContext.SaveChanges();
            },
        };
        var routeProvider = new RecordingRouteDurationProvider();
        var rateLimiter = new CountingAllowingGenerateRateLimiter();

        var result = await CreateHandler(
                dbContext,
                routeProvider,
                rankingProvider,
                generateRateLimiter: rateLimiter)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        rankingProvider.CallCount.Should().Be(1);
        routeProvider.CallCount.Should().Be(2);
        rateLimiter.CallCount.Should().Be(1);
        VisitPoiIds(result.Value).Should().Contain(optionalPoi.Id);
    }

    [Fact]
    public async Task Handle_DistantPoiMutationOutsideBoundingBox_DoesNotTriggerSnapshotRetry()
    {
        await using var dbContext = TestDbContext.Create();
        await AddUnmatchedTravelerInterestAsync(dbContext);
        var mandatoryPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Mandatory museum",
            16.0471m,
            108.2068m);
        await SeedSelectablePoiAsync(
            dbContext,
            "Optional attraction",
            16.0472m,
            108.2069m);
        var distantPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Distant Hanoi attraction",
            21.0285m,
            105.8542m);
        var rankingProvider = new RecordingPoiRankingProvider
        {
            BeforeReturn = () =>
            {
                dbContext.Entry(distantPoi).Property(poi => poi.ScenicScore).CurrentValue = 10m;
                dbContext.Entry(distantPoi).Property(poi => poi.ScenicScore).IsModified = true;
                dbContext.SaveChanges();
            },
        };
        var routeProvider = new RecordingRouteDurationProvider();

        var result = await CreateHandler(
                dbContext,
                routeProvider,
                rankingProvider: rankingProvider,
                rankingOptions: TieBreakerOnlyOptions())
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                AvailableMinutes = 600,
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        rankingProvider.CallCount.Should().Be(1);
        routeProvider.CallCount.Should().Be(1);
        VisitPoiIds(result.Value).Should().Contain(mandatoryPoi.Id);
    }

    [Fact]
    public async Task Handle_MandatoryPoiOutsideBoundingBox_IsLoadedAndScheduled()
    {
        await using var dbContext = TestDbContext.Create();
        var distantMandatoryPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Far away mandatory attraction",
            21.0285m,
            105.8542m);

        var result = await CreateHandler(dbContext)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [distantMandatoryPoi.Id],
            }, CancellationToken.None);

        // The stub routing reaches every point in minutes, so only the distance filter could reject it.
        result.IsSuccess.Should().BeTrue();
        VisitPoiIds(result.Value).Should().Contain(distantMandatoryPoi.Id);
    }

    [Fact]
    public async Task Handle_ActiveEndPoiOutsideBoundingBox_RemainsUsable()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Mandatory museum",
            16.0471m,
            108.2068m);
        var distantEndPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Distant custom end",
            21.0285m,
            105.8542m);
        var routeProvider = new RecordingRouteDurationProvider();

        var result = await CreateHandler(dbContext, routeProvider)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
                EndPoiId = distantEndPoi.Id,
                ReturnToStart = false,
                AvailableMinutes = 600,
            }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        routeProvider.LastPoints.Should().Contain(
            new RoutePoint(distantEndPoi.Latitude, distantEndPoi.Longitude, distantEndPoi.Id));
    }

    [Fact]
    public async Task Handle_GenerationSnapshotChangesTwice_ReleasesReservationAndReturnsRetryableFailure()
    {
        await using var dbContext = TestDbContext.Create();
        await AddUnmatchedTravelerInterestAsync(dbContext);
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var changingPoi = await SeedSelectablePoiAsync(
            dbContext,
            "Changing optional",
            16.0472m,
            108.2069m);
        var routeProvider = new RecordingRouteDurationProvider
        {
            BeforeReturn = () =>
            {
                var entry = dbContext.Entry(changingPoi).Property(poi => poi.ScenicScore);
                entry.CurrentValue = (entry.CurrentValue ?? 0m) + 1m;
                entry.IsModified = true;
                dbContext.SaveChanges();
            },
        };

        var rankingProvider = new RecordingPoiRankingProvider();
        var result = await CreateHandler(
                dbContext,
                routeProvider,
                rankingProvider)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                MandatoryPoiIds = [mandatoryPoi.Id],
            }, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationTemporarilyUnavailable);
        rankingProvider.CallCount.Should().Be(1);
        routeProvider.CallCount.Should().Be(2);
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
        var request = await dbContext.SchedulingRequests.SingleAsync();
        request.Status.Should().Be(SchedulingRequestStatus.Pending);
        request.GenerationOwnerId.Should().BeNull();
        request.GenerationLeaseExpiresAtUtc.Should().BeNull();
        request.GenerationAttempt.Should().Be(1);
    }

    [Fact]
    public async Task Handle_RateLimitRejected_RemovesNewReservationWithoutProviderWork()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var rankingProvider = new RecordingPoiRankingProvider();
        var routeProvider = new RecordingRouteDurationProvider();

        var result = await CreateHandler(
                dbContext,
                routeProvider,
                rankingProvider,
                generateRateLimiter: new RejectingGenerateRateLimiter())
            .Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationRateLimited);
        result.ErrorMessage.Should().Be("Bạn tạo lịch trình quá nhanh. Vui lòng chờ vài giây rồi thử lại.");
        rankingProvider.CallCount.Should().Be(0);
        routeProvider.CallCount.Should().Be(0);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(0);
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_RateLimiterUnavailable_RemovesNewReservationWithoutProviderWork()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var rankingProvider = new RecordingPoiRankingProvider();
        var routeProvider = new RecordingRouteDurationProvider();

        var result = await CreateHandler(
                dbContext,
                routeProvider,
                rankingProvider,
                generateRateLimiter: new RejectingGenerateRateLimiter(
                    SchedulingErrorCodes.GenerationRateLimiterUnavailable,
                    retryAfterSeconds: 0))
            .Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationRateLimiterUnavailable);
        result.ErrorMessage.Should().Be(
            "Itinerary generation is temporarily unavailable. Please try again.");
        result.ErrorMetadata.Should().BeEmpty();
        rankingProvider.CallCount.Should().Be(0);
        routeProvider.CallCount.Should().Be(0);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(0);
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_RateLimitRejected_PreservesPreExistingPendingReservation()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [mandatoryPoi.Id],
        };
        var initialResult = await CreateHandler(
                dbContext,
                routeDurationProvider: new FailingRouteDurationProvider(
                    RouteDurationProviderFailureKind.Timeout))
            .Handle(command, CancellationToken.None);
        initialResult.ErrorCode.Should().Be(SchedulingErrorCodes.RoutingProviderUnavailable);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(1);

        var rejectedResult = await CreateHandler(
                dbContext,
                generateRateLimiter: new RejectingGenerateRateLimiter())
            .Handle(command, CancellationToken.None);

        rejectedResult.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationRateLimited);
        var request = await dbContext.SchedulingRequests.SingleAsync();
        request.Status.Should().Be(SchedulingRequestStatus.Pending);
        request.GenerationOwnerId.Should().BeNull();
        request.GenerationLeaseExpiresAtUtc.Should().BeNull();
        request.GenerationAttempt.Should().Be(2);
    }

    [Fact]
    public async Task Handle_RateLimitRejectedWithCallerCancellation_ReleasesReservationAndPropagatesCancellation()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        using var callerCancellation = new CancellationTokenSource();
        var rankingProvider = new RecordingPoiRankingProvider();
        var routeProvider = new RecordingRouteDurationProvider();
        var handler = CreateHandler(
            dbContext,
            routeProvider,
            rankingProvider,
            generateRateLimiter: new CallerCancelingRejectingGenerateRateLimiter(callerCancellation));

        Func<Task> act = async () => await handler.Handle(
            CreateCommand(Guid.NewGuid()),
            callerCancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rankingProvider.CallCount.Should().Be(0);
        routeProvider.CallCount.Should().Be(0);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(0);
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    /// <summary>A fixed-order plan labels a visit with an English code; neither the response nor the saved row shows it.</summary>
    [Fact]
    public async Task Handle_LexicographicPlan_ReturnsAndPersistsAVietnameseVisitReason()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        // With the time-of-day pass off, the reason the fixed-order scheduler wrote is the one that leaves the handler.
        var handler = CreateHandler(
            dbContext,
            generationOptions: new SchedulingGenerationOptions { SolverMode = SchedulingSolverMode.Csp },
            timeOfDayOptions: new TimeOfDayOptions { Enabled = false });

        var result = await handler.Handle(
            CreateCommand(Guid.NewGuid()) with { MandatoryPoiIds = [mandatoryPoi.Id] },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Single(item => item.PoiId == mandatoryPoi.Id).RecommendationReason
            .Should().Be("Điểm bạn đã chọn");
        (await dbContext.ItineraryItems.SingleAsync(item => item.PointOfInterestId == mandatoryPoi.Id))
            .RecommendationReason.Should().Be("Điểm bạn đã chọn");
    }

    /// <summary>Rows saved before the fix still hold the English code; a replay reads them in Vietnamese.</summary>
    [Fact]
    public async Task Handle_ReplayOfARowSavedInEnglish_ReturnsAVietnameseVisitReason()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var handler = CreateHandler(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with { MandatoryPoiIds = [mandatoryPoi.Id] };
        await handler.Handle(command, CancellationToken.None);
        var saved = await dbContext.ItineraryItems.SingleAsync(item => item.PointOfInterestId == mandatoryPoi.Id);
        dbContext.Entry(saved).Property(item => item.RecommendationReason).CurrentValue = "Mandatory location";
        await dbContext.SaveChangesAsync();

        var replayed = await handler.Handle(command, CancellationToken.None);

        replayed.IsSuccess.Should().BeTrue();
        replayed.Value.Items.Single(item => item.PoiId == mandatoryPoi.Id).RecommendationReason
            .Should().Be("Điểm bạn đã chọn");
    }

    /// <summary>ADR-002 (G2): the response and the saved itinerary say how the schedule was produced; a replay says the same.</summary>
    [Fact]
    public async Task Handle_CspMode_ReturnsAndPersistsTheScheduleProvenance()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedPreferenceRankingPoisAsync(dbContext);
        var handler = CreateHandler(
            dbContext,
            generationOptions: new SchedulingGenerationOptions { SolverMode = SchedulingSolverMode.Csp });
        var command = CreateCommand(Guid.NewGuid()) with { AvailableMinutes = 150 };
        var expected = new SchedulingProvenanceDto(
            SchedulingSolverOutcomes.Csp,
            SchedulingSolverKinds.Csp,
            nameof(ObjectiveMode.Lexicographic),
            SearchCompleted: true,
            TimeOfDayRefined: false);

        var created = await handler.Handle(command, CancellationToken.None);
        var replayed = await handler.Handle(command, CancellationToken.None);

        created.IsSuccess.Should().BeTrue();
        created.Value.Provenance.Should().Be(expected);
        replayed.Value.Provenance.Should().Be(expected);
        var saved = await dbContext.Itineraries.AsNoTracking().SingleAsync();
        saved.SolverOutcome.Should().Be(SchedulingSolverOutcomes.Csp);
        saved.ObjectiveMode.Should().Be(nameof(ObjectiveMode.Lexicographic));
        saved.SearchCompleted.Should().BeTrue();
        saved.TimeOfDayRefined.Should().BeFalse();
    }

    /// <summary>
    /// ADR-002 (G2): a CSP timeout without a heuristic plan proves nothing about the request, so the request is released
    /// instead of failed, and the same idempotency key generates again.
    /// </summary>
    [Fact]
    public async Task Handle_WhenTheCspTimesOutWithoutAPlan_ReleasesTheRequestSoTheSameKeyCanRetry()
    {
        await using var dbContext = TestDbContext.Create();
        var (first, second) = await SeedPreferenceRankingPoisAsync(dbContext);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            AvailableMinutes = 150,
            MandatoryPoiIds = [first.Id, second.Id],
        };

        var timedOut = await CreateHandler(
                dbContext,
                generationOptions: new SchedulingGenerationOptions
                {
                    SolverMode = SchedulingSolverMode.Csp,
                    Csp = new CspOptions { TimeLimitMilliseconds = 0 },
                })
            .Handle(command, CancellationToken.None);

        timedOut.IsFailure.Should().BeTrue();
        timedOut.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationTimedOut);
        (await dbContext.SchedulingRequests.AsNoTracking().SingleAsync()).Status
            .Should().Be(SchedulingRequestStatus.Pending);

        var retried = await CreateHandler(
                dbContext,
                generationOptions: new SchedulingGenerationOptions { SolverMode = SchedulingSolverMode.Csp })
            .Handle(command, CancellationToken.None);

        // The two places need more than 150 minutes: generating again gives an over-time draft (UC-10 draft overflow).
        retried.IsSuccess.Should().BeTrue("the retry generated again instead of replaying the timeout");
    }

    [Fact]
    public async Task Handle_WhenCspModeIsWeightedUtility_GeneratesValidItineraryWithWeightedInputs()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions
            {
                Mode = ObjectiveMode.WeightedUtility,
            },
        };
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [mandatoryPoi.Id],
        };

        var result = await CreateHandler(
                dbContext,
                generationOptions: options)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.ItineraryId.Should().BeGreaterThan(0);
        (await dbContext.Itineraries.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_WhenShadowEnabledAndSampled_EnqueuesShadowWorkItemWithoutAffectingPrimaryResult()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await SeedSelectablePoiAsync(dbContext);
        var routeProvider = new RecordingRouteDurationProvider();
        var shadowRunner = new RecordingShadowRunner();
        var shadowOptions = new ShadowOptions
        {
            Enabled = true,
            SampleRate = 1.0,
            TimeoutMs = 5000,
        };

        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [mandatoryPoi.Id],
        };

        var result = await CreateHandler(
                dbContext,
                routeDurationProvider: routeProvider,
                shadowRunner: shadowRunner,
                shadowOptions: shadowOptions)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.ItineraryId.Should().BeGreaterThan(0);
        shadowRunner.EnqueuedItems.Should().HaveCount(1);
        shadowRunner.EnqueuedItems[0].RequestId.Should().Be(result.Value.SchedulingRequestId);
        shadowRunner.EnqueuedItems[0].RouteDurationMatrix.PointCount.Should().Be(routeProvider.LastPointCount);
        shadowRunner.EnqueuedItems[0].RouteDurationMatrix.GetMinutes(0, 1).Should().Be(15);
        routeProvider.CallCount.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_PassesTheLunchBreakChoiceToTheGenerationInput(bool lunchBreak)
    {
        await using var dbContext = TestDbContext.Create();
        await SeedSelectablePoiAsync(dbContext);
        var shadowRunner = new RecordingShadowRunner();
        var command = CreateCommand(Guid.NewGuid()) with { LunchBreak = lunchBreak };

        var result = await CreateHandler(
                dbContext,
                shadowRunner: shadowRunner,
                shadowOptions: new ShadowOptions { Enabled = true, SampleRate = 1.0, TimeoutMs = 5000 })
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        shadowRunner.EnqueuedItems.Should().ContainSingle()
            .Which.Input.LunchBreak.Should().Be(lunchBreak);
    }

    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic, ObjectiveMode.Lexicographic)]
    // The production configuration (appsettings.json).
    [InlineData(SchedulingSolverMode.Csp, ObjectiveMode.WeightedUtility)]
    public async Task Handle_AllowShorterVisits_FitsAChosenPlaceThatWouldOverflow(
        SchedulingSolverMode solverMode,
        ObjectiveMode objectiveMode)
    {
        await using var dbContext = TestDbContext.Create();
        var poi = await SeedSelectablePoiAsync(dbContext, "Long museum", 16.0471m, 108.2068m, visitMinutes: 120);
        var handler = CreateHandler(
            dbContext,
            generationOptions: new SchedulingGenerationOptions
            {
                SolverMode = solverMode,
                Csp = new CspOptions { Mode = objectiveMode },
            });
        // 25 minutes out, 120 on site and 30 back need 175 minutes.
        var command = CreateCommand(Guid.NewGuid()) with { AvailableMinutes = 160, MandatoryPoiIds = [poi.Id] };

        var overTime = await handler.Handle(command, CancellationToken.None);
        var shortened = await handler.Handle(
            command with { IdempotencyKey = Guid.NewGuid(), AllowShorterVisits = true },
            CancellationToken.None);

        // Without shorter visits the place keeps its full stay and the draft runs late (UC-10 draft overflow).
        overTime.IsSuccess.Should().BeTrue();
        overTime.Value.Items.Single(item => item.PoiId == poi.Id).StayDurationMinutes.Should().Be(120);
        shortened.IsSuccess.Should().BeTrue();
        shortened.Value.Items.Single(item => item.PoiId == poi.Id).StayDurationMinutes.Should().Be(105);
    }

    /// <summary>
    /// 15 minutes are missing and have to be split 7 and 8 between two equal visits. The preview lists the places the
    /// other way round and the CSP may have no time at all: creation still cuts exactly what was offered.
    /// </summary>
    [Theory]
    [InlineData(2500)]
    [InlineData(0)]
    public async Task Handle_ShorterVisitsOffer_CutsExactlyWhatThePreviewShowed(int cspTimeLimitMilliseconds)
    {
        await using var dbContext = TestDbContext.Create();
        var first = await SeedSelectablePoiAsync(dbContext, "First museum", 16.0471m, 108.2068m, visitMinutes: 120);
        var second = await SeedSelectablePoiAsync(dbContext, "Second museum", 16.0615m, 108.2277m, visitMinutes: 120);
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions
            {
                Mode = ObjectiveMode.WeightedUtility,
                TimeLimitMilliseconds = cspTimeLimitMilliseconds,
            },
        };
        // 25 + 120 + 25 + 120 + 30 = 320 minutes.
        var command = CreateCommand(Guid.NewGuid()) with { AvailableMinutes = 305, MandatoryPoiIds = [first.Id, second.Id] };
        var start = new RoutePoint(command.StartLatitude, command.StartLongitude);
        var preview = await new PlanFeasibilityAnalyzer(new FixedRouteDurationProvider(), options, _clock.UtcNow)
            .AnalyzeAsync(
                new GenerationInput(
                    command.StartAt.ToUniversalTime(),
                    TimeZoneInfo.FindSystemTimeZoneById(command.TimeZoneId),
                    start,
                    start,
                    command.AvailableMinutes,
                    command.TransportMode,
                    command.RestPreference,
                    command.BudgetVnd,
                    new[] { second, first }
                        .Select(poi => CreateSchedulingRequestCommandHandler.ToCandidate(poi, new HashSet<string>(), null))
                        .ToArray(),
                    [first.Id, second.Id]),
                CancellationToken.None);
        var offer = preview.Options.Single(option => option.Kind == PlanOptionKind.ShorterVisits);

        var created = await CreateHandler(dbContext, generationOptions: options).Handle(
            command with
            {
                StartAt = offer.StartAtUtc,
                AvailableMinutes = offer.AvailableMinutes,
                MandatoryPoiIds = offer.MandatoryPoiIds.ToArray(),
                AllowShorterVisits = offer.AllowShorterVisits,
                BudgetVnd = offer.BudgetVnd,
            },
            CancellationToken.None);

        created.IsSuccess.Should().BeTrue();
        created.Value.Items
            .Where(item => item.PoiId.HasValue)
            .ToDictionary(item => item.PoiId!.Value, item => item.StayDurationMinutes)
            .Should().BeEquivalentTo(offer.ShortenedVisits.ToDictionary(visit => visit.PoiId, visit => visit.ToMinutes));
    }

    // UC-10 phase 2 (A2): the pace scales the visit minutes of the places the system picks, never the mandatory ones.
    private static WeightedRequestInputsFactory DurationFactorFactory(double relaxed = 1.2, double moderate = 1.0, double fast = 1.0) =>
        new(new PersonalParamsFactory(Options.Create(new PersonalizationOptions
        {
            VisitDurationFactor = new Dictionary<TravelerPace, double>
            {
                [TravelerPace.Relaxed] = relaxed,
                [TravelerPace.Moderate] = moderate,
                [TravelerPace.Fast] = fast,
            },
        })));

    private async Task<(long MandatoryId, long OptionalId, Dictionary<long, int> Stays)> CreateWithPaceAsync(
        TravelerPace? pace,
        double relaxedFactor = 1.2)
    {
        await using var dbContext = TestDbContext.Create();
        var mandatory = await SeedSelectablePoiAsync(dbContext, "Mandatory place", 16.0471m, 108.2068m);
        var optional = await SeedSelectablePoiAsync(dbContext, "Optional place", 16.0480m, 108.2070m);
        var profile = TravelerProfile.CreateEmpty(42, _clock.UtcNow);
        profile.ReplacePreferences(null, null, pace, null, null, _clock.UtcNow);
        dbContext.TravelerProfiles.Add(profile);
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext, weightedInputsFactory: DurationFactorFactory(relaxedFactor)).Handle(
            CreateCommand(Guid.NewGuid()) with { AvailableMinutes = 360, MandatoryPoiIds = [mandatory.Id] },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var stays = result.Value.Items
            .Where(item => item.PoiId.HasValue)
            .ToDictionary(item => item.PoiId!.Value, item => item.StayDurationMinutes);
        return (mandatory.Id, optional.Id, stays);
    }

    [Fact]
    public async Task Handle_Relaxed_GivesOptionalPlacesTheScaledDuration_AndMandatoryTheOriginal()
    {
        var (mandatoryId, optionalId, stays) = await CreateWithPaceAsync(TravelerPace.Relaxed);

        stays[mandatoryId].Should().Be(60);
        stays.Should().ContainKey(optionalId, "a 6 hour window leaves room for the optional place");
        stays[optionalId].Should().Be(70);
    }

    [Theory]
    [InlineData(TravelerPace.Moderate)]
    [InlineData(TravelerPace.Fast)]
    [InlineData(null)]
    public async Task Handle_ModerateFastOrNoPace_KeepsOriginalDurations(TravelerPace? pace)
    {
        var (mandatoryId, optionalId, stays) = await CreateWithPaceAsync(pace);

        stays[mandatoryId].Should().Be(60);
        stays[optionalId].Should().Be(60);
    }

    // UC-10 draft overflow (5.1, acceptance 1): the chosen place needs more time than the window, so the traveler gets
    // a draft that returns late instead of an error.
    [Fact]
    public async Task Handle_ChosenPlaceNeedingMoreTime_SavesAnOverTimeDraft()
    {
        await using var dbContext = TestDbContext.Create();
        var poi = await SeedSelectablePoiAsync(dbContext, "Long museum", 16.0471m, 108.2068m, visitMinutes: 480);
        var command = CreateCommand(Guid.NewGuid()) with { AvailableMinutes = 120, MandatoryPoiIds = [poi.Id] };

        var result = await CreateHandler(dbContext).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Single(item => item.PoiId == poi.Id).StayDurationMinutes.Should().Be(480);
        var overflow = await OverflowOfAsync(dbContext, result.Value.ItineraryId);
        overflow.LateMinutes.Should().BeGreaterThan(0);
        overflow.UnplacedPoiIds.Should().BeEmpty();
    }

    // UC-10 draft overflow (5.1, acceptance 2): even midnight is too early for every place, so the fewest are left out
    // and reported; nothing is planned after midnight.
    [Fact]
    public async Task Handle_TooManyChosenPlacesForTheDay_LeavesTheFewestOutAndNeverPassesMidnight()
    {
        await using var dbContext = TestDbContext.Create();
        var places = new List<PointOfInterest>();
        foreach (var (name, latitude) in new[] { ("First museum", 16.0471m), ("Second museum", 16.0480m), ("Third museum", 16.0490m) })
        {
            var poi = PointOfInterest.Create(
                PoiCategory.Create("Culture", null), name, latitude, 108.2068m, 1, _clock.UtcNow,
                averageVisitDurationMinutes: 120);
            poi.ConfigurePlanningMetadata(60_000m, "https://example.com/" + places.Count, _clock.UtcNow);
            poi.AddOpeningHour(PoiOpeningHour.Create(2, new TimeOnly(7, 0), new TimeOnly(23, 59), false));
            dbContext.PointsOfInterest.Add(poi);
            places.Add(poi);
        }

        await dbContext.SaveChangesAsync();
        // 18:00 start: three visits of 120 minutes and their legs run past midnight, two of them do not.
        var command = CreateCommand(Guid.NewGuid()) with
        {
            StartAt = new DateTimeOffset(2026, 10, 20, 18, 0, 0, TimeSpan.FromHours(7)),
            AvailableMinutes = 120,
            MandatoryPoiIds = places.Select(poi => poi.Id).ToArray(),
        };

        var result = await CreateHandler(dbContext).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var midnight = new DateTimeOffset(2026, 10, 21, 0, 0, 0, TimeSpan.FromHours(7));
        result.Value.Items.Should().OnlyContain(item => item.PlannedDeparture <= midnight);
        var overflow = await OverflowOfAsync(dbContext, result.Value.ItineraryId);
        overflow.UnplacedPoiIds.Should().ContainSingle();
        overflow.PlannedReturnUtc.Should().BeOnOrBefore(midnight);
        result.Value.Items.Where(item => item.PoiId.HasValue).Should().HaveCount(2);
        // The place left out stays chosen.
        (await dbContext.SchedulingRequests.AsNoTracking().SingleAsync()).MandatoryPoiIdsJson
            .Should().Contain(overflow.UnplacedPoiIds[0].ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Handle_PrimaryBaNaHillsWithFarApartPlaces_PreviewAndCreateBothKeepBaNa()
    {
        await using var dbContext = TestDbContext.Create();
        var themePark = PoiCategory.Create("Công viên chủ đề", null);
        var nature = PoiCategory.Create("Thiên nhiên", null);

        PointOfInterest MakePoi(
            PoiCategory category,
            string name,
            decimal lat,
            decimal lng,
            int visitMinutes,
            decimal cost,
            TimeOnly open,
            TimeOnly close)
        {
            var poi = PointOfInterest.Create(category, name, lat, lng, 1, _clock.UtcNow, averageVisitDurationMinutes: visitMinutes);
            poi.ConfigurePlanningMetadata(cost, "https://example.com/" + Uri.EscapeDataString(name), _clock.UtcNow);
            poi.AddOpeningHour(PoiOpeningHour.Create(2, open, close, false));
            dbContext.PointsOfInterest.Add(poi);
            return poi;
        }

        var baNa = MakePoi(themePark, "Khu du lịch Bà Nà", 15.997596m, 107.988215m, 300, 1_000_000m, new TimeOnly(8, 0), new TimeOnly(22, 0));
        var vinWonders = MakePoi(themePark, "VinWonders Nam Hội An", 15.786808m, 108.408690m, 180, 650_000m, new TimeOnly(9, 0), new TimeOnly(19, 0));
        var linhUng = MakePoi(nature, "Chùa Linh Ứng Sơn Trà", 16.100205m, 108.277882m, 80, 0m, new TimeOnly(5, 0), new TimeOnly(21, 0));
        var haiVan = MakePoi(nature, "Đèo Hải Vân", 16.187700m, 108.131300m, 90, 0m, new TimeOnly(6, 0), new TimeOnly(18, 0));
        await dbContext.SaveChangesAsync();

        // Realistic far-apart travel (90m between distinct corners, 60m to/from start Cầu Rồng) with untouched R = 10 km.
        var farRoads = new FixedRouteDurationProvider(60);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            StartAt = new DateTimeOffset(2026, 10, 20, 8, 0, 0, TimeSpan.FromHours(7)),
            StartLatitude = 16.061104m,
            StartLongitude = 108.227693m,
            ExplorationLatitude = baNa.Latitude,
            ExplorationLongitude = baNa.Longitude,
            AvailableMinutes = 540,
            SearchRadiusKm = 10m,
            BudgetVnd = null,
            MandatoryPoiIds = [baNa.Id, vinWonders.Id, linhUng.Id, haiVan.Id],
            RestPreference = RestPreference.Auto,
        };

        var preview = await new PreviewSchedulingRequestQueryHandler(dbContext, _clock, farRoads)
            .Handle(new PreviewSchedulingRequestQuery(command), CancellationToken.None);

        preview.IsSuccess.Should().BeTrue(preview.ErrorMessage);
        preview.Value.Feasible.Should().BeFalse();
        var dropOptions = preview.Value.Options.Where(option => option.Kind == PlanOptionKind.DropPlaces).ToArray();
        dropOptions.Should().NotBeEmpty();
        dropOptions[0].MandatoryPoiIds.Should().Contain(baNa.Id);
        dropOptions[0].DroppedPoiIds.Should().NotContain(baNa.Id);

        var created = await CreateHandler(dbContext, routeDurationProvider: farRoads)
            .Handle(command, CancellationToken.None);

        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
        created.Value.Items.Should().Contain(item => item.PoiId == baNa.Id && item.StayDurationMinutes == 300);
        var overflow = await OverflowOfAsync(dbContext, created.Value.ItineraryId);
        overflow.UnplacedPoiIds.Should().NotContain(baNa.Id);
    }

    private static async Task<ItineraryOverflowDto> OverflowOfAsync(TestDbContext dbContext, long itineraryId)
    {
        var itinerary = await dbContext.Itineraries
            .AsNoTracking()
            .Include(item => item.Items)
            .SingleAsync(item => item.Id == itineraryId);
        var request = await dbContext.SchedulingRequests.AsNoTracking().SingleAsync();
        return ItineraryOverflowDto.From(itinerary, request);
    }

    // A place that is only too long gives an over-time draft instead (see the tests above).
    [Theory]
    [InlineData("over-budget")]
    [InlineData("closed-that-day")]
    [InlineData("unreachable")]
    [InlineData("transit-unsupported")]
    public async Task Handle_AllowShorterVisits_WhenShorteningCannotHelp_KeepsTheSameError(string reason)
    {
        await using var dbContext = TestDbContext.Create();
        var poi = PointOfInterest.Create(
            PoiCategory.Create("Culture", null), "Chosen museum", 16.0471m, 108.2068m, 1, _clock.UtcNow,
            averageVisitDurationMinutes: 120);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/chosen", _clock.UtcNow);
        // The trip starts on a Tuesday (2).
        poi.AddOpeningHour(PoiOpeningHour.Create(
            (byte)(reason == "closed-that-day" ? 3 : 2), new TimeOnly(7, 0), new TimeOnly(20, 0), false));
        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        IRouteDurationProvider routing = reason switch
        {
            "unreachable" => new UnreachableRouteDurationProvider(),
            "transit-unsupported" => new FailingRouteDurationProvider(
                RouteDurationProviderFailureKind.UnsupportedMode, supportsTransit: true),
            _ => new FixedRouteDurationProvider(),
        };
        var handler = CreateHandler(dbContext, routeDurationProvider: routing);
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [poi.Id],
            AvailableMinutes = 480,
            BudgetVnd = reason == "over-budget" ? 50_000m : 800_000m,
            TransportMode = reason == "transit-unsupported" ? TransportMode.PublicTransit : TransportMode.Motorbike,
        };

        var withoutShortening = await handler.Handle(command, CancellationToken.None);
        var withShortening = await handler.Handle(
            command with { IdempotencyKey = Guid.NewGuid(), AllowShorterVisits = true },
            CancellationToken.None);

        withoutShortening.IsFailure.Should().BeTrue();
        withShortening.IsFailure.Should().BeTrue();
        withShortening.ErrorCode.Should().Be(withoutShortening.ErrorCode);
        withShortening.ErrorMessage.Should().Be(withoutShortening.ErrorMessage);
    }

    // UC-10 D4 (2026-12-22): a chosen place whose price is unknown is planned under a budget; its price is not counted.
    [Fact]
    public async Task Handle_ChosenPlaceWithUnknownCost_UnderABudget_IsPlanned()
    {
        await using var dbContext = TestDbContext.Create();
        var poi = PointOfInterest.Create(
            PoiCategory.Create("Culture", null), "Chosen museum", 16.0471m, 108.2068m, 1, _clock.UtcNow,
            averageVisitDurationMinutes: 120);
        poi.ConfigurePlanningMetadata(null, "https://example.com/chosen", _clock.UtcNow);
        poi.AddOpeningHour(PoiOpeningHour.Create(2, new TimeOnly(7, 0), new TimeOnly(20, 0), false));
        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        var handler = CreateHandler(dbContext, routeDurationProvider: new FixedRouteDurationProvider());
        var command = CreateCommand(Guid.NewGuid()) with
        {
            MandatoryPoiIds = [poi.Id],
            AvailableMinutes = 480,
            BudgetVnd = 800_000m,
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var visit = await dbContext.ItineraryItems.AsNoTracking().SingleAsync(item => item.PointOfInterestId == poi.Id);
        visit.EstimatedCost.Should().BeNull();
    }

    [Theory]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 1)]
    // One extra matrix for the chosen places on their own.
    [InlineData(true, true, 2)]
    public async Task Handle_CallsRoutingAgainOnlyToFitChosenPlaces(
        bool allowShorterVisits,
        bool choosesAPlace,
        int expectedCalls)
    {
        await using var dbContext = TestDbContext.Create();
        var chosen = await SeedSelectablePoiAsync(dbContext);
        await SeedSelectablePoiAsync(dbContext, "Dragon Bridge", 16.0615m, 108.2277m);
        var routing = new RecordingRouteDurationProvider();
        var command = CreateCommand(Guid.NewGuid()) with
        {
            AllowShorterVisits = allowShorterVisits,
            MandatoryPoiIds = choosesAPlace ? [chosen.Id] : [],
        };

        var result = await CreateHandler(dbContext, routeDurationProvider: routing)
            .Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        routing.CallCount.Should().Be(expectedCalls);
    }

    private sealed class UnreachableRouteDurationProvider : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            var durations = new int[points.Count, points.Count];
            var unreachable = new bool[points.Count, points.Count];
            for (var row = 0; row < points.Count; row++)
            {
                for (var column = 0; column < points.Count; column++)
                {
                    // The start and end reach each other; no road reaches any place.
                    var isPlace = points[row].PoiId.HasValue || points[column].PoiId.HasValue;
                    unreachable[row, column] = row != column && isPlace;
                    durations[row, column] = row == column ? 0 : 15;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations, unreachable));
        }
    }

    private sealed class RecordingShadowRunner : IShadowSchedulingRunner
    {
        public List<ShadowWorkItem> EnqueuedItems { get; } = [];

        public void Enqueue(ShadowWorkItem item)
        {
            EnqueuedItems.Add(item);
        }
    }

    private CreateSchedulingRequestCommandHandler CreateHandler(
        TestDbContext dbContext,
        IRouteDurationProvider? routeDurationProvider = null,
        RecordingPoiRankingProvider? rankingProvider = null,
        ISchedulingRequestLock? schedulingRequestLock = null,
        PersonalizationRankingOptions? rankingOptions = null,
        SchedulingGenerationOptions? generationOptions = null,
        bool providerEnabled = true,
        IItineraryExplanationProvider? explanationProvider = null,
        ItineraryExplanationExecutionOptions? explanationOptions = null,
        ILogger<CreateSchedulingRequestCommandHandler>? explanationLogger = null,
        IGenerateRateLimiter? generateRateLimiter = null,
        SchedulingReservationOptions? reservationOptions = null,
        WeightedRequestInputsFactory? weightedInputsFactory = null,
        IShadowSchedulingRunner? shadowRunner = null,
        ShadowOptions? shadowOptions = null,
        IItineraryExplanationQueue? explanationQueue = null,
        TimeOfDayOptions? timeOfDayOptions = null)
    {
        return new(
            dbContext,
            _clock,
            routeDurationProvider ?? new FixedRouteDurationProvider(),
            schedulingRequestLock ?? new NoOpSchedulingRequestLock(),
            CreateRankingOrchestrator(
                dbContext,
                rankingProvider ?? new RecordingPoiRankingProvider(),
                rankingOptions,
                providerEnabled),
            generationOptions,
            explanationProvider,
            explanationOptions,
            explanationLogger,
            generateRateLimiter,
            reservationOptions,
            timeOfDayOptions: timeOfDayOptions,
            weightedInputsFactory: weightedInputsFactory,
            shadowRunner: shadowRunner,
            shadowOptions: shadowOptions,
            explanationQueue: explanationQueue);
    }

    private static ItineraryExplanationExecutionOptions EnabledExplanationOptions() =>
        new() { Enabled = true };

    private static ItineraryExplanationExecutionOptions BackgroundExplanationOptions() =>
        new() { Enabled = true, BackgroundEnabled = true };

    private static PoiRankingOrchestrator CreateRankingOrchestrator(
        IApplicationDbContext dbContext,
        IPoiRankingProvider rankingProvider,
        PersonalizationRankingOptions? rankingOptions,
        bool providerEnabled = true)
    {
        return new PoiRankingOrchestrator(
            new PersonalBehaviorFeatureAggregator(dbContext),
            rankingProvider,
            rankingOptions ?? new PersonalizationRankingOptions(),
            providerEnabled,
            NullLogger<PoiRankingOrchestrator>.Instance);
    }

    private static PersonalizationRankingOptions TieBreakerOnlyOptions() => new()
    {
        CategoryAffinityWeight = 0m,
        TagAffinityWeight = 0m,
        BehaviorAffinityWeight = 1m,
        ScenicQualityWeight = 0m,
        PhotoQualityWeight = 0m,
        MaxProviderCandidates = 1,
    };

    private static PersonalizationRankingOptions MatrixOrderingOptions() => new()
    {
        BaseWeight = 0m,
        AiWeight = 1m,
        MaxProviderCandidates = 2,
    };

    private static PersonalizationRankingOptions BaseOnlyScenicOptions() => new()
    {
        CategoryAffinityWeight = 0m,
        TagAffinityWeight = 0m,
        BehaviorAffinityWeight = 0m,
        ScenicQualityWeight = 1m,
        PhotoQualityWeight = 0m,
        MaxProviderCandidates = 2,
    };

    private static async Task<IReadOnlyList<PointOfInterest>> SeedMandatoryMatrixPoisAsync(
        TestDbContext dbContext)
    {
        var mandatoryPois = new List<PointOfInterest>();
        for (var index = 0; index < 5; index++)
        {
            mandatoryPois.Add(await SeedSelectablePoiAsync(
                dbContext,
                $"Mandatory {index}",
                16.0471m + (index * 0.00001m),
                108.2068m + (index * 0.00001m)));
        }

        return mandatoryPois;
    }

    private static Task<PointOfInterest> SeedSelectablePoiAsync(TestDbContext dbContext) =>
        SeedSelectablePoiAsync(dbContext, "Cham Museum", 16.0471m, 108.2068m);

    private static async Task<PointOfInterest> SeedSelectablePoiAsync(
        TestDbContext dbContext,
        string name,
        decimal latitude,
        decimal longitude,
        int visitMinutes = 60)
    {
        var category = PoiCategory.Create("Culture", null);
        var poi = PointOfInterest.Create(
            category,
            name,
            latitude,
            longitude,
            1,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            averageVisitDurationMinutes: visitMinutes);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/cham", DateTimeOffset.UtcNow);
        poi.AddOpeningHour(PoiOpeningHour.Create(2, new TimeOnly(7, 0), new TimeOnly(20, 0), false));
        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        return poi;
    }

    private async Task<(PointOfInterest FallbackPoi, PointOfInterest PreferredPoi)>
        SeedPreferenceRankingPoisAsync(TestDbContext dbContext)
    {
        var fallbackPoi = CreateSelectablePoi(
            PoiCategory.Create("Nature", null),
            "Fallback attraction",
            16.0471m,
            108.2068m,
            "https://example.com/fallback");
        var preferredPoi = CreateSelectablePoi(
            PoiCategory.Create("Culture", null),
            "Preferred museum",
            16.0472m,
            108.2069m,
            "https://example.com/preferred");

        dbContext.PointsOfInterest.AddRange(fallbackPoi, preferredPoi);
        await dbContext.SaveChangesAsync();
        return (fallbackPoi, preferredPoi);
    }

    private PointOfInterest CreateSelectablePoi(
        PoiCategory category,
        string name,
        decimal latitude,
        decimal longitude,
        string sourceUrl)
    {
        var poi = PointOfInterest.Create(
            category,
            name,
            latitude,
            longitude,
            1,
            _clock.UtcNow,
            averageVisitDurationMinutes: 60);
        poi.ConfigurePlanningMetadata(60_000m, sourceUrl, _clock.UtcNow);
        poi.AddOpeningHour(PoiOpeningHour.Create(
            2,
            new TimeOnly(7, 0),
            new TimeOnly(20, 0),
            false));
        return poi;
    }

    private static long?[] VisitPoiIds(SchedulingResponseDto response) =>
        response.Items
            .Where(item => item.ItemKind == ItineraryItemKind.Visit)
            .Select(item => item.PoiId)
            .ToArray();

    private static Result<ItineraryExplanationResult> ValidExplanationResult(
        ItineraryExplanationInput input) =>
        Result.Success(new ItineraryExplanationResult(
            input.Items.Select(item => new ItineraryExplanationItemResult(
                item.SequenceNo,
                item.PoiId,
                $"Nội dung AI cho mục {item.SequenceNo}.")).ToArray()));

    private static SchedulingInvariantSnapshot SchedulingInvariant(SchedulingItemDto item) =>
        new(
            item.SequenceNo,
            item.PoiId,
            item.ItemKind,
            item.PlannedArrival,
            item.PlannedDeparture,
            item.StayDurationMinutes,
            item.TravelDurationToNextMinutes,
            item.EstimatedCost,
            item.IsMandatory,
            item.RecommendationReason);

    private static async Task AssertSuccessfulReplayAsync(
        TestDbContext dbContext,
        SchedulingResponseDto first,
        SchedulingResponseDto replay,
        IReadOnlyCollection<long?> originalOrder)
    {
        replay.ItineraryId.Should().Be(first.ItineraryId);
        VisitPoiIds(replay).Should().Equal(originalOrder);
        (await dbContext.Itineraries.CountAsync()).Should().Be(1);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_InfeasibleScheduling_GivesTheRateLimitSlotBack()
    {
        await using var dbContext = TestDbContext.Create();
        var limiter = new RecordingGenerateRateLimiter();

        var result = await CreateHandler(dbContext, generateRateLimiter: limiter)
            .Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        limiter.Acquired.Should().Be(1);
        limiter.Released.Should().Equal("permit-1");
    }

    [Fact]
    public async Task Handle_SuccessfulScheduling_KeepsTheRateLimitSlot()
    {
        await using var dbContext = TestDbContext.Create();
        var poi = await SeedSelectablePoiAsync(dbContext);
        var limiter = new RecordingGenerateRateLimiter();

        var result = await CreateHandler(dbContext, generateRateLimiter: limiter)
            .Handle(CreateCommand(Guid.NewGuid()) with { MandatoryPoiIds = [poi.Id] }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        limiter.Acquired.Should().Be(1);
        limiter.Released.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WhenRoutingProviderFails_KeepsTheRateLimitSlot()
    {
        await using var dbContext = TestDbContext.Create();
        var poi = await SeedSelectablePoiAsync(dbContext);
        var limiter = new RecordingGenerateRateLimiter();

        var result = await CreateHandler(
                dbContext,
                routeDurationProvider: new FailingRouteDurationProvider(RouteDurationProviderFailureKind.Unavailable),
                generateRateLimiter: limiter)
            .Handle(CreateCommand(Guid.NewGuid()) with { MandatoryPoiIds = [poi.Id] }, CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.RoutingProviderUnavailable);
        limiter.Released.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WhenTheCspTimesOut_KeepsTheRateLimitSlot()
    {
        await using var dbContext = TestDbContext.Create();
        var (first, second) = await SeedPreferenceRankingPoisAsync(dbContext);
        var limiter = new RecordingGenerateRateLimiter();

        var result = await CreateHandler(
                dbContext,
                generationOptions: new SchedulingGenerationOptions
                {
                    SolverMode = SchedulingSolverMode.Csp,
                    Csp = new CspOptions { TimeLimitMilliseconds = 0 },
                },
                generateRateLimiter: limiter)
            .Handle(CreateCommand(Guid.NewGuid()) with
            {
                AvailableMinutes = 150,
                MandatoryPoiIds = [first.Id, second.Id],
            }, CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationTimedOut);
        limiter.Released.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WhenGivingTheSlotBackFails_StillReturnsTheSameInfeasibleFailure()
    {
        await using var dbContext = TestDbContext.Create();
        var limiter = new RecordingGenerateRateLimiter(releaseThrows: true);

        var result = await CreateHandler(dbContext, generateRateLimiter: limiter)
            .Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
    }

    [Fact]
    public async Task Handle_ReplayOfAFailedRequest_NeitherTakesNorGivesASlot()
    {
        await using var dbContext = TestDbContext.Create();
        var limiter = new RecordingGenerateRateLimiter();
        var handler = CreateHandler(dbContext, generateRateLimiter: limiter);
        var command = CreateCommand(Guid.NewGuid());

        await handler.Handle(command, CancellationToken.None);
        var replay = await handler.Handle(command, CancellationToken.None);

        replay.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        limiter.Acquired.Should().Be(1);
        limiter.Released.Should().HaveCount(1);
    }

    [Fact]
    public async Task Handle_InfeasibleRequestFollowedAtOnceByAnother_IsNotAnsweredWithTheCooldown()
    {
        await using var dbContext = TestDbContext.Create();
        var limiter = new TripMate.Infrastructure.Services.InMemoryGenerateRateLimiter(
            _clock,
            new TripMate.Infrastructure.Services.SchedulingRateLimitOptions
            {
                Provider = TripMate.Infrastructure.Services.SchedulingRateLimitProvider.SingleInstance,
                MaxFreshGenerationsPerMinute = 3,
                CooldownSeconds = 15,
            });
        var handler = CreateHandler(dbContext, generateRateLimiter: limiter);

        var first = await handler.Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);
        var second = await handler.Handle(CreateCommand(Guid.NewGuid()), CancellationToken.None);

        first.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        second.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
    }

    private sealed class RecordingGenerateRateLimiter(bool releaseThrows = false) : IGenerateRateLimiter
    {
        public int Acquired { get; private set; }

        public List<string> Released { get; } = [];

        public ValueTask<GenerateRateLimitDecision> TryAcquireAsync(
            long userId,
            CancellationToken cancellationToken)
        {
            Acquired++;
            return ValueTask.FromResult(new GenerateRateLimitDecision(
                Allowed: true,
                PermitToken: $"permit-{Acquired}"));
        }

        public ValueTask ReleaseAsync(long userId, string permitToken, CancellationToken cancellationToken)
        {
            Released.Add(permitToken);
            return releaseThrows
                ? throw new InvalidOperationException("The limiter store is down.")
                : ValueTask.CompletedTask;
        }
    }

    private static CreateSchedulingRequestCommand CreateCommand(Guid key) => new(
        TravelerUserId: 42,
        IdempotencyKey: key,
        StartAt: new DateTimeOffset(2026, 10, 20, 8, 0, 0, TimeSpan.FromHours(7)),
        TimeZoneId: "Asia/Ho_Chi_Minh",
        StartLatitude: 16.0544m,
        StartLongitude: 108.2022m,
        ExplorationLatitude: 16.0471m,
        ExplorationLongitude: 108.2068m,
        EndPoiId: null,
        ReturnToStart: true,
        AvailableMinutes: 480,
        TransportMode: TransportMode.Motorbike,
        SearchRadiusKm: 10m,
        BudgetVnd: 800_000m,
        MandatoryPoiIds: [],
        RestPreference: RestPreference.None);

    private static async Task AssertInfeasibleReplayAsync(
        CreateSchedulingRequestCommandHandler handler,
        CreateSchedulingRequestCommand command,
        TestDbContext dbContext)
    {
        var first = await handler.Handle(command, CancellationToken.None);
        var replay = await handler.Handle(command, CancellationToken.None);

        first.IsFailure.Should().BeTrue();
        first.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        replay.IsFailure.Should().BeTrue();
        replay.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(1);
        (await dbContext.SchedulingRequests.SingleAsync()).Status.Should().Be(SchedulingRequestStatus.Failed);
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
    }

    private sealed class FixedRouteDurationProvider(int legMinutes = 15) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            var durations = new int[points.Count, points.Count];
            var meters = new int[points.Count, points.Count];
            for (var row = 0; row < points.Count; row++)
            {
                for (var column = 0; column < points.Count; column++)
                {
                    durations[row, column] = row == column ? 0 : legMinutes;
                    meters[row, column] = row == column ? 0 : 6000;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations, unreachable: null, meters: meters));
        }
    }

    private sealed class FailingRouteDurationProvider(
        RouteDurationProviderFailureKind failureKind, bool supportsTransit = false) : IRouteDurationProvider
    {
        public bool SupportsTransportMode(TransportMode mode) => supportsTransit || mode != TransportMode.PublicTransit;
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken) =>
            Task.FromException<RouteDurationMatrix>(new RouteDurationProviderException(
                "Mapbox",
                failureKind,
                "safe provider failure",
                new HttpRequestException("sensitive transport detail")));
    }

    private sealed class CallerCancelingFailingRouteDurationProvider(
        CancellationTokenSource callerCancellation) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            callerCancellation.Cancel();
            return Task.FromException<RouteDurationMatrix>(new RouteDurationProviderException(
                "Mapbox",
                RouteDurationProviderFailureKind.Timeout,
                "safe provider failure",
                new TaskCanceledException("transient timeout")));
        }
    }

    private sealed class UnexpectedFailureRouteDurationProvider(Exception exception)
        : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken) =>
            Task.FromException<RouteDurationMatrix>(exception);
    }

    private sealed class CallerCancelingRouteDurationProvider(CancellationTokenSource callerCancellation)
        : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            callerCancellation.Cancel();
            return Task.FromCanceled<RouteDurationMatrix>(cancellationToken);
        }
    }

    private sealed class FailOnceRouteDurationProvider : IRouteDurationProvider
    {
        public int CallCount { get; private set; }

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            CallCount++;
            if (CallCount == 1)
            {
                return Task.FromException<RouteDurationMatrix>(new RouteDurationProviderException(
                    "Mapbox",
                    RouteDurationProviderFailureKind.Timeout,
                    "safe provider failure",
                    new TaskCanceledException("transient timeout")));
            }

            var durations = new int[points.Count, points.Count];
            for (var from = 0; from < points.Count; from++)
            {
                for (var to = 0; to < points.Count; to++)
                {
                    durations[from, to] = from == to ? 0 : 10;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations));
        }
    }

    private sealed class FunnelMetricCapture : IDisposable
    {
        private readonly MeterListener _listener;

        public FunnelMetricCapture()
        {
            _listener = new MeterListener
            {
                InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == CandidatePoolFunnelTelemetry.MeterName)
                    {
                        listener.EnableMeasurementEvents(instrument);
                    }
                },
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                string? attempt = tags.ToArray()
                    .SingleOrDefault(tag => tag.Key == "attempt").Value?.ToString();
                string? outcome = tags.ToArray()
                    .SingleOrDefault(tag => tag.Key == "outcome").Value?.ToString();
                string? stage = tags.ToArray()
                    .SingleOrDefault(tag => tag.Key == "stage").Value?.ToString();
                if (instrument.Name == CandidatePoolFunnelTelemetry.AttemptCountName)
                {
                    Attempts.Add($"{attempt}:{outcome}");
                }

                if (instrument.Name == CandidatePoolFunnelTelemetry.StageCandidateCountName
                    && stage == CandidatePoolFunnelDimensions.StageFinalizeValidFrozenPool)
                {
                    FinalizeCounts.Add((value, attempt!));
                }
            });
            _listener.Start();
        }

        public List<string> Attempts { get; } = [];

        public List<(long Value, string Attempt)> FinalizeCounts { get; } = [];

        public void Dispose() => _listener.Dispose();
    }

    private sealed record SchedulingInvariantSnapshot(
        int SequenceNo,
        long? PoiId,
        ItineraryItemKind ItemKind,
        DateTimeOffset PlannedArrival,
        DateTimeOffset PlannedDeparture,
        int StayDurationMinutes,
        int? TravelDurationToNextMinutes,
        decimal? EstimatedCost,
        bool IsMandatory,
        string? RecommendationReason);

    private sealed class RecordingRouteDurationProvider : IRouteDurationProvider
    {
        public Action? BeforeReturn { get; init; }

        public int CallCount { get; private set; }

        public int LastPointCount { get; private set; }

        public IReadOnlyList<RoutePoint> LastPoints { get; private set; } = [];

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastPointCount = points.Count;
            LastPoints = points.ToArray();
            BeforeReturn?.Invoke();
            var durations = new int[points.Count, points.Count];
            for (var row = 0; row < points.Count; row++)
            {
                for (var column = 0; column < points.Count; column++)
                {
                    durations[row, column] = row == column ? 0 : 15;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations));
        }
    }

    private sealed class NoOpSchedulingRequestLock : ISchedulingRequestLock
    {
        public Task AcquireAsync(
            long travelerUserId,
            Guid idempotencyKey,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FailOnSecondAcquireSchedulingRequestLock : ISchedulingRequestLock
    {
        public int CallCount { get; private set; }

        public Task AcquireAsync(
            long travelerUserId,
            Guid idempotencyKey,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return CallCount == 1
                ? Task.CompletedTask
                : Task.FromException(new InvalidOperationException("reservation release failed"));
        }
    }

    private sealed class FailSecondAcquireOnceSchedulingRequestLock(Exception exception)
        : ISchedulingRequestLock
    {
        public int CallCount { get; private set; }

        public Task AcquireAsync(
            long travelerUserId,
            Guid idempotencyKey,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return CallCount == 2
                ? Task.FromException(exception)
                : Task.CompletedTask;
        }
    }

    private sealed class CancelSecondAcquireOnceSchedulingRequestLock(
        CancellationTokenSource callerCancellation) : ISchedulingRequestLock
    {
        public int CallCount { get; private set; }

        public Task AcquireAsync(
            long travelerUserId,
            Guid idempotencyKey,
            CancellationToken cancellationToken)
        {
            CallCount++;
            if (CallCount != 2)
            {
                return Task.CompletedTask;
            }

            callerCancellation.Cancel();
            return Task.FromCanceled(cancellationToken);
        }
    }

    private sealed class RejectingGenerateRateLimiter(
        string errorCode = SchedulingErrorCodes.GenerationRateLimited,
        int retryAfterSeconds = 30) : IGenerateRateLimiter
    {
        public ValueTask<GenerateRateLimitDecision> TryAcquireAsync(
            long userId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new GenerateRateLimitDecision(
                Allowed: false,
                ErrorCode: errorCode,
                RetryAfterSeconds: retryAfterSeconds));
    }

    private sealed class CountingAllowingGenerateRateLimiter : IGenerateRateLimiter
    {
        public int CallCount { get; private set; }

        public ValueTask<GenerateRateLimitDecision> TryAcquireAsync(
            long userId,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return ValueTask.FromResult(new GenerateRateLimitDecision(Allowed: true));
        }
    }

    private sealed class CallerCancelingRejectingGenerateRateLimiter(
        CancellationTokenSource callerCancellation) : IGenerateRateLimiter
    {
        public ValueTask<GenerateRateLimitDecision> TryAcquireAsync(
            long userId,
            CancellationToken cancellationToken)
        {
            callerCancellation.Cancel();
            return ValueTask.FromCanceled<GenerateRateLimitDecision>(cancellationToken);
        }
    }

    private sealed class RecordingSchedulingRequestLock : ISchedulingRequestLock
    {
        public int CallCount { get; private set; }

        public Task AcquireAsync(
            long travelerUserId,
            Guid idempotencyKey,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.CompletedTask;
        }
    }

    // UC-10 TripMate AI provider spec, A2: the ranking provider is called only when the traveler has a
    // preference token, so tests that need that call give traveler 42 one interest no seeded POI matches.
    private async Task AddUnmatchedTravelerInterestAsync(TestDbContext dbContext)
    {
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(42, "[\"unmatched-interest\"]", _clock.UtcNow));
        await dbContext.SaveChangesAsync();
    }

    private sealed class RecordingPoiRankingProvider : IPoiRankingProvider
    {
        public Action? BeforeReturn { get; init; }

        public Func<PoiRankingRequest, IReadOnlyCollection<PoiRankingItem>>? RankedItemsFactory
        {
            get;
            init;
        }

        public int CallCount { get; private set; }

        public PoiRankingRequest? LastRequest { get; private set; }

        public Task<Result<PoiRankingResult>> RankAsync(
            PoiRankingRequest request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            BeforeReturn?.Invoke();
            return Task.FromResult(Result.Success(new PoiRankingResult(
                RankedItemsFactory?.Invoke(request)
                ?? request.Candidates
                    .Select(candidate => new PoiRankingItem(candidate.PoiId, 0.5m, null))
                    .ToArray())));
        }
    }

    private sealed class RecordingTimeFitFactory(long poiId) : ITimeFitProviderFactory
    {
        public GenerationCandidate? ObservedCandidate { get; private set; }

        public bool SunriseWindowObserved { get; private set; }

        public ITimeFitProvider Create(RoutingContext context)
        {
            var node = Enumerable.Range(0, context.Nodes.Count)
                .First(index => context.Nodes[index].Candidate.Id == poiId);
            ObservedCandidate = context.Nodes[node].Candidate;
            var provider = new RealTimeFitProvider(context);
            SunriseWindowObserved = provider.GetWindows(node).Any(window => window.Factor > 1.0);
            return provider;
        }
    }

    /// <summary>The waiting list of background explanations; <see cref="Accept"/> false behaves like a full one.</summary>
    private sealed class RecordingExplanationQueue : IItineraryExplanationQueue
    {
        public bool Accept { get; init; } = true;

        public int Offered { get; private set; }

        public List<ItineraryExplanationJob> Jobs { get; } = [];

        public bool TryEnqueue(ItineraryExplanationJob job)
        {
            Offered++;
            if (Accept)
            {
                Jobs.Add(job);
            }

            return Accept;
        }
    }

    private sealed class RecordingItineraryExplanationProvider
        : IItineraryExplanationProvider
    {
        public Action? BeforeCall { get; init; }

        public Func<ItineraryExplanationInput, Result<ItineraryExplanationResult>>?
            ResultFactory
        { get; init; }

        public Func<
            ItineraryExplanationInput,
            CancellationToken,
            Task<Result<ItineraryExplanationResult>>>? AsyncResultFactory
        { get; init; }

        public int CallCount { get; private set; }

        public ItineraryExplanationInput? LastInput { get; private set; }

        public async Task<Result<ItineraryExplanationResult>> ExplainAsync(
            ItineraryExplanationInput input,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastInput = input;
            BeforeCall?.Invoke();
            if (AsyncResultFactory is not null)
            {
                return await AsyncResultFactory(input, cancellationToken);
            }

            return ResultFactory?.Invoke(input)
                ?? Result.Failure<ItineraryExplanationResult>(
                    ExplanationProviderErrorCodes.InvalidResponse,
                    "No test result was configured.");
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