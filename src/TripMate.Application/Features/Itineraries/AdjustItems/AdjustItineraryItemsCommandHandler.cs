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
using TripMate.Application.Features.Trips.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.AdjustItems;

public sealed class AdjustItineraryItemsCommandHandler(
    IApplicationDbContext dbContext,
    IItineraryAccessService accessService,
    IItineraryVersionService versionService,
    IItineraryMutationLock itineraryMutationLock,
    IDateTimeProvider dateTimeProvider,
    ILogger<AdjustItineraryItemsCommandHandler>? logger = null)
    : IRequestHandler<AdjustItineraryItemsCommand, Result<ItineraryDetailResponse>>
{
    public async Task<Result<ItineraryDetailResponse>> Handle(
        AdjustItineraryItemsCommand command,
        CancellationToken cancellationToken)
    {
        var lockResource = await ItineraryMutationLockResource.ResolveAsync(
            dbContext,
            command.ItineraryId,
            cancellationToken);
        if (lockResource.IsFailure)
        {
            return Result.Failure<ItineraryDetailResponse>(
                lockResource.ErrorCode!,
                lockResource.ErrorMessage!);
        }

        return await dbContext.ExecuteInSerializableTransactionAsync(
            async transactionCancellationToken =>
            {
                await itineraryMutationLock.AcquireForAsync(
                    lockResource.Value,
                    transactionCancellationToken);

                var accessResult = await accessService.ResolveCurrentAsync(
                    command.ItineraryId,
                    command.TravelerUserId,
                    trackCurrent: true,
                    transactionCancellationToken);
                if (accessResult.IsFailure)
                {
                    return Failure(accessResult);
                }

                var access = accessResult.Value;
                if (!access.CanManage)
                {
                    return Result.Failure<ItineraryDetailResponse>(
                        ItineraryErrorCodes.OwnerPermissionRequired,
                        "Only the itinerary owner can adjust it.");
                }

                if (await ItineraryNavigationLock.IsInProgressAsync(
                        dbContext,
                        access.SchedulingRequestId,
                        dateTimeProvider.UtcNow,
                        transactionCancellationToken))
                {
                    return Result.Failure<ItineraryDetailResponse>(
                        ItineraryErrorCodes.NavigationInProgress,
                        ItineraryNavigationLock.Message);
                }

                // IsInProgressAsync above only catches an itinerary currently being navigated — a
                // trip that already finished (persisted Completed/Cancelled or a RouteFinished
                // TripSession, since itineraries stay Active after a route finishes) must still be
                // immutable (TM-58 finding P1-TM58-1).
                if (access.CurrentItinerary.Status is Itinerary.CompletedStatus or Itinerary.CancelledStatus
                    || await ItineraryNavigationLock.IsRouteFinishedAsync(
                        dbContext,
                        access.SchedulingRequestId,
                        transactionCancellationToken))
                {
                    return Result.Failure<ItineraryDetailResponse>(
                        ItineraryErrorCodes.InvalidState,
                        "This itinerary has already finished and can no longer be adjusted.");
                }

                var requestHash = ComputeHash(command.ItineraryId, command.EffectiveStops, command.RequireCurrentVersion);
                var operation = await dbContext.ItineraryVersionOperations
                    .SingleOrDefaultAsync(item =>
                        item.TravelerUserId == command.TravelerUserId
                        && item.IdempotencyKey == command.IdempotencyKey,
                        transactionCancellationToken);
                if (operation is not null)
                {
                    if (operation.OperationType != ItineraryVersionOperationType.Adjust
                        || !string.Equals(operation.RequestHash, requestHash, StringComparison.Ordinal))
                    {
                        return Result.Failure<ItineraryDetailResponse>(
                            ItineraryErrorCodes.IdempotencyKeyPayloadMismatch,
                            "The Idempotency-Key was already used with different itinerary data.");
                    }

                    return operation.ResultItineraryId.HasValue
                        ? await LoadResponseAsync(operation.ResultItineraryId.Value, transactionCancellationToken)
                        : Result.Failure<ItineraryDetailResponse>(
                            ItineraryErrorCodes.InvalidState,
                            "The previous itinerary operation has not completed.");
                }

                if (command.RequireCurrentVersion && access.CurrentItinerary.Id != command.ItineraryId)
                {
                    return Result.Failure<ItineraryDetailResponse>(
                        ItineraryErrorCodes.VersionChanged,
                        "The itinerary has changed. Reload the current version before changing its stops.");
                }

                if (!access.CurrentItinerary.SchedulingRequestId.HasValue)
                {
                    return Result.Failure<ItineraryDetailResponse>(
                        ItineraryErrorCodes.InvalidState,
                        "This itinerary cannot be adjusted.");
                }

                var schedulingRequest = await dbContext.SchedulingRequests
                    .SingleAsync(item => item.Id == access.CurrentItinerary.SchedulingRequestId.Value, transactionCancellationToken);

                // UC-10 multi-day (5.3): a day cannot take a place another day holds. Places the day already has stay
                // editable, and the check runs under the trip lock, so two days cannot take the same one.
                long[] currentVisitIds = [];
                IReadOnlyDictionary<long, int> usedOnOtherDays = new Dictionary<long, int>();
                if (schedulingRequest.TripId is not null)
                {
                    currentVisitIds = await dbContext.ItineraryItems
                        .AsNoTracking()
                        .Where(item => item.ItineraryId == access.CurrentItinerary.Id
                            && item.Kind == ItineraryItemKind.Visit
                            && item.PointOfInterestId != null)
                        .Select(item => item.PointOfInterestId!.Value)
                        .ToArrayAsync(transactionCancellationToken);
                    usedOnOtherDays = await TripDayPlaces.UsedOnOtherDaysAsync(
                        dbContext, schedulingRequest, transactionCancellationToken);
                    foreach (var stop in command.EffectiveStops)
                    {
                        if (!currentVisitIds.Contains(stop.PoiId)
                            && usedOnOtherDays.TryGetValue(stop.PoiId, out var dayNo))
                        {
                            return Result.Failure<ItineraryDetailResponse>(
                                TripErrorCodes.PlaceUsedOnAnotherDay,
                                string.Create(
                                    System.Globalization.CultureInfo.InvariantCulture,
                                    $"This place is already on Day {dayNo} of this trip."),
                                new Dictionary<string, object?> { ["poiId"] = stop.PoiId, ["dayNo"] = dayNo });
                        }
                    }
                }

                var dayMandatoryIds =
                    JsonSerializer.Deserialize<long[]>(schedulingRequest.MandatoryPoiIdsJson) ?? [];

                // A mandatory place the traveler removed or replaced stops being mandatory, so a later
                // regeneration does not bring it back.
                schedulingRequest.KeepOnlyMandatoryPois(command.OrderedVisitPoiIds);
                var successorResult = await versionService.CreateAdjustedVersionAsync(
                    access.CurrentItinerary,
                    schedulingRequest,
                    command.EffectiveStops,
                    transactionCancellationToken);
                if (successorResult.IsFailure)
                {
                    // Nothing is saved, so the mandatory list change above is discarded too.
                    return Result.Failure<ItineraryDetailResponse>(
                        successorResult.ErrorCode!,
                        successorResult.ErrorMessage!,
                        successorResult.ErrorMetadata);
                }

                // A place the traveler removed from a day is no longer chosen for the trip either, or the trip
                // would report it as one that could not be placed.
                if (schedulingRequest.TripId is { } tripId)
                {
                    var keptIds = command.EffectiveStops.Select(stop => stop.PoiId).ToHashSet();
                    var removedIds = currentVisitIds
                        .Concat(dayMandatoryIds)
                        .Where(id => !keptIds.Contains(id) && !usedOnOtherDays.ContainsKey(id))
                        .Distinct()
                        .ToArray();
                    if (removedIds.Length > 0)
                    {
                        var trip = await dbContext.Trips
                            .SingleAsync(item => item.Id == tripId, transactionCancellationToken);
                        trip.ForgetChosenPlaces(removedIds);
                    }
                }

                var operationRecord = ItineraryVersionOperation.Create(
                    command.TravelerUserId,
                    access.CurrentItinerary.Id,
                    ItineraryVersionOperationType.Adjust,
                    command.IdempotencyKey,
                    requestHash,
                    dateTimeProvider.UtcNow);
                dbContext.ItineraryVersionOperations.Add(operationRecord);
                await dbContext.SaveChangesAsync(transactionCancellationToken);
                operationRecord.Complete(successorResult.Value.Id);
                await dbContext.SaveChangesAsync(transactionCancellationToken);

                // UC-10 item 6: a removed stop is a Dislike and an added stop a Like for the behavior profile,
                // unless the traveler said the removal is not about taste (traveler feedback, D10).
                await new DerivedBehaviorSignalRecorder(dbContext, logger).RecordItineraryEditAsync(
                    command.TravelerUserId,
                    access.CurrentItinerary.Id,
                    command.EffectiveStops.Select(stop => stop.PoiId).ToArray(),
                    command.RemovedStops?.ToDictionary(removed => removed.PoiId, removed => removed.Reason),
                    command.IdempotencyKey,
                    dateTimeProvider.UtcNow,
                    transactionCancellationToken);

                return await LoadResponseAsync(successorResult.Value.Id, transactionCancellationToken);
            },
            cancellationToken);
    }

    private async Task<Result<ItineraryDetailResponse>> LoadResponseAsync(
        long itineraryId,
        CancellationToken cancellationToken)
    {
        var itinerary = await dbContext.Itineraries
            .AsNoTracking()
            .Include(item => item.Items)
            .ThenInclude(item => item.PointOfInterest)
            .ThenInclude(poi => poi!.Category)
            .SingleAsync(item => item.Id == itineraryId, cancellationToken);
        var context = await ItineraryDetailContext.LoadAsync(dbContext, itinerary.SchedulingRequestId, cancellationToken);
        var thumbnails = await GetDetail.GetItineraryDetailQueryHandler.LoadThumbnailsAsync(
            dbContext,
            itinerary,
            cancellationToken);
        return Result.Success(GetDetail.GetItineraryDetailQueryHandler.ToResponse(
            itinerary,
            true,
            context.Request,
            context.EndPoi,
            thumbnails: thumbnails,
            tripReturn: context.TripReturn));
    }

    private static Result<ItineraryDetailResponse> Failure(Result<ItineraryAccess> result) =>
        Result.Failure<ItineraryDetailResponse>(result.ErrorCode!, result.ErrorMessage!);

    private static string ComputeHash(long itineraryId, IReadOnlyList<ItineraryStop> stops, bool requireCurrentVersion)
    {
        // Ids-only payloads hash as before, so a retried legacy request still replays. The last stop has no
        // next leg, so its mode is ignored here as it is everywhere else. A typed stay is added only when sent.
        var stopsText = string.Join(',', stops.Select((stop, index) =>
        {
            var text = index < stops.Count - 1 && stop.TransportModeToNext is { } mode
                ? $"{stop.PoiId}:{mode}"
                : stop.PoiId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return stop.StayMinutes is { } stay
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{text}@{stay}")
                : text;
        }));
        var operation = requireCurrentVersion ? "adjust-current" : "adjust";
        var payload = $"{operation}|{itineraryId}|{stopsText}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }
}