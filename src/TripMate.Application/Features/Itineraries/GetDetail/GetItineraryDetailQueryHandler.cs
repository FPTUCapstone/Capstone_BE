using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.GetDetail;

public sealed class GetItineraryDetailQueryHandler(
    IApplicationDbContext dbContext,
    IItineraryAccessService accessService,
    IDateTimeProvider dateTimeProvider,
    IItineraryServiceBookingReader? bookedServiceReader = null)
    : IRequestHandler<GetItineraryDetailQuery, Result<ItineraryDetailResponse>>
{
    public async Task<Result<ItineraryDetailResponse>> Handle(
        GetItineraryDetailQuery request,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await dbContext.ExecuteInSerializableTransactionAsync(
                    token => ReadAsync(request, token), cancellationToken);
            }
            catch (Exception exception) when (attempt < 3 && dbContext.IsDeadlock(exception))
            {
                dbContext.ClearTrackedEntities();
            }
        }
    }

    private async Task<Result<ItineraryDetailResponse>> ReadAsync(
        GetItineraryDetailQuery request,
        CancellationToken cancellationToken)
    {
        var accessResult = await accessService.ResolveCurrentAsync(
            request.ItineraryId,
            request.TravelerUserId,
            trackCurrent: false,
            cancellationToken);
        if (accessResult.IsFailure)
        {
            return Result.Failure<ItineraryDetailResponse>(
                accessResult.ErrorCode!,
                accessResult.ErrorMessage!);
        }

        var access = accessResult.Value;
        var itinerary = await dbContext.Itineraries
            .AsNoTracking()
            .Include(item => item.Items)
            .ThenInclude(item => item.PointOfInterest)
            .ThenInclude(poi => poi!.Category)
            .SingleAsync(item => item.Id == access.CurrentItinerary.Id, cancellationToken);

        var isNavigationInProgress = await ItineraryNavigationLock.IsInProgressAsync(
            dbContext,
            access.SchedulingRequestId,
            dateTimeProvider.UtcNow,
            cancellationToken);
        var isRouteFinished = itinerary.Status != Domain.Entities.Itinerary.CancelledStatus
            && await ItineraryNavigationLock.IsRouteFinishedAsync(
                dbContext,
                access.SchedulingRequestId,
                cancellationToken);
        var context = await ItineraryDetailContext.LoadAsync(dbContext, access.SchedulingRequestId, cancellationToken);

        var thumbnails = await LoadThumbnailsAsync(dbContext, itinerary, cancellationToken);
        var response = ToResponse(
            itinerary,
            access.CanManage,
            context.Request,
            context.EndPoi,
            isNavigationInProgress,
            thumbnails,
            context.TripReturn);
        if (isRouteFinished)
        {
            response = response with { Status = Domain.Entities.Itinerary.CompletedStatus };
        }
        if (bookedServiceReader is not null)
        {
            response = response with
            {
                BookedServices = await bookedServiceReader.ReadAsync(itinerary, cancellationToken),
            };
        }

        return Result.Success(response);
    }

    internal static async Task<IReadOnlyDictionary<long, string>> LoadThumbnailsAsync(
        IApplicationDbContext dbContext,
        Domain.Entities.Itinerary itinerary,
        CancellationToken cancellationToken)
    {
        var poiIds = itinerary.Items
            .Where(item => item.PointOfInterestId.HasValue)
            .Select(item => item.PointOfInterestId!.Value)
            .Distinct()
            .ToArray();
        if (poiIds.Length == 0)
        {
            return new Dictionary<long, string>();
        }

        return (await dbContext.PoiPhotos
                .AsNoTracking()
                .Where(photo => poiIds.Contains(photo.PointOfInterestId))
                .Select(photo => new { photo.PointOfInterestId, photo.SortOrder, photo.Id, photo.Url })
                .ToListAsync(cancellationToken))
            .GroupBy(photo => photo.PointOfInterestId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(photo => photo.SortOrder).ThenBy(photo => photo.Id).First().Url);
    }

    internal static ItineraryDetailResponse ToResponse(
        Domain.Entities.Itinerary itinerary,
        bool canManage,
        Domain.Entities.SchedulingRequest? request,
        Domain.Entities.PointOfInterest? endPoi,
        bool isNavigationInProgress = false,
        IReadOnlyDictionary<long, string>? thumbnails = null,
        ItineraryLocationDto? tripReturn = null)
    {
        var response = ToResponse(
            itinerary,
            canManage,
            request?.Id ?? itinerary.SchedulingRequestId ?? 0,
            isNavigationInProgress,
            thumbnails);
        if (request is null)
        {
            return response;
        }

        var start = new ItineraryLocationDto(request.StartLatitude, request.StartLongitude, null, request.StartLocationName);
        var end = endPoi is not null
            ? new ItineraryLocationDto(endPoi.Latitude, endPoi.Longitude, endPoi.Address, endPoi.Name)
            : tripReturn ?? start;
        return response with
        {
            TransportMode = request.TransportMode,
            StartLocation = start,
            EndLocation = end,
            BudgetVnd = request.BudgetVnd,
            InitialLeg = ItineraryBoundaryLegDto.From(itinerary.InitialBoundaryLeg, request.TransportMode),
            ReturnLeg = ItineraryBoundaryLegDto.From(itinerary.ReturnBoundaryLeg, request.TransportMode),
            Overflow = ItineraryOverflowDto.From(itinerary, request),
            TripId = request.TripId,
            DayNo = request.DayNo,
            DayCount = request.Trip?.DayCount,
        };
    }

    internal static ItineraryDetailResponse ToResponse(
        Domain.Entities.Itinerary itinerary,
        bool canManage,
        long schedulingRequestId,
        bool isNavigationInProgress = false,
        IReadOnlyDictionary<long, string>? thumbnails = null)
    {
        var orderedItems = itinerary.Items.OrderBy(item => item.SequenceNo).ToArray();
        var items = orderedItems
            .Select((item, index) => new ItineraryDetailItemDto(
                item.Id,
                item.SequenceNo,
                item.PointOfInterestId,
                item.PointOfInterest?.Name,
                item.PointOfInterest?.Category?.Name,
                item.Kind,
                item.PlannedArrivalUtc.GetValueOrDefault(),
                item.PlannedDepartureUtc.GetValueOrDefault(),
                index == 0
                    ? null
                    : orderedItems[index - 1].TravelDurationToNextMinutes,
                item.StayDurationMinutes,
                item.EstimatedCost,
                item.IsMandatory,
                StopReasons.ForTraveler(item.Kind, item.RecommendationReason),
                item.FriendlyExplanation,
                item.PointOfInterest is not null
                    && item.PointOfInterest.Status != PointOfInterestStatus.Active,
                item.PointOfInterest?.Latitude,
                item.PointOfInterest?.Longitude,
                CostKindPolicy.FromCategory(item.PointOfInterest?.Category?.Name),
                index == 0 ? null : orderedItems[index - 1].TravelDistanceToNextMeters,
                index == 0 ? null : orderedItems[index - 1].TransportModeToNext,
                item.PointOfInterest?.Address,
                // A stay the traveler typed is their choice, not a compression.
                !item.IsStayCustom
                    && item.PointOfInterest is not null
                    && item.StayDurationMinutes < item.PointOfInterest.AverageVisitDurationMinutes,
                item.IsStayCustom,
                item.AddedByFill,
                item.PointOfInterestId is { } poiId && thumbnails is not null
                    ? thumbnails.GetValueOrDefault(poiId)
                    : null))
            .ToArray();

        return new ItineraryDetailResponse(
            itinerary.Id,
            schedulingRequestId,
            itinerary.Title,
            itinerary.Version,
            itinerary.Status,
            itinerary.ValidFromUtc,
            itinerary.ValidToUtc,
            canManage,
            orderedItems.Sum(item => item.EstimatedCost ?? 0m),
            itinerary.ValidFromUtc.HasValue && itinerary.ValidToUtc.HasValue
                ? (int)Math.Ceiling((itinerary.ValidToUtc.Value - itinerary.ValidFromUtc.Value).TotalMinutes)
                : orderedItems.Sum(item => item.StayDurationMinutes),
            items,
            isNavigationInProgress,
            Provenance: SchedulingProvenanceDto.From(itinerary));
    }
}