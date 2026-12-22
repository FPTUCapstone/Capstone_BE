using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.RecommendationFeedback.Derived;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Trips.Common;
using TripMate.Application.Features.Trips.Create;
using TripMate.Application.Features.Trips.Get;
using TripMate.Application.Features.Trips.Planning;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Trips;

public sealed class CreateTripCommandHandlerTests
{
    internal sealed class NoOpLock : ISchedulingRequestLock
    {
        public Task AcquireAsync(long travelerUserId, Guid idempotencyKey, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    internal sealed class CountingLimiter(bool allowed = true, bool releaseThrows = false) : IGenerateRateLimiter
    {
        public int Calls { get; private set; }

        public List<string> Released { get; } = [];

        public ValueTask ReleaseAsync(long userId, string permitToken, CancellationToken cancellationToken)
        {
            Released.Add(permitToken);
            return releaseThrows
                ? throw new InvalidOperationException("The limiter store is down.")
                : ValueTask.CompletedTask;
        }

        public ValueTask<GenerateRateLimitDecision> TryAcquireAsync(long userId, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(allowed
                ? new GenerateRateLimitDecision(Allowed: true, PermitToken: $"permit-{Calls}")
                : new GenerateRateLimitDecision(
                    Allowed: false,
                    ErrorCode: SchedulingErrorCodes.GenerationRateLimited,
                    RetryAfterSeconds: 30));
        }
    }

    /// <summary>Fails the first <paramref name="failures"/> transactions as SQL Server does for a deadlock victim.</summary>
    private sealed class DeadlockingLock(int failures) : ISchedulingRequestLock
    {
        private int _calls;

        public Task AcquireAsync(long travelerUserId, Guid idempotencyKey, CancellationToken cancellationToken) =>
            ++_calls <= failures
                ? Task.FromException(new SimulatedDeadlockException())
                : Task.CompletedTask;
    }

    internal sealed class Harness : IAsyncDisposable
    {
        public TestDbContext DbContext { get; } = TestDbContext.Create();

        public TripTestData.RecordingRouting Routing { get; } = new();

        public FakeDateTimeProvider Clock { get; } = new() { UtcNow = TripTestData.Now };

        public CountingLimiter Limiter { get; init; } = new();

        public ISchedulingRequestLock Lock { get; init; } = new NoOpLock();

        /// <summary>Set to have the AI ranking called, and to run something while it answers.</summary>
        public Action? OnRank { get; set; }

        public async Task<long[]> SeedAsync(int count)
        {
            var ids = new long[count];
            for (var index = 0; index < count; index++)
            {
                var poi = await TripTestData.SeedPoiAsync(
                    DbContext, $"Place {index}", latitude: 16.05m + (index * 0.001m));
                ids[index] = poi.Id;
            }

            return ids;
        }

        public CreateTripCommandHandler Handler() => new(
            DbContext,
            Clock,
            Lock,
            new TripPlanner(
                DbContext,
                Routing,
                new PoiRankingOrchestrator(
                    new PersonalBehaviorFeatureAggregator(DbContext),
                    new HookedRankingProvider(() => OnRank?.Invoke()),
                    new PersonalizationRankingOptions(),
                    OnRank is not null,
                    NullLogger<PoiRankingOrchestrator>.Instance)),
            generateRateLimiter: Limiter);

        public ValueTask DisposeAsync() => DbContext.DisposeAsync();
    }

    [Fact]
    public async Task Create_SavesTripAndOneRequestAndItineraryPerDay()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(12);

        var result = await harness.Handler().Handle(TripTestData.Command(3), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Days.Select(day => day.DayNo).Should().Equal(1, 2, 3);
        result.Value.Days.Select(day => day.Date).Should().Equal(
            TripTestData.StartDate, TripTestData.StartDate.AddDays(1), TripTestData.StartDate.AddDays(2));
        (await harness.DbContext.Trips.SingleAsync()).Status.Should().Be(TripStatus.Completed);
        var requests = await harness.DbContext.SchedulingRequests.ToListAsync();
        requests.Should().HaveCount(3).And.OnlyContain(request => request.TripId == result.Value.TripId);
        (await harness.DbContext.Itineraries.CountAsync()).Should().Be(3);
        (await harness.DbContext.ItineraryItems.ToListAsync())
            .Should().OnlyContain(item => item.FriendlyExplanation != null);
    }

    [Fact]
    public async Task Create_SameKeyAgain_ReturnsSameTrip_WithoutRoutingCalls()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(8);
        var command = TripTestData.Command();
        var first = await harness.Handler().Handle(command, CancellationToken.None);
        var calls = harness.Routing.PointCounts.Count;

        var second = await harness.Handler().Handle(command, CancellationToken.None);

        second.Value.TripId.Should().Be(first.Value.TripId);
        harness.Routing.PointCounts.Should().HaveCount(calls);
        harness.Limiter.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Create_SameKeyOtherBody_ReturnsPayloadMismatch()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(8);
        var command = TripTestData.Command();
        await harness.Handler().Handle(command, CancellationToken.None);

        var result = await harness.Handler().Handle(command with { Title = "Other" }, CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.IdempotencyKeyPayloadMismatch);
    }

    [Fact]
    public async Task Create_InfeasibleDay_LeavesOnlyFailedTrip_AndReplaysTheSameError()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(1);
        var command = TripTestData.Command();

        var first = await harness.Handler().Handle(command, CancellationToken.None);
        var second = await harness.Handler().Handle(command, CancellationToken.None);

        first.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        second.ErrorCode.Should().Be(first.ErrorCode);
        second.ErrorMessage.Should().Be(first.ErrorMessage);
        second.ErrorMetadata!["dayNo"].Should().Be(2);
        (await harness.DbContext.Trips.SingleAsync()).Status.Should().Be(TripStatus.Failed);
        (await harness.DbContext.SchedulingRequests.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Create_RoutingFailure_CanBeRetriedWithSameKey()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(8);
        var command = TripTestData.Command();
        harness.Routing.Failure = new RouteDurationProviderException(
            "test", RouteDurationProviderFailureKind.Unavailable, "down", new InvalidOperationException());

        var failed = await harness.Handler().Handle(command, CancellationToken.None);
        harness.Routing.Failure = null;
        var retried = await harness.Handler().Handle(command, CancellationToken.None);

        failed.ErrorCode.Should().Be(SchedulingErrorCodes.RoutingProviderUnavailable);
        retried.IsSuccess.Should().BeTrue(retried.ErrorMessage);
    }

    [Fact]
    public async Task Create_InfeasibleDay_GivesTheRateLimitSlotBack()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(1);

        var result = await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        harness.Limiter.Calls.Should().Be(1);
        harness.Limiter.Released.Should().Equal("permit-1");
    }

    [Fact]
    public async Task Create_LodgingThatIsNotALodging_GivesTheRateLimitSlotBack()
    {
        await using var harness = new Harness();
        var ids = await harness.SeedAsync(8);

        var result = await harness.Handler().Handle(
            TripTestData.Command() with { LodgingPoiId = ids[0] }, CancellationToken.None);

        result.ErrorCode.Should().Be(TripErrorCodes.LodgingUnavailable);
        harness.Limiter.Released.Should().Equal("permit-1");
    }

    [Fact]
    public async Task Create_Success_KeepsTheRateLimitSlot()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(12);

        var result = await harness.Handler().Handle(TripTestData.Command(3), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        harness.Limiter.Released.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_RoutingFailure_KeepsTheRateLimitSlot()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(8);
        harness.Routing.Failure = new RouteDurationProviderException(
            "test", RouteDurationProviderFailureKind.Unavailable, "down", new InvalidOperationException());

        var result = await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.RoutingProviderUnavailable);
        harness.Limiter.Released.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_LeaseLostDuringPlanning_KeepsTheRateLimitSlot()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(8);
        harness.Routing.OnCall = () => harness.Clock.UtcNow = harness.Clock.UtcNow.AddMinutes(5);

        var result = await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationTemporarilyUnavailable);
        harness.Limiter.Released.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_WhenGivingTheSlotBackFails_StillReturnsTheSameInfeasibleFailure()
    {
        await using var harness = new Harness { Limiter = new CountingLimiter(releaseThrows: true) };
        await harness.SeedAsync(1);

        var result = await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
    }

    [Fact]
    public async Task Create_ReplayOfAFailedTrip_NeitherTakesNorGivesASlot()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(1);
        var command = TripTestData.Command();

        await harness.Handler().Handle(command, CancellationToken.None);
        var replay = await harness.Handler().Handle(command, CancellationToken.None);

        replay.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        harness.Limiter.Calls.Should().Be(1);
        harness.Limiter.Released.Should().HaveCount(1);
    }

    [Fact]
    public async Task Create_InfeasibleTripFollowedAtOnceByAnother_IsNotAnsweredWithTheCooldown()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(1);
        var limiter = new TripMate.Infrastructure.Services.InMemoryGenerateRateLimiter(
            harness.Clock,
            new TripMate.Infrastructure.Services.SchedulingRateLimitOptions
            {
                Provider = TripMate.Infrastructure.Services.SchedulingRateLimitProvider.SingleInstance,
                MaxFreshGenerationsPerMinute = 3,
                CooldownSeconds = 15,
            });
        var handler = new CreateTripCommandHandler(
            harness.DbContext,
            harness.Clock,
            harness.Lock,
            new TripPlanner(
                harness.DbContext,
                harness.Routing,
                new PoiRankingOrchestrator(
                    new PersonalBehaviorFeatureAggregator(harness.DbContext),
                    new HookedRankingProvider(() => { }),
                    new PersonalizationRankingOptions(),
                    false,
                    NullLogger<PoiRankingOrchestrator>.Instance)),
            generateRateLimiter: limiter);

        var first = await handler.Handle(TripTestData.Command(), CancellationToken.None);
        var second = await handler.Handle(TripTestData.Command(), CancellationToken.None);

        first.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        second.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
    }

    [Fact]
    public async Task Create_RateLimited_LeavesNoRow()
    {
        await using var harness = new Harness { Limiter = new CountingLimiter(allowed: false) };
        await harness.SeedAsync(8);

        var result = await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationRateLimited);
        result.ErrorMessage.Should().Be("Bạn tạo lịch trình quá nhanh. Vui lòng chờ vài giây rồi thử lại.");
        (await harness.DbContext.Trips.CountAsync()).Should().Be(0);
        harness.Routing.PointCounts.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_LeaseLostDuringPlanning_DoesNotSave()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(8);
        harness.Routing.OnCall = () => harness.Clock.UtcNow = harness.Clock.UtcNow.AddMinutes(5);

        var result = await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationTemporarilyUnavailable);
        (await harness.DbContext.SchedulingRequests.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Create_SlowRankingAndRebalance_KeepsTheLease()
    {
        await using var harness = new Harness();
        var ids = await harness.SeedAsync(8);
        var command = TripTestData.Command() with { MandatoryPoiIds = ids.Take(2).ToArray() };
        harness.DbContext.TravelerProfiles.Add(
            TravelerProfile.Create(command.TravelerUserId, "[\"culture\"]", TripTestData.Now));
        await harness.DbContext.SaveChangesAsync();
        // The lease is 60 seconds: ranking and the rebalancing matrix each fit in it, but not together.
        void Spend() => harness.Clock.UtcNow = harness.Clock.UtcNow.AddSeconds(40);
        harness.OnRank = Spend;
        harness.Routing.OnCall = Spend;

        var result = await harness.Handler().Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    private sealed class HookedRankingProvider(Action hook) : IPoiRankingProvider
    {
        public Task<Result<PoiRankingResult>> RankAsync(
            PoiRankingRequest request,
            CancellationToken cancellationToken)
        {
            hook();
            return Task.FromResult(Result.Success(new PoiRankingResult(
                request.Candidates.Select(candidate => new PoiRankingItem(candidate.PoiId, 0.5m, null)).ToArray())));
        }
    }

    [Fact]
    public async Task Create_EndPlaceDeactivatedWhilePlanning_DoesNotSave()
    {
        await using var harness = new Harness();
        var ids = await harness.SeedAsync(8);
        var command = TripTestData.Command() with { EndPoiId = ids[7] };
        harness.Routing.OnCall = () =>
        {
            harness.DbContext.PointsOfInterest.Single(poi => poi.Id == ids[7]).TryDeactivate(TripTestData.Now);
            harness.DbContext.SaveChanges();
        };

        var result = await harness.Handler().Handle(command, CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationTemporarilyUnavailable);
        (await harness.DbContext.SchedulingRequests.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Create_PlanningRunsOutsideTransactions()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(8);
        var insideTransaction = new List<bool>();
        harness.Routing.OnCall = () => insideTransaction.Add(harness.DbContext.IsExecutingSerializableTransaction);

        await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);

        insideTransaction.Should().NotBeEmpty().And.OnlyContain(inside => !inside);
    }

    [Fact]
    public async Task Create_DeadlockedTransaction_IsRetried()
    {
        await using var harness = new Harness { Lock = new DeadlockingLock(1) };
        await harness.SeedAsync(8);

        var result = await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task Create_DeadlockThatPersists_ReportsContention()
    {
        await using var harness = new Harness { Lock = new DeadlockingLock(100) };
        await harness.SeedAsync(8);

        var result = await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationContended);
        result.ErrorMetadata!["retryAfterSeconds"].Should().Be(1);
    }

    [Fact]
    public void DayKey_IsStableAndDiffersByDay()
    {
        var key = Guid.NewGuid();

        CreateTripCommandHandler.DayKey(key, 1).Should().Be(CreateTripCommandHandler.DayKey(key, 1));
        CreateTripCommandHandler.DayKey(key, 1).Should().NotBe(CreateTripCommandHandler.DayKey(key, 2));
    }

    [Fact]
    public async Task Get_UnplacedIsMandatoryMinusVisitsOfAllDays()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(8);
        var closed = await TripTestData.SeedPoiAsync(harness.DbContext, "Closed", openDays: [6]);

        var result = await harness.Handler().Handle(
            TripTestData.Command() with { MandatoryPoiIds = [closed.Id] }, CancellationToken.None);

        result.Value.UnplacedPlaces.Should().Equal(new TripPlaceDto(closed.Id, "Closed"));
    }

    [Fact]
    public async Task Get_OtherTraveler_ReturnsAccessDenied_AndFailedTripIsNotFound()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(1);
        await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);
        var tripId = (await harness.DbContext.Trips.SingleAsync()).Id;
        var handler = new GetTripQueryHandler(harness.DbContext);

        var other = await handler.Handle(new GetTripQuery(tripId, 6), CancellationToken.None);
        var failed = await handler.Handle(new GetTripQuery(tripId, 5), CancellationToken.None);

        other.ErrorCode.Should().Be(TripErrorCodes.AccessDenied);
        failed.ErrorCode.Should().Be(TripErrorCodes.NotFound);
    }

    [Fact]
    public async Task Get_FinishedDay_ReportsCompleted_AndShowsTheNewestVersion()
    {
        await using var harness = new Harness();
        await harness.SeedAsync(8);
        var created = await harness.Handler().Handle(TripTestData.Command(), CancellationToken.None);
        var day = created.Value.Days[0];
        var item = await harness.DbContext.ItineraryItems.FirstAsync(row => row.ItineraryId == day.ItineraryId);
        var session = TripSession.Start(
            day.ItineraryId,
            day.ItineraryId,
            5,
            Guid.NewGuid(),
            TripTestData.Now,
            TripTestData.Now.AddHours(8),
            [TripSessionItem.Snapshot(
                item.Id, 1, 1, "Place", 16.05m, 108.2m, TripTestData.Now, TripTestData.Now.AddHours(1), false)]);
        harness.DbContext.TripSessions.Add(session);
        var entry = harness.DbContext.Entry(session);
        entry.Property(nameof(TripSession.EndedAtUtc)).CurrentValue = (DateTimeOffset?)TripTestData.Now;
        entry.Property(nameof(TripSession.CompletionReason)).CurrentValue = TripSession.RouteFinishedReason;
        await harness.DbContext.SaveChangesAsync();

        var result = await new GetTripQueryHandler(harness.DbContext)
            .Handle(new GetTripQuery(created.Value.TripId, 5), CancellationToken.None);

        result.Value.Days[0].Status.Should().Be(Itinerary.CompletedStatus);
        result.Value.Days[1].Status.Should().Be(Itinerary.DraftStatus);
    }
}