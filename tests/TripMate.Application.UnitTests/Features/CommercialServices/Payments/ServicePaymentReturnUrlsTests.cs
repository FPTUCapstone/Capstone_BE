using FluentAssertions;

using TripMate.Application.Features.CommercialServices.Payments;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Payments;

/// <summary>
/// TM-231 acceptance F5: a Traveler who paid a service booking must come back to the service requests page, not to the
/// tour checkout result page that only knows tour bookings.
/// </summary>
public sealed class ServicePaymentReturnUrlsTests
{
    [Theory]
    [InlineData("https://web.example/checkout/result", "https://web.example")]
    [InlineData("https://web.example:8443/checkout/result?x=1", "https://web.example:8443")]
    [InlineData("http://localhost:3001/checkout/result", "http://localhost:3001")]
    public void Return_and_cancel_point_at_the_service_requests_page_on_the_configured_web_origin(string configured, string origin)
    {
        var urls = ServicePaymentReturnUrls.For(configured, configured, 42);

        urls.Return.Should().Be($"{origin}/services/requests?payment=return&booking=42");
        urls.Cancel.Should().Be($"{origin}/services/requests?payment=cancelled&booking=42");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("ftp://web.example/checkout/result")]
    [InlineData("tripmate://checkout/result")]
    public void An_origin_that_is_not_a_web_address_keeps_the_configured_urls(string configured)
    {
        var urls = ServicePaymentReturnUrls.For(configured, "https://web.example/cancel", 42);

        urls.Return.Should().Be(configured);
        urls.Cancel.Should().Be("https://web.example/cancel");
    }
}
