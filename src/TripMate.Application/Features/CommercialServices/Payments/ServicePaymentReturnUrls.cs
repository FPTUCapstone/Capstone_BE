namespace TripMate.Application.Features.CommercialServices.Payments;

/// <summary>
/// Where payOS sends the payer after a service payment. The platform-wide payOS return URL points at the tour checkout
/// result page, which only understands tour bookings, so a service payer is sent to the service requests page of the
/// same web origin instead. The payment itself is settled by the webhook; the page only shows the outcome.
/// </summary>
public static class ServicePaymentReturnUrls
{
    public const string RequestsPath = "/services/requests";

    public static (string Return, string Cancel) For(string? configuredReturnUrl, string? configuredCancelUrl, long bookingId)
    {
        if (!Uri.TryCreate(configuredReturnUrl, UriKind.Absolute, out var configured)
            || configured.Scheme is not ("http" or "https"))
            return (configuredReturnUrl ?? string.Empty, configuredCancelUrl ?? string.Empty);

        var origin = configured.GetLeftPart(UriPartial.Authority);
        return ($"{origin}{RequestsPath}?payment=return&booking={bookingId}",
            $"{origin}{RequestsPath}?payment=cancelled&booking={bookingId}");
    }
}
