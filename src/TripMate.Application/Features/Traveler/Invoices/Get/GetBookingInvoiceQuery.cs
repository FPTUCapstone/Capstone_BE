using MediatR;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Invoices.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Invoices.Get;

public sealed record GetBookingInvoiceQuery(long BookingId) : IRequest<Result<BookingInvoiceResponse>>;

public sealed class GetBookingInvoiceQueryHandler(
    BookingInvoiceAssembler assembler,
    ICurrentUserService currentUser)
    : IRequestHandler<GetBookingInvoiceQuery, Result<BookingInvoiceResponse>>
{
    public Task<Result<BookingInvoiceResponse>> Handle(
        GetBookingInvoiceQuery request,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId)
        {
            return Task.FromResult(Result.Failure<BookingInvoiceResponse>(
                InvoiceErrorCodes.Unauthorized,
                "Yêu cầu đăng nhập để xem hoá đơn."));
        }

        if (!string.Equals(currentUser.Role, nameof(UserRole.Traveler), StringComparison.Ordinal))
        {
            return Task.FromResult(Result.Failure<BookingInvoiceResponse>(
                InvoiceErrorCodes.Forbidden,
                "Chỉ tài khoản Du khách mới có quyền xem hoá đơn này."));
        }

        return assembler.BuildAsync(request.BookingId, travelerId, cancellationToken);
    }
}
