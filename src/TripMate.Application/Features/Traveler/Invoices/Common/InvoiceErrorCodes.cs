namespace TripMate.Application.Features.Traveler.Invoices.Common;

public static class InvoiceErrorCodes
{
    public const string Unauthorized = "invoice.unauthorized";
    public const string Forbidden = "invoice.forbidden";
    public const string NotFound = "invoice.not_found";
    public const string NotAvailable = "invoice.not_available";
    public const string RecipientEmailMissing = "invoice.recipient_email_missing";
    public const string EmailCooldown = "invoice.email_cooldown";
    public const string EmailDeliveryFailed = "invoice.email_delivery_failed";
}
