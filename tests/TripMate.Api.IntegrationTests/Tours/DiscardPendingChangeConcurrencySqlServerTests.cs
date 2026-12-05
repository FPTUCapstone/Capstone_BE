using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Discard;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Submit;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Tours;

/// <summary>
/// QA-P1-TM82-be-validations (spec §2, plan Task 2, TM-82 finding A-07): a Discard and a Submit
/// racing the same change set must never both report success. Before the fix,
/// DiscardPendingChangeCommandHandler ran its status check and delete with no transaction and no
/// concurrency token, so its DELETE (keyed only on the row's id) succeeded unconditionally
/// regardless of whether a concurrent Submit had already flipped the row to PendingReview —
/// verified empirically this session: the un-fixed handler made both requests report success in
/// 5/5 runs. Uses two independent DbContexts plus a SaveChangesAsync barrier (not request
/// ordering over HTTP, which both passes and fails trivially either way) so both handlers'
/// transactions genuinely contend for the same row.
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class DiscardPendingChangeConcurrencySqlServerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task DiscardRacingSubmit_ExactlyOneSucceeds_NeverBoth()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedDraftChangeSetAsync(database);

        // Forces both handlers' SaveChangesAsync to arrive at the same instant: each blocks on
        // the barrier until both have reached it, guaranteeing the two SERIALIZABLE transactions
        // actually contend for the same row's lock instead of one quietly finishing (and
        // committing) before the other even starts — which is what made the un-barriered version
        // of this test pass even against the pre-fix handler (no transaction means no contention
        // to lose).
        var barrier = new PendingChangeMutationBarrier(participants: 2);
        var submitRunTask = RunWithDeadlockRetryAsync(async () =>
        {
            await using var submitContext = database.CreateDbContext(barrier);
            var submitHandler = new SubmitPendingChangeCommandHandler(
                submitContext, new FixedCurrentUser(seed.OperatorUserId), new FixedClock(Now.AddMinutes(1)));
            return await submitHandler.Handle(
                new SubmitPendingChangeCommand(seed.TourId, seed.PendingChangeId), CancellationToken.None);
        });
        var discardRunTask = RunWithDeadlockRetryAsync(async () =>
        {
            await using var discardContext = database.CreateDbContext(barrier);
            var discardHandler = new DiscardPendingChangeCommandHandler(
                discardContext, new FixedCurrentUser(seed.OperatorUserId), new FixedClock(Now.AddMinutes(1)));
            return await discardHandler.Handle(
                new DiscardPendingChangeCommand(seed.TourId, seed.PendingChangeId), CancellationToken.None);
        });
        await Task.WhenAll(submitRunTask, discardRunTask);
        var submitResult = await submitRunTask;
        var discardResult = await discardRunTask;

        // Exactly one of the two may win — never both, and never neither. Discard winning (it
        // observed Draft and committed its delete before Submit's own transaction could proceed)
        // is a legitimate race outcome; so is Submit winning. What the fix rules out is the
        // defect's signature: BOTH reporting success, which is only possible if Discard deleted
        // the row out from under a Submit that believed it had already committed PendingReview.
        (submitResult.IsSuccess ^ discardResult.IsSuccess).Should().BeTrue(
            $"exactly one request must win the race, never both or neither " +
            $"(submit: {submitResult.IsSuccess}/{submitResult.ErrorCode}, discard: {discardResult.IsSuccess}/{discardResult.ErrorCode})");

        await using var verification = database.CreateDbContext();
        var persisted = await verification.TourPendingChangeSets.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == seed.PendingChangeId);
        if (discardResult.IsSuccess)
        {
            persisted.Should().BeNull("Discard winning the race before Submit ever ran is a valid outcome");
        }
        else
        {
            persisted.Should().NotBeNull(
                "once Submit has committed, the change set must survive — Discard must never delete a submitted row");
            persisted!.Status.Should().Be(TourPendingChangeStatus.PendingReview);
        }
    }

    private static async Task<TResult> RunWithDeadlockRetryAsync<TResult>(Func<Task<TResult>> attempt)
    {
        for (var retry = 1; ; retry++)
        {
            try
            {
                return await attempt();
            }
            catch (Exception exception) when (retry < 5 && IsDeadlock(exception))
            {
            }
        }
    }

    private static bool IsDeadlock(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is Microsoft.Data.SqlClient.SqlException sqlException && sqlException.Number == 1205)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Blocks each participant's SaveChangesAsync until every participant has arrived,
    /// then releases all of them together — reusable across a deadlock retry round, since the
    /// gate resets itself once everyone has passed through.</summary>
    private sealed class PendingChangeMutationBarrier(int participants) : SaveChangesInterceptor
    {
        private readonly object _gate = new();
        private TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            bool isPendingChangeSetMutation = eventData.Context?.ChangeTracker
                .Entries<TourPendingChangeSet>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted) == true;
            if (!isPendingChangeSetMutation)
            {
                return result;
            }

            TaskCompletionSource<bool> release;
            lock (_gate)
            {
                release = _release;
                if (++_arrivals == participants)
                {
                    release.TrySetResult(true);
                    _arrivals = 0;
                    _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }

            await release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            return result;
        }
    }

    private sealed class FixedCurrentUser(long userId) : ICurrentUserService
    {
        public long? UserId { get; } = userId;
        public string? Role { get; } = nameof(UserRole.TourOperator);
    }

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private sealed record SeedResult(long OperatorUserId, long TourId, long PendingChangeId);

    private static async Task<SeedResult> SeedDraftChangeSetAsync(SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var operatorUser = new User
        {
            Role = UserRole.TourOperator,
            Email = $"op-{suffix}@tripmate.test",
            FullName = "Operator",
            Status = AccountStatus.Active,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        };
        context.Users.Add(operatorUser);
        await context.SaveChangesAsync();

        context.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = operatorUser.Id,
            CompanyName = "SQL Tours",
            TaxCode = $"TX-{suffix}",
            BusinessLicenseNo = $"BL-{suffix}",
            ApprovalStatus = OperatorApprovalStatus.Approved,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        });

        var category = PoiCategory.Create("Heritage Site", null);
        context.PoiCategories.Add(category);
        var poi = PointOfInterest.Create(category, "Ancient Town", 15.88m, 108.33m, operatorUser.Id, Now);
        context.PointsOfInterest.Add(poi);

        var destination = (Destination)Activator.CreateInstance(typeof(Destination), nonPublic: true)!;
        typeof(Destination).GetProperty(nameof(Destination.Name))!.SetValue(destination, "Hoi An");
        context.Destinations.Add(destination);

        var policy = CancellationPolicyTemplate.Create("Standard Policy", null, Now,
            [CancellationPolicyTemplateRule.Create(30, 0), CancellationPolicyTemplateRule.Create(0, 100)]);
        context.CancellationPolicyTemplates.Add(policy);
        await context.SaveChangesAsync();

        var tour = Tour.CreateDraft(
            operatorUser.Id, categoryId: null, $"SQL Discard Race Tour {suffix}",
            "Tour used to test Discard-vs-Submit concurrency.", 1_500_000m, durationDays: 1,
            destinationIds: [destination.Id], destinationSummary: "Hoi An", policy,
            [TourItineraryItem.Create(1, 1, poi.Id, new TimeOnly(8, 0), 120, null)],
            [TourSchedule.Create(Now.Date.AddDays(10).AddHours(8), Now.Date.AddDays(10).AddHours(20),
                "Hoi An Gate", 10, Now, adultPrice: 1_500_000m)],
            Now);
        context.Tours.Add(tour);
        tour.SubmitForReview(Now);
        tour.Approve(operatorUser.Id, Now);
        await context.SaveChangesAsync();

        var changeSet = TourPendingChangeSet.CreateDraft(
            tour.Id, operatorUser.Id, 0, tour.Title, tour.Description!, tour.BasePrice, tour.DurationDays,
            tour.Inclusions, tour.Exclusions, tour.Highlights, tour.TravellerRequirements,
            tour.TimeZoneId ?? Tour.DefaultTimeZoneId, $"[{destination.Id}]", tour.DestinationSummary,
            policy.Id, $"[{{\"dayNo\":1,\"sequenceNo\":1,\"poiId\":{poi.Id},\"stayDurationMinutes\":60}}]",
            $"[{{\"startAtUtc\":\"{Now.AddDays(20):O}\",\"endAtUtc\":\"{Now.AddDays(20).AddHours(8):O}\",\"totalCapacity\":10}}]",
            Now);
        context.TourPendingChangeSets.Add(changeSet);
        await context.SaveChangesAsync();

        return new SeedResult(operatorUser.Id, tour.Id, changeSet.Id);
    }
}