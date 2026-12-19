using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

public class ServiceSuggestionTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-25T12:00:00Z");
    private static readonly DateTimeOffset Now = Start.AddDays(-2);

    private static readonly CommercialService Restaurant = CommercialService.Create(
        ServiceProvider.Create("Quán", CommercialService.CategoryRestaurant, ServiceProvider.StatusActive, "q@uat.test", "0905111222"),
        CommercialService.CategoryRestaurant, "Bàn", 200_000, CommercialService.PriceUnitPerPerson,
        CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Now.AddDays(-5));

    private static ServiceBooking Rejected()
    {
        var booking = ServiceBooking.CreatePendingRequest(1, 2, Start, Start.AddHours(2), 4, 800_000, Now.AddHours(-1));
        booking.PlanUse(Restaurant);
        booking.TryDecide(ServiceBooking.Rejected, "Hết bàn 19:00", 3, Now).Should().BeTrue();
        return booking;
    }

    [Fact]
    public void Suggestion_is_open_for_24_hours_and_never_past_its_start()
    {
        var booking = Rejected();
        booking.TrySuggest(Start.AddHours(1), Now).Should().BeTrue();
        booking.SuggestionValidUntilUtc.Should().Be(Now.AddHours(24));
        booking.HasOpenSuggestion(Now.AddHours(24).AddTicks(-1)).Should().BeTrue();
        booking.HasOpenSuggestion(Now.AddHours(24)).Should().BeFalse();

        var soon = Rejected();
        soon.TrySuggest(Now.AddHours(3), Now).Should().BeTrue();
        soon.SuggestionValidUntilUtc.Should().Be(Now.AddHours(3) - ServiceBooking.MinimumPaymentWindow,
            "the suggestion closes while a prepaid booking could still be paid");
        Rejected().TrySuggest(Now.AddMinutes(30), Now).Should().BeFalse("no time left to answer and pay");
    }

    [Fact]
    public void Suggestion_needs_a_rejection_a_future_time_and_a_different_start()
    {
        var pending = ServiceBooking.CreatePendingRequest(1, 2, Start, null, 4, 800_000, Now.AddHours(-1));
        pending.PlanUse(Restaurant);
        pending.TrySuggest(Start.AddHours(1), Now).Should().BeFalse();
        var legacy = ServiceBooking.CreatePendingRequest(1, 2, Start, null, 4, 800_000, Now.AddHours(-1));
        legacy.TryDecide(ServiceBooking.Rejected, "Hết bàn", 3, Now).Should().BeTrue();
        legacy.TrySuggest(Start.AddHours(1), Now).Should().BeFalse("a booking without a service record cannot carry one");
        Rejected().TrySuggest(Now, Now).Should().BeFalse();
        Rejected().TrySuggest(Start, Now).Should().BeFalse();

        var booking = Rejected();
        booking.TrySuggest(Start.AddHours(1), Now).Should().BeTrue();
        booking.TrySuggest(Start.AddHours(2), Now).Should().BeFalse("one suggestion per rejection");
    }

    [Fact]
    public void Closing_the_suggestion_makes_it_unusable()
    {
        var booking = Rejected();
        booking.TrySuggest(Start.AddHours(1), Now).Should().BeTrue();
        booking.CloseSuggestion();
        booking.HasOpenSuggestion(Now).Should().BeFalse();
        booking.Status.Should().Be(ServiceBooking.Rejected);
        booking.StartAtUtc.Should().Be(Start, "the rejected request itself is never moved");
    }
}

public class ServiceUseNoticeTests
{
    [Theory]
    [InlineData("bill", 1850000, "Có hóa đơn mới", "1.850.000 VND")]
    [InlineData("noshow", 0, "Ghi nhận khách không đến", "7 ngày")]
    [InlineData("assess", 0, "Có kết luận xử lý", "SR-")]
    public void Each_step_says_what_happened_and_what_is_next(string action, decimal amount, string title, string fragment)
    {
        var booking = ServiceBooking.CreatePendingRequest(1, 2, DateTimeOffset.Parse("2026-12-25T12:00:00Z"), null, 1, 1m,
            DateTimeOffset.Parse("2026-12-24T12:00:00Z"));
        var (t, body) = TripMate.Application.Features.ServiceProviderRequests.ServiceOperationsHandler.UseNotice(booking,
            new TripMate.Application.Features.ServiceProviderRequests.UseChange("v", action, null, amount));
        t.Should().Be(title);
        body.Should().Contain(fragment);
    }
}