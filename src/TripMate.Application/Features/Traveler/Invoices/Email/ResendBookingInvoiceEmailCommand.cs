using MediatR;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Invoices.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Invoices.Email;

public sealed record ResendBookingInvoiceEmailCommand(long BookingId)
    : IRequest<Result<ResendBookingInvoiceEmailResponse>>;

public sealed class ResendBookingInvoiceEmailCommandHandler(
    BookingInvoiceAssembler assembler,
    IBookingInvoicePdfRenderer pdfRenderer,
    IBookingInvoiceEmailSender emailSender,
    IBookingInvoiceEmailCooldown cooldown,
    ICurrentUserService currentUser,
    IDateTimeProvider clock)
    : IRequestHandler<ResendBookingInvoiceEmailCommand, Result<ResendBookingInvoiceEmailResponse>>
{
    public async Task<Result<ResendBookingInvoiceEmailResponse>> Handle(
        ResendBookingInvoiceEmailCommand request,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId)
        {
            return Result.Failure<ResendBookingInvoiceEmailResponse>(
                InvoiceErrorCodes.Unauthorized,
                "Yêu cầu đăng nhập để gửi lại email hoá đơn.");
        }

        if (!string.Equals(currentUser.Role, nameof(UserRole.Traveler), StringComparison.Ordinal))
        {
            return Result.Failure<ResendBookingInvoiceEmailResponse>(
                InvoiceErrorCodes.Forbidden,
                "Chỉ tài khoản Du khách mới có quyền gửi email hoá đơn này.");
        }

        var invoiceResult = await assembler.BuildAsync(request.BookingId, travelerId, cancellationToken);
        if (!invoiceResult.IsSuccess)
        {
            return Result.Failure<ResendBookingInvoiceEmailResponse>(
                invoiceResult.ErrorCode ?? InvoiceErrorCodes.NotFound,
                invoiceResult.ErrorMessage ?? "Không thể tải dữ liệu hoá đơn.");
        }

        var invoice = invoiceResult.Value;
        var recipientEmail = invoice.Buyer.Email?.Trim();
        if (string.IsNullOrWhiteSpace(recipientEmail))
        {
            return Result.Failure<ResendBookingInvoiceEmailResponse>(
                InvoiceErrorCodes.RecipientEmailMissing,
                "Tài khoản của bạn chưa có địa chỉ email để nhận hoá đơn.");
        }

        var nowUtc = clock.UtcNow;
        if (!cooldown.TryAcquire(invoice.BookingId, nowUtc, out var retryAfterSeconds))
        {
            return Result.Failure<ResendBookingInvoiceEmailResponse>(
                InvoiceErrorCodes.EmailCooldown,
                $"Vui lòng đợi {retryAfterSeconds} giây trước khi gửi lại email hoá đơn.",
                new Dictionary<string, object?> { ["retryAfterSeconds"] = retryAfterSeconds });
        }

        EmailDeliveryResult delivery;
        try
        {
            var pdfBytes = pdfRenderer.Render(invoice);
            delivery = await emailSender.SendInvoiceAsync(recipientEmail, invoice, pdfBytes, cancellationToken);
        }
        catch
        {
            cooldown.Release(invoice.BookingId, nowUtc);
            throw;
        }

        if (delivery.Status != EmailDeliveryStatus.Delivered)
        {
            cooldown.Release(invoice.BookingId, nowUtc);
            return Result.Failure<ResendBookingInvoiceEmailResponse>(
                InvoiceErrorCodes.EmailDeliveryFailed,
                "Không thể gửi email hoá đơn vào lúc này. Vui lòng thử lại sau hoặc tải trực tiếp tệp PDF.");
        }

        return Result.Success(new ResendBookingInvoiceEmailResponse(
            InvoiceNumber: invoice.InvoiceNumber,
            RecipientEmail: recipientEmail,
            SentAtUtc: nowUtc,
            DeliveryStatus: delivery.Status.ToString()));
    }
}
