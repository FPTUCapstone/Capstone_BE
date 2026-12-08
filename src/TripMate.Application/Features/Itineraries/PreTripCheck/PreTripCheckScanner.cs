using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.PreTripCheck;

/// <summary>
/// TM-234 evening job (spec §4, P1, P7, P8). Inside 19:00–24:00 local, every eligible itinerary whose first visit is
/// tomorrow is evaluated once per chain and date; the check row, its InApp and Push notices and the push work are
/// saved together, so the unique (chain_key, local_date) index lets only one job instance send them.
/// </summary>
public sealed class PreTripCheckScanner(
    IApplicationDbContext dbContext,
    IPreTripCheckEvaluator evaluator,
    IDateTimeProvider clock,
    IOptions<PreTripCheckOptions> options,
    ILogger<PreTripCheckScanner> logger)
{
    private static readonly string[] SourceTypes = [Itinerary.CspGeneratedSourceType, Itinerary.ManualSourceType];

    /// <returns>The number of checks recorded by this scan.</returns>
    public async Task<int> ScanAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return 0;
        }

        var now = clock.UtcNow;
        var nowLocal = now.ToOffset(PreTripRiskRules.LocalOffset);
        if (TimeOnly.FromTimeSpan(nowLocal.TimeOfDay) < PreTripCheckOptions.WindowStartLocal)
        {
            return 0;
        }

        var tomorrowStartLocal = new DateTimeOffset(nowLocal.Date.AddDays(1), PreTripRiskRules.LocalOffset);
        var tomorrow = DateOnly.FromDateTime(tomorrowStartLocal.Date);
        // The next scan would fall on the trip day itself, so a missing forecast is recorded now (P8).
        var isLastScan = nowLocal + options.Value.ScanInterval >= tomorrowStartLocal;

        var candidates = await LoadCandidatesAsync(
            tomorrowStartLocal.ToUniversalTime(), tomorrowStartLocal.AddDays(1).ToUniversalTime(), tomorrow, cancellationToken);
        var recorded = 0;
        foreach (var candidate in candidates)
        {
            if (await CheckAsync(candidate, tomorrow, now, isLastScan, cancellationToken))
            {
                recorded++;
            }
        }

        if (candidates.Count > 0)
        {
            logger.LogInformation(
                "Pre-trip scan for {LocalDate}: {Candidates} candidates, {Recorded} recorded",
                tomorrow, candidates.Count, recorded);
        }

        return recorded;
    }

    private async Task<List<Candidate>> LoadCandidatesAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        DateOnly tomorrow,
        CancellationToken cancellationToken)
    {
        var rows = await dbContext.Itineraries
            .AsNoTracking()
            .Where(itinerary => itinerary.Status == Itinerary.ActiveStatus
                && SourceTypes.Contains(itinerary.SourceType)
                && dbContext.Users.Any(user => user.Id == itinerary.TravelerUserId && user.Status == AccountStatus.Active)
                // Current version of the chain: no later version shares the scheduling request.
                && (itinerary.SchedulingRequestId == null
                    || !dbContext.Itineraries.Any(other => other.SchedulingRequestId == itinerary.SchedulingRequestId
                        && (other.Version > itinerary.Version
                            || (other.Version == itinerary.Version && other.Id > itinerary.Id)))))
            .Select(itinerary => new
            {
                itinerary.Id,
                itinerary.TravelerUserId,
                itinerary.SchedulingRequestId,
                FirstArrival = itinerary.Items
                    .Where(item => item.Kind == ItineraryItemKind.Visit
                        && item.PlannedArrivalUtc != null
                        && item.PlannedDepartureUtc != null
                        && item.PointOfInterestId != null)
                    .Min(item => item.PlannedArrivalUtc),
            })
            .Where(row => row.FirstArrival >= fromUtc && row.FirstArrival < toUtc)
            .ToListAsync(cancellationToken);

        var checkedChains = (await dbContext.ItineraryPreTripChecks
                .AsNoTracking()
                .Where(check => check.LocalDate == tomorrow)
                .Select(check => check.ChainKey)
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        return rows
            .Select(row => new Candidate(
                row.Id,
                row.TravelerUserId,
                ItineraryPreTripCheck.ChainKeyFor(row.SchedulingRequestId, row.Id),
                row.FirstArrival!.Value))
            .Where(candidate => !checkedChains.Contains(candidate.ChainKey))
            .OrderBy(candidate => candidate.FirstArrivalUtc)
            .ThenBy(candidate => candidate.ItineraryId)
            .Take(PreTripCheckOptions.MaxItinerariesPerScan)
            .ToList();
    }

    private async Task<bool> CheckAsync(
        Candidate candidate,
        DateOnly tomorrow,
        DateTimeOffset now,
        bool isLastScan,
        CancellationToken cancellationToken)
    {
        PreTripCheckResult? result;
        try
        {
            result = await evaluator.EvaluateAsync(candidate.ItineraryId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
                "Pre-trip check of itinerary {ItineraryId} failed with {ExceptionType}",
                candidate.ItineraryId, exception.GetType().Name);
            return false;
        }

        if (result is null
            || (result.Outcome == PreTripCheckResult.WeatherUnavailableOutcome && !isLastScan))
        {
            return false;
        }

        var notifications = PreTripCheckNotifications.Create(candidate.TravelerUserId, result, now);
        foreach (var notification in notifications)
        {
            dbContext.Notifications.Add(notification);
            if (notification.Channel == NotificationChannel.Push)
            {
                dbContext.AlertDeliveryWork.Add(AlertDeliveryWork.Create(notification, now));
            }
        }

        dbContext.ItineraryPreTripChecks.Add(ItineraryPreTripCheck.Create(
            candidate.TravelerUserId,
            candidate.ChainKey,
            candidate.ItineraryId,
            tomorrow,
            result.Outcome,
            result.Stops.Count,
            now,
            notifications.FirstOrDefault(notification => notification.Channel == NotificationChannel.InApp)));
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (dbContext.IsPreTripCheckUniqueConflict(exception))
        {
            // Another job instance checked this chain first and sent the notice.
            dbContext.ClearTrackedEntities();
            return false;
        }
    }

    private sealed record Candidate(long ItineraryId, long TravelerUserId, string ChainKey, DateTimeOffset FirstArrivalUtc);
}