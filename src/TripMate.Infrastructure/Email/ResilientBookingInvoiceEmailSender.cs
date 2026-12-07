using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Invoices.Common;

namespace TripMate.Infrastructure.Email;

/// <summary>
/// Routes booking invoice emails to Gmail REST API when configured, or SMTP otherwise,
/// failing closed to DefiniteFailure when outbound email is unconfigured instead of
/// crashing DI resolution during payment completion or invoice requests.
/// </summary>
internal sealed class ResilientBookingInvoiceEmailSender(
    IServiceProvider serviceProvider,
    IOptions<GmailApiOptions> gmailOptions,
    ILogger<ResilientBookingInvoiceEmailSender> logger)
    : IBookingInvoiceEmailSender
{
    public Task<EmailDeliveryResult> SendInvoiceAsync(
        string destinationEmail,
        BookingInvoiceResponse invoice,
        byte[] pdfBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            IBookingInvoiceEmailSender inner = gmailOptions.Value.IsConfigured
                ? serviceProvider.GetRequiredService<GmailRestEmailSender>()
                : serviceProvider.GetRequiredService<SmtpEmailSender>();
            return inner.SendInvoiceAsync(destinationEmail, invoice, pdfBytes, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(
                "Outbound email is not configured; booking invoice email skipped ({Message}).",
                ex.Message);
            return Task.FromResult(EmailDeliveryResult.DefiniteFailure);
        }
    }
}
