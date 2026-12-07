using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Invoices.Common;

namespace TripMate.Infrastructure.Email;

internal sealed class BookingInvoiceEmailDeliveryService(
    BookingInvoiceEmailQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<BookingInvoiceEmailDeliveryService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var dispatch in queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await DeliverAsync(dispatch, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    logger.LogWarning(
                        "Automatic invoice email dispatch failed for booking {BookingId} ({ExceptionType}).",
                        dispatch.BookingId,
                        exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown.
        }
    }

    private async Task DeliverAsync(BookingInvoiceEmailDispatch dispatch, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var assembler = scope.ServiceProvider.GetRequiredService<BookingInvoiceAssembler>();
        var renderer = scope.ServiceProvider.GetRequiredService<IBookingInvoicePdfRenderer>();
        var sender = scope.ServiceProvider.GetRequiredService<IBookingInvoiceEmailSender>();

        var invoiceResult = await assembler.BuildAsync(dispatch.BookingId, requiredTravelerUserId: null, cancellationToken);
        if (!invoiceResult.IsSuccess)
        {
            logger.LogInformation(
                "Skipped automatic invoice email for booking {BookingId} ({ErrorCode}).",
                dispatch.BookingId,
                invoiceResult.ErrorCode);
            return;
        }

        var invoice = invoiceResult.Value;
        var recipientEmail = invoice.Buyer.Email?.Trim();
        if (string.IsNullOrWhiteSpace(recipientEmail))
        {
            logger.LogInformation(
                "Skipped automatic invoice email for booking {BookingId}: buyer has no email address.",
                dispatch.BookingId);
            return;
        }

        var pdfBytes = renderer.Render(invoice);
        var result = await sender.SendInvoiceAsync(recipientEmail, invoice, pdfBytes, cancellationToken);
        if (result.Status == EmailDeliveryStatus.Delivered)
        {
            logger.LogInformation(
                "Delivered automatic invoice email for booking {BookingId} ({InvoiceNumber}).",
                dispatch.BookingId,
                invoice.InvoiceNumber);
        }
        else
        {
            logger.LogWarning(
                "Automatic invoice email for booking {BookingId} ended with status {Status}.",
                dispatch.BookingId,
                result.Status);
        }
    }
}
