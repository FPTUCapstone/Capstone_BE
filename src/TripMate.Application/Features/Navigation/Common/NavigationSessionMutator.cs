using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.RecommendationFeedback.Derived;
using TripMate.Application.Features.TripAlerts.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Navigation.Common;

/// <summary>
/// Shared pipeline for every navigation-session mutation. One transaction loads the session,
/// checks ownership and current itinerary access, applies lazy expiry and the action, and saves
/// behind the row-version fence. The access reads keep SERIALIZABLE locks until the commit, so a
/// concurrent membership revocation commits either before the check (the action is denied) or
/// after the mutation. A row-version conflict or a deadlock re-runs the whole attempt, the
/// authorization included, against fresh state.
/// </summary>
internal sealed class NavigationSessionMutator(
    IApplicationDbContext dbContext,
    IDateTimeProvider clock,
    ILogger? logger = null)
{
    private const int MaxAttempts = 3;

    public async Task<Result<NavigationSessionResponse>> ExecuteAsync(
        long sessionId,
        long travelerUserId,
        IItineraryAccessService? requiredItineraryAccess,
        Func<TripSession, DateTimeOffset, TripSessionProgressOutcome> mutate,
        Action<string> recordOutcome,
        CancellationToken cancellationToken,
        NavigationBehaviorSignal? behaviorSignal = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var outcome = await dbContext.ExecuteInTransactionAsync(
                    async transactionCancellationToken =>
                    {
                        var result = await MutateAsync(sessionId, travelerUserId,
                            requiredItineraryAccess, mutate, behaviorSignal, transactionCancellationToken);
                        return result.Result.IsSuccess
                            ? result with
                            {
                                Result = Result.Success(await ActiveRouteNavigationProjection.EnrichAsync(
                                dbContext, result.Result.Value, transactionCancellationToken))
                            }
                            : result;
                    },
                    cancellationToken);
                if (outcome.Expired)
                {
                    NavigationSessionMetrics.RecordExpiration(NavigationSessionMetrics.AcceptedOutcome);
                }

                recordOutcome(outcome.MetricOutcome);
                return outcome.Result;
            }
            catch (Exception exception) when (attempt < MaxAttempts
                && (exception is DbUpdateConcurrencyException || dbContext.IsDeadlock(exception)))
            {
                dbContext.ClearTrackedEntities();
            }
        }
    }

    private async Task<MutationOutcome> MutateAsync(
        long sessionId,
        long travelerUserId,
        IItineraryAccessService? requiredItineraryAccess,
        Func<TripSession, DateTimeOffset, TripSessionProgressOutcome> mutate,
        NavigationBehaviorSignal? behaviorSignal,
        CancellationToken cancellationToken)
    {
        // Split: three collections in one query would multiply into a cartesian product.
        var session = await dbContext.TripSessions
            .AsSplitQuery()
            .Include(candidate => candidate.Itinerary)
            .ThenInclude(itinerary => itinerary.SchedulingRequest)
            .Include(candidate => candidate.Itinerary)
            .ThenInclude(itinerary => itinerary.Items)
            .Include(candidate => candidate.Items)
            .Include(candidate => candidate.StateHistory)
            .SingleOrDefaultAsync(candidate => candidate.Id == sessionId, cancellationToken);
        if (session is null)
        {
            return new MutationOutcome(NotFound(), NavigationSessionMetrics.RejectedOutcome, Expired: false);
        }

        if (session.TravelerUserId != travelerUserId)
        {
            return new MutationOutcome(AccessDenied(), NavigationSessionMetrics.RejectedOutcome, Expired: false);
        }

        if (requiredItineraryAccess is not null)
        {
            var access = await dbContext.ExecuteWithSerializableReadsAsync(
                readCancellationToken => requiredItineraryAccess.ResolveCurrentAsync(
                    session.RequestedItineraryId,
                    travelerUserId,
                    trackCurrent: false,
                    readCancellationToken),
                cancellationToken);
            if (access.IsFailure)
            {
                return new MutationOutcome(AccessDenied(), NavigationSessionMetrics.RejectedOutcome, Expired: false);
            }
        }

        var now = clock.UtcNow;
        var expired = session.ExpireIfDue(now);
        var progress = mutate(session, now);
        if (expired || progress == TripSessionProgressOutcome.Applied)
        {
            await ResolveProgressAndEndedSessionIncidentsAsync(session, now, cancellationToken);
            dbContext.MarkTripSessionProgressForConcurrencyCheck(session);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        // UC-10 item 6: only a real transition is a signal; a replay or a rejected action records nothing.
        if (progress == TripSessionProgressOutcome.Applied && behaviorSignal is { } signal)
        {
            await new DerivedBehaviorSignalRecorder(dbContext, logger).RecordNavigationAsync(
                session,
                signal.ItineraryItemId,
                signal.EventType,
                now,
                cancellationToken);
        }

        return progress switch
        {
            TripSessionProgressOutcome.Applied => Success(session, NavigationSessionMetrics.AcceptedOutcome, expired),
            TripSessionProgressOutcome.Replayed => Success(session, NavigationSessionMetrics.ReplayedOutcome, expired),
            TripSessionProgressOutcome.NotInSnapshot => Failure(
                NavigationErrorCodes.ItemNotNavigable,
                "The item is not part of the navigation snapshot.",
                expired),
            TripSessionProgressOutcome.AlreadyReached => Failure(
                NavigationErrorCodes.ItemAlreadyReached,
                "A reached navigation item cannot be skipped.",
                expired),
            TripSessionProgressOutcome.SessionCompleted => Failure(
                NavigationErrorCodes.SessionCompleted,
                "The navigation session is already completed.",
                expired),
            TripSessionProgressOutcome.SessionInterrupted => Failure(
                NavigationErrorCodes.SessionInterrupted,
                "The navigation session was interrupted because the departure was stopped.",
                expired),
            _ => throw new InvalidOperationException($"Unsupported navigation progress outcome '{progress}'."),
        };
    }

    private async Task ResolveProgressAndEndedSessionIncidentsAsync(
        TripSession session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var openIncidents = await dbContext.Incidents
            .Where(incident => incident.SessionId == session.Id
                && incident.ResolvedAtUtc == null
                && incident.SourceKey != null)
            .ToArrayAsync(cancellationToken);
        if (openIncidents.Length == 0)
        {
            return;
        }

        var sessionEnded = session.EndedAtUtc.HasValue
            || session.FsmState == TripSession.CompletedState
            || session.ExpiresAtUtc <= now;
        foreach (var incident in openIncidents)
        {
            var isOverstay = incident.SourceKey!.StartsWith(
                TripAlertResponse.OverstaySourcePrefix,
                StringComparison.Ordinal);
            bool progressResolved;
            if (isOverstay)
            {
                progressResolved = session.FsmState != TripSession.ExploringState
                    || session.ExploringItemId != incident.AffectedItineraryItemId;
            }
            else
            {
                var item = incident.AffectedItineraryItemId.HasValue
                    ? session.Items.SingleOrDefault(candidate =>
                        candidate.ItineraryItemId == incident.AffectedItineraryItemId.Value)
                    : null;
                var reached = item?.ReachedAtUtc.HasValue == true;
                var skipped = item?.SkippedAtUtc.HasValue == true
                    && (incident.IncidentType != Incident.RouteDeviationType
                        || item.SkippedAtUtc >= incident.DetectedAtUtc);
                progressResolved = reached || skipped;
            }

            if (sessionEnded || progressResolved)
            {
                incident.Resolve(now);
            }
        }
    }

    private static MutationOutcome Success(TripSession session, string metricOutcome, bool expired) =>
        new(
            Result.Success(NavigationSessionResponse.From(session, session.Itinerary)),
            metricOutcome,
            expired);

    private static MutationOutcome Failure(string errorCode, string message, bool expired) =>
        new(
            Result.Failure<NavigationSessionResponse>(errorCode, message),
            NavigationSessionMetrics.RejectedOutcome,
            expired);

    private static Result<NavigationSessionResponse> NotFound() =>
        Result.Failure<NavigationSessionResponse>(
            NavigationErrorCodes.SessionNotFound,
            "The navigation session was not found.");

    private static Result<NavigationSessionResponse> AccessDenied() =>
        Result.Failure<NavigationSessionResponse>(
            NavigationErrorCodes.AccessDenied,
            "You do not have access to this navigation session.");

    private sealed record MutationOutcome(
        Result<NavigationSessionResponse> Result,
        string MetricOutcome,
        bool Expired);
}

/// <summary>The behavior signal a navigation mutation stands for once it is applied (reach = Like, skip = Skip).</summary>
internal sealed record NavigationBehaviorSignal(long ItineraryItemId, RecommendationEventType EventType);