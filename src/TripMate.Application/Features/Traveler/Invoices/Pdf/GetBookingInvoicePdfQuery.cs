using MediatR;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Invoices.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Invoices.Pdf;

public sealed record GetBookingInvoicePdfQuery(long BookingId) : IRequest<Result<BookingInvoicePdfFile>>;

public sealed class GetBookingInvoicePdfQueryHandler(
    BookingInvoiceAssembler assembler,
    IBookingInvoicePdfRenderer pdfRenderer,
    ICurrentUserService currentUser)
    : IRequestHandler<GetBookingInvoicePdfQuery, Result<BookingInvoicePdfFile>>
{
    public const string PdfContentType = "application/pdf";

    public async Task<Result<BookingInvoicePdfFile>> Handle(
        GetBookingInvoicePdfQuery request,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId)
        {
            return Result.Failure<BookingInvoicePdfFile>(
                InvoiceErrorCodes.Unauthorized,
                "Yêu cầu đăng nhập để tải hoá đơn.");
        }

        if (!string.Equals(currentUser.Role, nameof(UserRole.Traveler), StringComparison.Ordinal))
        {
            return Result.Failure<BookingInvoicePdfFile>(
                InvoiceErrorCodes.Forbidden,
                "Chỉ tài khoản Du khách mới có quyền tải hoá đơn này.");
        }

        var invoiceResult = await assembler.BuildAsync(request.BookingId, travelerId, cancellationToken);
        if (!invoiceResult.IsSuccess)
        {
            return Result.Failure<BookingInvoicePdfFile>(
                invoiceResult.ErrorCode ?? InvoiceErrorCodes.NotFound,
                invoiceResult.ErrorMessage ?? "Không thể xuất hoá đơn.");
        }

        var invoice = invoiceResult.Value;
        var bytes = pdfRenderer.Render(invoice);
        var safeNumber = SanitizeFileNameSegment(invoice.InvoiceNumber);

        return Result.Success(new BookingInvoicePdfFile(
            FileName: $"TripMate-Invoice-{safeNumber}.pdf",
            ContentType: PdfContentType,
            Bytes: bytes));
    }

    private static string SanitizeFileNameSegment(string value)
    {
        var chars = value.Trim()
            .Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            .ToArray();
        return chars.Length > 0 ? new string(chars) : "Invoice";
    }
}
