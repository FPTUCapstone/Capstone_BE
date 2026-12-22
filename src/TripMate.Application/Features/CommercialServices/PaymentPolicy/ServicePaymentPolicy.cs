using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.CommercialServices.PaymentPolicy;

/// <summary>
/// TM-231 spec §7: <c>GET/PUT /api/v1/provider/commercial-services/{id}/payment-policy</c>.
/// <paramref name="OnlinePaymentAvailable"/> tells the provider whether Full can be chosen now.
/// <paramref name="DepositPercent"/> is kept for compatibility and is null for every service that can still be edited.
/// </summary>
public sealed record ServicePaymentPolicyDto(
    long ServiceId,
    string PaymentPolicy,
    int? DepositPercent,
    string ChannelStatus,
    bool OnlinePaymentAvailable);

public sealed record GetServicePaymentPolicy(long ServiceId) : IRequest<Result<ServicePaymentPolicyDto>>;

public sealed record UpdateServicePaymentPolicy(long ServiceId, string PaymentPolicy, int? DepositPercent)
    : IRequest<Result<ServicePaymentPolicyDto>>;

public sealed class ServicePaymentPolicyHandler(IApplicationDbContext db, ICurrentUserService current, IDateTimeProvider clock)
    : IRequestHandler<GetServicePaymentPolicy, Result<ServicePaymentPolicyDto>>,
      IRequestHandler<UpdateServicePaymentPolicy, Result<ServicePaymentPolicyDto>>
{
    public async Task<Result<ServicePaymentPolicyDto>> Handle(GetServicePaymentPolicy request, CancellationToken token)
    {
        var actor = await ProviderRequestAccess.ActorAsync(db, current, token);
        if (actor is not long actorId) return Forbidden();

        var service = await ProviderRequestAccess.OwnedServices(db, actorId).AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == request.ServiceId, token);
        if (service is null) return NotFound();

        return Result.Success(ToDto(service, await ChannelStatusAsync(actorId, token)));
    }

    public async Task<Result<ServicePaymentPolicyDto>> Handle(UpdateServicePaymentPolicy request, CancellationToken token)
    {
        var actor = await ProviderRequestAccess.ActorAsync(db, current, token);
        if (actor is not long actorId) return Forbidden();
        // Spec B2: shape first, so an invalid request never reaches the channel check. Developer decision 10/12/2026:
        // the percentage deposit is retired, so only PayAtVenue and Full can be chosen (Deposit stays in the domain and
        // schema only to read bookings that were already made with it).
        if (string.IsNullOrEmpty(request.PaymentPolicy)
            || request.PaymentPolicy is not (CommercialService.PaymentPolicyPayAtVenue or CommercialService.PaymentPolicyFull)
            || !CommercialService.IsValidPaymentPolicy(request.PaymentPolicy, request.DepositPercent))
            return Result.Failure<ServicePaymentPolicyDto>(ProviderRequestErrors.InvalidInput,
                $"Choose {CommercialService.PaymentPolicyPayAtVenue} or {CommercialService.PaymentPolicyFull}.");

        var service = await ProviderRequestAccess.OwnedServices(db, actorId).AsTracking()
            .SingleOrDefaultAsync(item => item.Id == request.ServiceId, token);
        if (service is null) return NotFound();
        // TM-253 (D1): a restaurant price is a budget estimate settled on the bill, so it is paid at the venue only.
        // Restaurant bookings already made with another policy keep their own snapshot and lifecycle.
        if (service.ServiceCategory == CommercialService.CategoryRestaurant
            && request.PaymentPolicy != CommercialService.PaymentPolicyPayAtVenue)
            return Result.Failure<ServicePaymentPolicyDto>(ProviderRequestErrors.InvalidInput,
                "Nhà hàng chỉ nhận thanh toán tại nhà hàng.");

        var channelStatus = await ChannelStatusAsync(actorId, token);
        // Spec P2 / B2: money goes to the provider's own payOS channel, which must be Staff-approved (Ready).
        if (request.PaymentPolicy != CommercialService.PaymentPolicyPayAtVenue
            && channelStatus != OperatorPaymentChannel.StatusReady)
            return Result.Failure<ServicePaymentPolicyDto>(CommercialServiceErrorCodes.ChannelNotReady,
                "Connect a payment channel approved by Staff before accepting online payment.");

        service.SetPaymentPolicy(request.PaymentPolicy, request.DepositPercent, clock.UtcNow);
        await db.SaveChangesAsync(token);
        return Result.Success(ToDto(service, channelStatus));
    }

    private async Task<string> ChannelStatusAsync(long actorId, CancellationToken token) =>
        await db.OperatorPaymentChannels.AsNoTracking()
            .Where(channel => channel.TourOperatorUserId == actorId)
            .Select(channel => channel.Status)
            .SingleOrDefaultAsync(token)
        ?? OperatorPaymentChannel.StatusNotConnected;

    private static ServicePaymentPolicyDto ToDto(CommercialService service, string channelStatus) =>
        new(service.Id, service.PaymentPolicy, service.DepositPercent, channelStatus,
            channelStatus == OperatorPaymentChannel.StatusReady);

    private static Result<ServicePaymentPolicyDto> Forbidden() =>
        Result.Failure<ServicePaymentPolicyDto>(ProviderRequestErrors.Forbidden,
            "An active Service Provider account is required.");

    private static Result<ServicePaymentPolicyDto> NotFound() =>
        Result.Failure<ServicePaymentPolicyDto>(ProviderRequestErrors.NotFound, "The service was not found.");
}