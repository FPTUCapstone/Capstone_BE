using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.CommercialServices.Explore;
using TripMate.Application.Features.CommercialServices.Nearby;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.CommercialServices.Detail;

public sealed class GetCommercialServiceDetailQueryHandler(IApplicationDbContext dbContext)
    : IRequestHandler<GetCommercialServiceDetailQuery, Result<CommercialServiceDetailDto>>
{
    public async Task<Result<CommercialServiceDetailDto>> Handle(
        GetCommercialServiceDetailQuery request,
        CancellationToken cancellationToken)
    {
        var service = await dbContext.CommercialServices
            .AsNoTracking()
            .Where(candidate =>
                candidate.Id == request.Id
                && candidate.AvailabilityStatus == CommercialService.AvailabilityAvailable
                && candidate.Provider.Status == ServiceProvider.StatusActive
                // TM-77 finding P1-TM77-1: matches the same PoiId-gated account check Explore and
                // the booking path (CommercialServiceBookingHandler.Services()) already apply.
                && (!candidate.PoiId.HasValue
                    || (candidate.Provider.User != null
                        && candidate.Provider.User.Role == UserRole.ServiceProvider
                        && candidate.Provider.User.Status == AccountStatus.Active
                        && !candidate.Provider.User.MustChangePassword))
                && (!candidate.PoiId.HasValue || dbContext.PointsOfInterest.Any(p => p.Id == candidate.PoiId.Value && p.Status == PointOfInterestStatus.Active)))
            .Select(candidate => new
            {
                candidate.Id,
                candidate.ProviderId,
                candidate.ServiceCategory,
                candidate.Name,
                ProviderName = candidate.Provider.Name,
                candidate.Provider.ContactEmail,
                candidate.Provider.ContactPhone,
                candidate.Description,
                candidate.PriceAmount,
                candidate.CurrencyCode,
                candidate.PriceUnit,
                candidate.PriceIncludesTax,
                candidate.RefundableDepositAmount,
                candidate.Capacity,
                candidate.AttributesJson,
                candidate.CoverImageUrl,
                candidate.PoiId,
                candidate.FulfilmentLocationLabel,
                candidate.PickupOrArrivalInstructions,
                candidate.CancellationPolicySummary,
                candidate.LastUpdatedAtUtc,
                candidate.PaymentPolicy,
                candidate.DepositPercent,
                // TM-231 P2/N6: the money goes to the POI-linked provider, or to the direct provider without a POI.
                ChannelReady = dbContext.OperatorPaymentChannels.Any(channel =>
                    channel.Status == OperatorPaymentChannel.StatusReady
                    && (candidate.PoiId != null
                        ? dbContext.ProviderPoiLinks.Any(link => link.PointOfInterestId == candidate.PoiId
                            && link.Provider.UserId == channel.TourOperatorUserId)
                        : candidate.Provider.UserId == channel.TourOperatorUserId)),
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (service is null)
        {
            return Result.Failure<CommercialServiceDetailDto>(
                CommercialServiceErrorCodes.NotFound,
                CommercialServiceErrorMessages.NotFound);
        }

        return Result.Success(new CommercialServiceDetailDto(
            service.Id,
            service.ProviderId,
            service.ServiceCategory,
            service.Name,
            service.ProviderName,
            service.ContactEmail,
            service.ContactPhone,
            service.Description,
            service.PriceAmount,
            service.CurrencyCode,
            service.PriceUnit,
            service.PriceIncludesTax,
            service.RefundableDepositAmount,
            service.Capacity,
            CommercialServiceAttributeSanitizer.Sanitize(
                service.ServiceCategory,
                service.AttributesJson),
            service.CoverImageUrl,
            service.PoiId,
            service.FulfilmentLocationLabel,
            service.PickupOrArrivalInstructions,
            service.CancellationPolicySummary,
            service.LastUpdatedAtUtc,
            service.PaymentPolicy,
            NearbyCommercialServiceDto.BookingModeFor(service.PaymentPolicy, service.ChannelReady),
            service.DepositPercent));
    }
}