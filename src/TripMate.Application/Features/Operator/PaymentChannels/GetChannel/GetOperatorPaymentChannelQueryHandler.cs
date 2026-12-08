using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.PaymentChannels.Common;

namespace TripMate.Application.Features.Operator.PaymentChannels.GetChannel;

public sealed class GetOperatorPaymentChannelQueryHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser)
    : IRequestHandler<GetOperatorPaymentChannelQuery, Result<ChannelStatusDto>>
{
    public async Task<Result<ChannelStatusDto>> Handle(
        GetOperatorPaymentChannelQuery request, CancellationToken cancellationToken)
    {
        if (await PaymentChannelOwner.ResolveAsync(db, currentUser, cancellationToken) is not long operatorId)
        {
            return Result.Failure<ChannelStatusDto>(
                PaymentChannelErrorCodes.Forbidden, PaymentChannelOwner.ForbiddenMessage);
        }

        var channel = await db.OperatorPaymentChannels.AsNoTracking()
            .FirstOrDefaultAsync(c => c.TourOperatorUserId == operatorId, cancellationToken);

        return Result.Success(channel is null
            ? ChannelAllowedActions.NotConnected()
            : ChannelAllowedActions.ToDto(channel));
    }
}