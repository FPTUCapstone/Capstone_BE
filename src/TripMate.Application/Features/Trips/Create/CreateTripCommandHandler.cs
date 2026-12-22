using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.RecommendationFeedback.Derived;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Explanation;
using TripMate.Application.Features.Trips.Common;
using TripMate.Application.Features.Trips.Get;
using TripMate.Application.Features.Trips.Planning;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Trips.Create;

/// <summary>
/// Creates a trip in the three phases of spec 5.2 step 6: reserve the idempotency key, plan outside any
/// transaction while keeping the lease, then save every day in one transaction or nothing at all.
/// </summary>
public sealed class CreateTripCommandHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider clock,
    ISchedulingRequestLock requestLock,
    TripPlanner planner,
    ItineraryExplanationExecutionOptions? explanationOptions = null,
    IGenerateRateLimiter? generateRateLimiter = null,
    SchedulingReservationOptions? reservationOptions = null,
    IItineraryExplanationQueue? explanationQueue = null,
    ILogger<CreateTripCommandHandler>? logger = null)
    : IRequestHandler<CreateTripCommand, Result<TripResponse>>
{
    private readonly SchedulingReservationOptions _reservationOptions =
        reservationOptions ?? new SchedulingReservationOptions();

    private enum ReservationKind
    {
        Owned,
        Finished,
        Busy,
        Mismatch,
    }

    private sealed record Reservation(ReservationKind Kind, long TripId = 0, bool CreatedNew = false);

    private sealed record SavedDay(long ItineraryId, ItineraryExplanationJob? Job);

    /// <summary>The operation key of one day of a trip; stable, so a retry cannot create a second request.</summary>
    internal static Guid DayKey(Guid tripKey, int dayNo) =>
        new(SHA256.HashData([.. tripKey.ToByteArray(), (byte)dayNo]).AsSpan(0, 16));

    public async Task<Result<TripResponse>> Handle(
        CreateTripCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            return await HandleCoreAsync(command, cancellationToken);
        }
        catch (Exception exception) when (dbContext.IsDeadlock(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            dbContext.ClearTrackedEntities();
            logger?.LogWarning(exception, "Trip generation DB contention exhausted its bounded recovery.");
            return Result.Failure<TripResponse>(
                SchedulingErrorCodes.GenerationContended,
                "Itinerary generation is busy. Please retry with the same Idempotency-Key.",
                new Dictionary<string, object?> { ["retryAfterSeconds"] = 1 });
        }
    }

    private async Task<Result<TripResponse>> HandleCoreAsync(
        CreateTripCommand command,
        CancellationToken cancellationToken)
    {
        // The trip row references the lodging, so a place that does not exist is refused before anything is written.
        if (command.LodgingPoiId is { } lodgingId
            && !await dbContext.PointsOfInterest.AnyAsync(poi => poi.Id == lodgingId, cancellationToken))
        {
            return Result.Failure<TripResponse>(
                TripErrorCodes.LodgingUnavailable,
                "The selected lodging is unavailable.");
        }

        var requestHash = ComputeRequestHash(command);
        var ownerId = Guid.NewGuid();
        Reservation reservation;
        while (true)
        {
            reservation = await ReserveAsync(command, requestHash, ownerId, cancellationToken);
            dbContext.ClearTrackedEntities();
            if (reservation.Kind == ReservationKind.Mismatch)
            {
                return Result.Failure<TripResponse>(
                    SchedulingErrorCodes.IdempotencyKeyPayloadMismatch,
                    "The Idempotency-Key was already used with different request data.");
            }

            if (reservation.Kind == ReservationKind.Finished)
            {
                return await ReplayAsync(command, reservation.TripId, cancellationToken);
            }

            if (reservation.Kind == ReservationKind.Owned)
            {
                break;
            }

            await Task.Delay(_reservationOptions.PollInterval, cancellationToken);
        }

        string? permitToken = null;
        if (generateRateLimiter is not null)
        {
            var (denied, permit) = await CheckRateLimitAsync(command, reservation, ownerId, cancellationToken);
            if (denied is not null)
            {
                return denied;
            }

            permitToken = permit;
        }

        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            var planned = await planner.PlanAsync(
                command,
                token => RenewLeaseAsync(command, reservation.TripId, ownerId, token),
                cancellationToken);
            dbContext.ClearTrackedEntities();
            if (planned.IsFailure)
            {
                await EndFailedPlanningAsync(command, reservation.TripId, ownerId, planned);

                // A final 422 is not a generation: the slot goes back so that fixing the request and sending it
                // again is not answered with a cooldown (QA 2026-12-21, QA-05).
                if (IsFinalPlanningFailure(planned.ErrorCode))
                {
                    await TryGiveRateLimitSlotBackAsync(command.TravelerUserId, permitToken);
                }

                return Result.Failure<TripResponse>(
                    planned.ErrorCode!,
                    planned.ErrorMessage!,
                    planned.ErrorMetadata);
            }

            var planMilliseconds = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            var saveStartedAt = Stopwatch.GetTimestamp();
            var saved = await SaveAsync(command, reservation.TripId, ownerId, planned.Value, cancellationToken);
            dbContext.ClearTrackedEntities();
            if (saved.IsFailure)
            {
                await TryAbandonAsync(command, reservation.TripId, ownerId);
                return Result.Failure<TripResponse>(saved.ErrorCode!, saved.ErrorMessage!);
            }

            logger?.LogInformation(
                "Trip generation: days={Days} rankingMs={RankingMs} planMs={PlanMs} saveMs={SaveMs} totalMs={TotalMs}",
                command.Days.Count,
                planned.Value.RankingMilliseconds,
                planMilliseconds,
                (long)Stopwatch.GetElapsedTime(saveStartedAt).TotalMilliseconds,
                (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);

            // Only after the commit: a rolled-back itinerary must not wait for an explanation.
            foreach (var day in saved.Value)
            {
                if (day.Job is not null)
                {
                    explanationQueue?.TryEnqueue(day.Job);
                }
            }

            return await GetTripQueryHandler.ReadAsync(
                dbContext, reservation.TripId, command.TravelerUserId, cancellationToken);
        }
        catch (RouteDurationProviderException exception)
        {
            await TryAbandonAsync(command, reservation.TripId, ownerId);
            logger?.LogWarning(
                exception,
                "Route duration provider failure while planning a trip. Category={Category}.",
                exception.FailureKind);
            cancellationToken.ThrowIfCancellationRequested();
            return Result.Failure<TripResponse>(
                SchedulingErrorCodes.RoutingProviderUnavailable,
                Scheduling.Create.CreateSchedulingRequestCommandHandler.RoutingUnavailableMessage);
        }
        catch (Exception)
        {
            await TryAbandonAsync(command, reservation.TripId, ownerId);
            throw;
        }
    }

    private async Task<T> InTransactionAsync<T>(
        CreateTripCommand command,
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        // Retry only the database phase, as for a single-day request: planning stays outside this callback.
        const int maximumAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await dbContext.ExecuteInSerializableTransactionAsync(
                    async token =>
                    {
                        await requestLock.AcquireAsync(command.TravelerUserId, command.IdempotencyKey, token);
                        return await operation(token);
                    },
                    cancellationToken);
            }
            catch (Exception exception) when (attempt < maximumAttempts && dbContext.IsDeadlock(exception))
            {
                // The SQL transaction is rolled back before the tracked entities are dropped.
                dbContext.ClearTrackedEntities();
                logger?.LogWarning(exception, "Retrying a trip DB phase after deadlock. Attempt={Attempt}.", attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), cancellationToken);
            }
        }
    }

    private Task<Trip?> FindTripAsync(long tripId, CancellationToken cancellationToken) =>
        dbContext.Trips.SingleOrDefaultAsync(trip => trip.Id == tripId, cancellationToken);

    private bool Owns(Trip trip, Guid ownerId, DateTimeOffset now) =>
        trip.Status == TripStatus.Processing
        && trip.GenerationOwnerId == ownerId
        && trip.GenerationLeaseExpiresAtUtc > now;

    private Task<Reservation> ReserveAsync(
        CreateTripCommand command,
        string requestHash,
        Guid ownerId,
        CancellationToken cancellationToken) =>
        InTransactionAsync(command, async token =>
        {
            var trip = await dbContext.Trips.SingleOrDefaultAsync(
                item => item.TravelerUserId == command.TravelerUserId
                    && item.IdempotencyKey == command.IdempotencyKey,
                token);
            if (trip is not null && !string.Equals(trip.RequestHash, requestHash, StringComparison.Ordinal))
            {
                return new Reservation(ReservationKind.Mismatch);
            }

            if (trip?.Status is TripStatus.Completed or TripStatus.Failed)
            {
                return new Reservation(ReservationKind.Finished, trip.Id);
            }

            var now = clock.UtcNow;
            var lease = now.Add(_reservationOptions.LeaseDuration);
            var createdNew = trip is null;
            if (trip is null)
            {
                trip = Trip.Reserve(
                    command.TravelerUserId,
                    command.IdempotencyKey,
                    requestHash,
                    command.Title,
                    command.StartDate,
                    command.Days.Count,
                    command.TimeZoneId.Trim(),
                    command.LodgingPoiId,
                    command.BudgetVnd,
                    (command.MandatoryPoiIds ?? []).Distinct().ToArray(),
                    ownerId,
                    lease,
                    now);
                dbContext.Trips.Add(trip);
            }
            else if (trip.GenerationLeaseExpiresAtUtc > now)
            {
                return new Reservation(ReservationKind.Busy, trip.Id);
            }
            else
            {
                trip.Claim(ownerId, lease, now);
            }

            await dbContext.SaveChangesAsync(token);
            return new Reservation(ReservationKind.Owned, trip.Id, createdNew);
        }, cancellationToken);

    private async Task<Result<TripResponse>> ReplayAsync(
        CreateTripCommand command,
        long tripId,
        CancellationToken cancellationToken)
    {
        var trip = await dbContext.Trips.AsNoTracking().SingleAsync(item => item.Id == tripId, cancellationToken);
        if (trip.Status != TripStatus.Failed)
        {
            return await GetTripQueryHandler.ReadAsync(
                dbContext, tripId, command.TravelerUserId, cancellationToken);
        }

        return Result.Failure<TripResponse>(
            trip.FailureCode!,
            trip.FailureMessage!,
            DayMetadata(trip.FailureMessage!));
    }

    /// <summary>
    /// A day failure is stored as "Ngày n: ..." ("Day n: ..." before 2026-12-18); its number goes back into the metadata.
    /// </summary>
    private static Dictionary<string, object?>? DayMetadata(string message)
    {
        var colon = message.IndexOf(':', StringComparison.Ordinal);
        var space = message.IndexOf(' ', StringComparison.Ordinal);
        return (message.StartsWith("Ngày ", StringComparison.Ordinal) || message.StartsWith("Day ", StringComparison.Ordinal))
            && colon > space
            && int.TryParse(message.AsSpan(space + 1, colon - space - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var day)
                ? new Dictionary<string, object?> { ["dayNo"] = day }
                : null;
    }

    private async Task<(Result<TripResponse>? Denied, string? PermitToken)> CheckRateLimitAsync(
        CreateTripCommand command,
        Reservation reservation,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        GenerateRateLimitDecision decision;
        try
        {
            decision = await generateRateLimiter!.TryAcquireAsync(command.TravelerUserId, cancellationToken);
        }
        catch (Exception)
        {
            await TryAbandonAsync(command, reservation.TripId, ownerId);
            throw;
        }

        if (decision.Allowed)
        {
            return (null, decision.PermitToken);
        }

        // A reservation made only for this refused call leaves nothing behind.
        await InTransactionAsync(command, async token =>
        {
            var trip = await FindTripAsync(reservation.TripId, token);
            var now = clock.UtcNow;
            if (trip is not null && Owns(trip, ownerId, now))
            {
                if (reservation.CreatedNew)
                {
                    dbContext.Trips.Remove(trip);
                }
                else
                {
                    trip.Abandon(ownerId, now);
                }

                await dbContext.SaveChangesAsync(token);
            }

            return true;
        }, CancellationToken.None);
        dbContext.ClearTrackedEntities();

        return (decision.ErrorCode == SchedulingErrorCodes.GenerationRateLimiterUnavailable
            ? Result.Failure<TripResponse>(
                SchedulingErrorCodes.GenerationRateLimiterUnavailable,
                "Itinerary generation is temporarily unavailable. Please try again.")
            : Result.Failure<TripResponse>(
                decision.ErrorCode!,
                SchedulingMessages.GenerationRateLimited,
                new Dictionary<string, object?> { ["retryAfterSeconds"] = decision.RetryAfterSeconds }), null);
    }

    /// <summary>The answers that end the trip as Failed (a 422): anything else is abandoned and may be retried.</summary>
    private static bool IsFinalPlanningFailure(string? errorCode) =>
        errorCode is SchedulingErrorCodes.ConstraintsInfeasible or TripErrorCodes.LodgingUnavailable;

    private async Task TryGiveRateLimitSlotBackAsync(long travelerUserId, string? permitToken)
    {
        if (generateRateLimiter is null || string.IsNullOrEmpty(permitToken))
        {
            return;
        }

        try
        {
            await generateRateLimiter.ReleaseAsync(travelerUserId, permitToken, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Never changes the answer the traveler gets: the slot then simply expires with its window.
            logger?.LogWarning(ex, "Could not give the generation rate-limit slot back.");
        }
    }

    private async Task<bool> RenewLeaseAsync(
        CreateTripCommand command,
        long tripId,
        Guid ownerId,
        CancellationToken cancellationToken) =>
        await InTransactionAsync(command, async token =>
        {
            var trip = await FindTripAsync(tripId, token);
            var now = clock.UtcNow;
            if (trip is null || !Owns(trip, ownerId, now))
            {
                return false;
            }

            trip.RenewLease(ownerId, now.Add(_reservationOptions.LeaseDuration), now);
            await dbContext.SaveChangesAsync(token);
            return true;
        }, cancellationToken);

    private async Task EndFailedPlanningAsync(
        CreateTripCommand command,
        long tripId,
        Guid ownerId,
        Result planned)
    {
        // A timeout or a lost lease is not an answer: the same key generates again. Anything else is final.
        if (!IsFinalPlanningFailure(planned.ErrorCode))
        {
            await TryAbandonAsync(command, tripId, ownerId);
            return;
        }

        await InTransactionAsync(command, async token =>
        {
            var trip = await FindTripAsync(tripId, token);
            var now = clock.UtcNow;
            if (trip is not null && Owns(trip, ownerId, now))
            {
                var message = planned.ErrorMessage!;
                trip.Fail(
                    ownerId,
                    planned.ErrorCode!,
                    message.Length > Trip.FailureMessageMaxLength ? message[..Trip.FailureMessageMaxLength] : message,
                    now);
                await dbContext.SaveChangesAsync(token);
            }

            return true;
        }, CancellationToken.None);
        dbContext.ClearTrackedEntities();
    }

    /// <summary>Lets a retry with the same key start over. Never replaces the error that brought us here.</summary>
    private async Task TryAbandonAsync(CreateTripCommand command, long tripId, Guid ownerId)
    {
        try
        {
            dbContext.ClearTrackedEntities();
            await InTransactionAsync(command, async token =>
            {
                var trip = await FindTripAsync(tripId, token);
                var now = clock.UtcNow;
                if (trip is not null && Owns(trip, ownerId, now))
                {
                    trip.Abandon(ownerId, now);
                    await dbContext.SaveChangesAsync(token);
                }

                return true;
            }, CancellationToken.None);
            dbContext.ClearTrackedEntities();
        }
        catch (Exception exception)
        {
            logger?.LogWarning(exception, "Releasing a trip reservation failed; it expires with its lease.");
        }
    }

    private Task<Result<IReadOnlyList<SavedDay>>> SaveAsync(
        CreateTripCommand command,
        long tripId,
        Guid ownerId,
        TripPlan plan,
        CancellationToken cancellationToken) =>
        InTransactionAsync(command, async token =>
        {
            var trip = await FindTripAsync(tripId, token);
            var now = clock.UtcNow;
            if (trip is null || !Owns(trip, ownerId, now))
            {
                return Temporary("The trip is being generated by another request. Please try again.");
            }

            var usedIds = plan.Days
                .SelectMany(day => day.Plan.Items)
                .Where(item => item.PointOfInterestId.HasValue)
                .Select(item => item.PointOfInterestId!.Value)
                .Concat(trip.LodgingPoiId is { } lodgingId ? [lodgingId] : Array.Empty<long>())
                .Concat(command.EndPoiId is { } endPoiId ? [endPoiId] : Array.Empty<long>())
                .Distinct()
                .ToArray();
            var activeCount = await dbContext.PointsOfInterest.CountAsync(
                poi => usedIds.Contains(poi.Id) && poi.Status == PointOfInterestStatus.Active,
                token);
            if (activeCount != usedIds.Length)
            {
                return Temporary("Planning data changed while the trip was generated. Please try again.");
            }

            var recordExplanations = explanationOptions is { Enabled: true, BackgroundEnabled: true };
            var saved = new List<(SchedulingRequest Request, Itinerary Itinerary, ItineraryExplanationInput Input)>();
            foreach (var day in plan.Days)
            {
                var frame = day.Frame;
                var request = SchedulingRequest.Create(
                    command.TravelerUserId,
                    DayKey(command.IdempotencyKey, frame.DayNo),
                    Hash($"{trip.RequestHash}:{frame.DayNo.ToString(CultureInfo.InvariantCulture)}"),
                    frame.StartAtUtc,
                    trip.TimeZoneId,
                    frame.Start.Latitude,
                    frame.Start.Longitude,
                    Math.Round(command.ExplorationLatitude, 6, MidpointRounding.AwayFromZero),
                    Math.Round(command.ExplorationLongitude, 6, MidpointRounding.AwayFromZero),
                    frame.StoredEndPoiId,
                    frame.StoredReturnToStart,
                    frame.AvailableMinutes,
                    command.TransportMode,
                    command.SearchRadiusKm,
                    day.BudgetVnd,
                    JsonSerializer.Serialize(day.ChosenIds),
                    command.RestPreference,
                    now,
                    frame.StartName,
                    command.AllowShorterVisits,
                    command.LunchBreak);
                request.AssignToTripDay(trip, frame.DayNo);
                request.ClaimGeneration(ownerId, now.Add(_reservationOptions.LeaseDuration), now);
                var local = TimeZoneInfo.ConvertTime(
                    frame.StartAtUtc,
                    TimeZoneInfo.FindSystemTimeZoneById(trip.TimeZoneId));
                var itinerary = Itinerary.CreateCspGenerated(
                    request,
                    string.Create(CultureInfo.InvariantCulture, $"Generated itinerary - {local:dd MMM yyyy}"),
                    frame.StartAtUtc,
                    day.Plan.EndAtUtc);
                itinerary.RecordBoundaryLegs(day.Plan);
                day.Plan.Provenance?.ApplyTo(itinerary);
                var input = ItineraryExplanationInput.Create(
                    day.Plan,
                    plan.PoiMetadata,
                    plan.PreferenceTokens,
                    frame.StartAtUtc,
                    trip.TimeZoneId);
                var templates = input.Items.ToDictionary(item => item.SequenceNo, ItineraryExplanationFallback.Resolve);
                foreach (var item in day.Plan.Items)
                {
                    var entity = GeneratedItineraryItemMapper.ToEntity(item, item.IsMandatory);
                    if (templates.TryGetValue(item.SequenceNo, out var template))
                    {
                        entity.AttachFriendlyExplanation(template);
                    }

                    itinerary.AddItem(entity);
                }

                request.CompleteGeneration(ownerId, now);
                dbContext.SchedulingRequests.Add(request);
                dbContext.Itineraries.Add(itinerary);
                saved.Add((request, itinerary, input));
            }

            trip.Complete(ownerId, now);
            await dbContext.SaveChangesAsync(token);

            var signals = new DerivedBehaviorSignalRecorder(dbContext, logger);
            for (var index = 0; index < saved.Count; index++)
            {
                await signals.RecordMandatoryAsync(
                    command.TravelerUserId,
                    saved[index].Request.Id,
                    plan.Days[index].ChosenIds,
                    now,
                    token);
            }

            IReadOnlyList<SavedDay> result = saved
                .Select(day => new SavedDay(
                    day.Itinerary.Id,
                    recordExplanations
                        ? new ItineraryExplanationJob(
                            day.Itinerary.Id,
                            day.Input,
                            day.Itinerary.Items
                                .Where(item => item.FriendlyExplanation is not null)
                                .OrderBy(item => item.SequenceNo)
                                .Select(item => new ItineraryExplanationJobItem(
                                    item.Id,
                                    item.SequenceNo,
                                    item.FriendlyExplanation!))
                                .ToArray())
                        : null))
                .ToArray();
            return Result.Success(result);
        }, cancellationToken);

    private static Result<IReadOnlyList<SavedDay>> Temporary(string message) =>
        Result.Failure<IReadOnlyList<SavedDay>>(SchedulingErrorCodes.GenerationTemporarilyUnavailable, message);

    private static string ComputeRequestHash(CreateTripCommand command) =>
        Hash(JsonSerializer.Serialize(command with
        {
            IdempotencyKey = Guid.Empty,
            Title = string.IsNullOrWhiteSpace(command.Title) ? null : command.Title.Trim(),
            TimeZoneId = command.TimeZoneId.Trim(),
            StartLocationName = string.IsNullOrWhiteSpace(command.StartLocationName)
                ? null
                : command.StartLocationName.Trim(),
            MandatoryPoiIds = (command.MandatoryPoiIds ?? []).Distinct().Order().ToArray(),
        }));

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}