using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Traveler.Invoices.Common;

public interface IBookingInvoicePdfRenderer
{
    byte[] Render(BookingInvoiceResponse invoice);
}

public interface IBookingInvoiceEmailSender
{
    Task<EmailDeliveryResult> SendInvoiceAsync(
        string destinationEmail,
        BookingInvoiceResponse invoice,
        byte[] pdfBytes,
        CancellationToken cancellationToken);
}

public sealed record BookingInvoiceEmailDispatch(long BookingId, long? TransactionId = null);

public interface IBookingInvoiceEmailQueue
{
    bool TryEnqueue(BookingInvoiceEmailDispatch dispatch);
}

public interface IBookingInvoiceEmailCooldown
{
    bool TryAcquire(long bookingId, DateTimeOffset nowUtc, out int retryAfterSeconds);

    void Release(long bookingId, DateTimeOffset acquiredAtUtc);
}
