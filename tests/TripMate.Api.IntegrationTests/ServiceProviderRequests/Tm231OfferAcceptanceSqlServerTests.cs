using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.DirectPayment;
using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Stays;
using TripMate.Application.Features.Providers.CommissionStatements;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.ServiceProviderRequests;

/// <summary>
/// TM-231 plan E5 (spec §9 #4) on SQL Server, through HTTP with the Mock payment provider: a hotel contact is answered
/// with an offer, the traveler accepts it, pays, the stay is completed and the monthly statement bills the offer price.
/// </summary>
public sealed class Tm231OfferAcceptanceSqlServerTests
{
    private const string OfferPrice = "2500000";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ContactToOfferToPaymentToOutcome_EndsOnAStatementBasedOnTheOfferPrice()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        await ServicePaymentFlowHelpers.PrepareAsync(api, database, seed, "Full", null);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var hotel = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var outsider = api.CreateAuthenticatedClient(seed.OtherProviderId, UserRole.ServiceProvider);
        var inquiry = await ContactAsync(traveler, hotel, database, seed);

        // E1/E2: the provider answers; a stranger cannot, and the inquiry becomes Replied with the offer attached.
        var body = new { serviceId = seed.ServiceId, quantity = 1, totalPrice = decimal.Parse(OfferPrice), note = "Bao gồm bữa sáng" };
        (await outsider.PostAsJsonAsync($"/api/v1/provider/stay-inquiries/{inquiry.Id}/offers", body))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        var created = await hotel.PostAsJsonAsync($"/api/v1/provider/stay-inquiries/{inquiry.Id}/offers", body);
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var offer = (await created.Content.ReadFromJsonAsync<ServiceOfferView>())!;
        offer.Status.Should().Be(ServiceOffer.Open);
        offer.AmountDueOnline.Should().Be(2_500_000m);
        var detail = (await traveler.GetFromJsonAsync<StayInquiryView>($"/api/v1/traveler/stay-inquiries/{inquiry.Id}"))!;
        detail.Status.Should().Be(StayInquiry.Replied);
        detail.Offer!.Id.Should().Be(offer.Id);
        (await hotel.GetFromJsonAsync<StayInquiryView>($"/api/v1/provider/stay-inquiries/{inquiry.Id}"))!.Offer!.Id.Should().Be(offer.Id);

        // E3: only the inquiry's traveler accepts; repeating returns the same booking.
        using var stranger = api.CreateAuthenticatedClient(seed.OtherProviderId, UserRole.Traveler);
        (await stranger.PostAsync($"/api/v1/traveler/service-offers/{offer.Id}/accept", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var accepted = await traveler.PostAsync($"/api/v1/traveler/service-offers/{offer.Id}/accept", null);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        var receipt = (await accepted.Content.ReadFromJsonAsync<CommercialServiceSubmission>())!;
        receipt.Status.Should().Be(ServiceBooking.AwaitingPayment);
        receipt.EstimatedAmount.Should().Be(2_500_000m);
        var repeat = (await (await traveler.PostAsync($"/api/v1/traveler/service-offers/{offer.Id}/accept", null))
            .Content.ReadFromJsonAsync<CommercialServiceSubmission>())!;
        repeat.Id.Should().Be(receipt.Id);
        (await database.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM commercial.ServiceBookings;")).Should().Be(1);
        (await database.ExecuteScalarAsync<string>($"SELECT status FROM commercial.ServiceOffers WHERE offer_id = {offer.Id};"))
            .Should().Be(ServiceOffer.Accepted);
        (await database.ExecuteScalarAsync<long>($"SELECT service_booking_id FROM commercial.ServiceOffers WHERE offer_id = {offer.Id};"))
            .Should().Be(receipt.Id);
        (await database.ExecuteScalarAsync<long>($"SELECT offer_id FROM commercial.ServiceBookings WHERE service_booking_id = {receipt.Id};"))
            .Should().Be(offer.Id);
        // An accepted offer can no longer be withdrawn.
        (await hotel.PostAsync($"/api/v1/provider/service-offers/{offer.Id}/withdraw", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // The booking is a normal prepaid booking: the provider sees it, the traveler pays through the Mock link.
        var providerView = (await hotel.GetFromJsonAsync<ProviderRequestDetail>($"/api/v1/provider/service-booking-requests/{receipt.Id}"))!;
        providerView.Status.Should().Be(ServiceBooking.AwaitingPayment);
        providerView.EstimatedAmount.Should().Be(2_500_000m);
        (await traveler.PostAsync($"/api/v1/traveler/service-booking-requests/{receipt.Id}/payments", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var paid = await traveler.PostAsync($"/api/v1/traveler/service-booking-requests/{receipt.Id}/payments/mock-complete", null);
        paid.StatusCode.Should().Be(HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
        var confirmed = (await traveler.GetFromJsonAsync<TravelerServiceBooking>($"/api/v1/traveler/service-booking-requests/{receipt.Id}"))!;
        confirmed.Status.Should().Be(ServiceBooking.Confirmed);
        confirmed.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusPaid);
        confirmed.AmountPaid.Should().Be(2_500_000m);

        // SB-11: verify the old shortcut is blocked even when its outcome window is open.
        await database.ExecuteNonQueryAsync($"""
            UPDATE commercial.ServiceBookings
            SET start_datetime = DATEADD(hour, -36, SYSUTCDATETIME()), end_datetime = DATEADD(hour, 12, SYSUTCDATETIME())
            WHERE service_booking_id = {receipt.Id};
            """);
        var current = (await hotel.GetFromJsonAsync<ProviderRequestDetail>($"/api/v1/provider/service-booking-requests/{receipt.Id}"))!;
        using var outcome = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/provider/service-booking-requests/{receipt.Id}/outcome")
        {
            Content = JsonContent.Create(new { outcome = ServiceBooking.Completed, rowVersion = current.RowVersion }),
        };
        outcome.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await hotel.SendAsync(outcome)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        async Task RecordAsync(HttpClient client, string role, string action, string note)
        {
            var path = $"/api/v1/{role}/service-ops/{receipt.Id}";
            var view = (await client.GetFromJsonAsync<UseView[]>(path))!.Single();
            view.Actions.Should().Contain(action);
            var response = await client.PostAsJsonAsync(path, new UseChange(view.Version, action, note, 0));
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }

        await RecordAsync(hotel, "provider", "start", "Room 101, fully prepaid");
        await RecordAsync(traveler, "traveler", "receive", "");
        await RecordAsync(hotel, "provider", "finish", "Room returned intact");
        await RecordAsync(traveler, "traveler", "agree", "");
        var done = (await hotel.GetFromJsonAsync<ProviderRequestDetail>($"/api/v1/provider/service-booking-requests/{receipt.Id}"))!;
        done.Status.Should().Be(ServiceBooking.Completed);
        done.ActualAmount.Should().Be(2_500_000m);
        done.CommissionAmount.Should().Be(250_000m);

        // UC-81: the statement of that month bills the offer price.
        var outcomeAt = await database.ExecuteScalarAsync<DateTime>(
            $"SELECT outcome_at FROM commercial.ServiceBookings WHERE service_booking_id = {receipt.Id};");
        var period = DateTime.SpecifyKind(outcomeAt, DateTimeKind.Utc).AddHours(7).ToString("yyyy-MM");
        await using var db = database.CreateDbContext();
        var summary = await new CommissionStatementService(db).GenerateStatementsAsync(period);
        summary.GeneratedCount.Should().Be(1);
        var statement = await db.ServiceCommissionStatements.AsNoTracking().SingleAsync();
        statement.TotalActualAmount.Should().Be(2_500_000m);
        statement.CommissionAmount.Should().Be(250_000m);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ANewOfferReplacesTheOpenOne_AWithdrawnOrOverdueOfferCannotBeAccepted_AndTheJobExpiresOverdueOffers()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        await ServicePaymentFlowHelpers.PrepareAsync(api, database, seed, "PayAtVenue", null);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var hotel = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        var inquiry = await ContactAsync(traveler, hotel, database, seed);
        var path = $"/api/v1/provider/stay-inquiries/{inquiry.Id}/offers";

        var first = (await (await hotel.PostAsJsonAsync(path, new { serviceId = seed.ServiceId, quantity = 1, totalPrice = 2000000 }))
            .Content.ReadFromJsonAsync<ServiceOfferView>())!;
        var second = (await (await hotel.PostAsJsonAsync(path, new { serviceId = seed.ServiceId, quantity = 1, totalPrice = 1800000 }))
            .Content.ReadFromJsonAsync<ServiceOfferView>())!;

        (await database.ExecuteScalarAsync<string>($"SELECT status FROM commercial.ServiceOffers WHERE offer_id = {first.Id};"))
            .Should().Be(ServiceOffer.Withdrawn);
        (await traveler.PostAsync($"/api/v1/traveler/service-offers/{first.Id}/accept", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await hotel.PostAsJsonAsync(path, new { serviceId = seed.ServiceId, quantity = 1, totalPrice = 0 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await hotel.PostAsJsonAsync(path, new { serviceId = 99999999, quantity = 1, totalPrice = 1000000 }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // E5: the job expires an overdue open offer once; accepting it afterwards is refused.
        await database.ExecuteNonQueryAsync(
            $"UPDATE commercial.ServiceOffers SET expires_at = DATEADD(minute, -1, SYSUTCDATETIME()) WHERE offer_id = {second.Id};");
        using var scope = api.Services.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService<ServiceRequestLifecycleProcessor>();
        (await job.ProcessAsync(default)).Should().Be(1);
        (await job.ProcessAsync(default)).Should().Be(0);
        (await database.ExecuteScalarAsync<string>($"SELECT status FROM commercial.ServiceOffers WHERE offer_id = {second.Id};"))
            .Should().Be(ServiceOffer.Expired);
        var late = await traveler.PostAsync($"/api/v1/traveler/service-offers/{second.Id}/accept", null);
        late.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await late.Content.ReadAsStringAsync()).Should().Contain("ServiceOffer.Expired");
        (await traveler.GetFromJsonAsync<StayInquiryView>($"/api/v1/traveler/stay-inquiries/{inquiry.Id}"))!
            .Offer!.Status.Should().Be(ServiceOffer.Expired);
        (await database.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM dbo.Notifications WHERE user_id = {seed.TravelerId} AND type = 'StayOfferExpired';"))
            .Should().Be(1);
        (await database.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM commercial.ServiceBookings;")).Should().Be(0);
    }

    /// <summary>The provider opens the listing and the traveler contacts the hotel for a stay five days from now.</summary>
    private static async Task<StayInquiryView> ContactAsync(HttpClient traveler, HttpClient hotel, SqlServerTestDatabase database,
        ServiceProviderRequestSqlServerTests.Seed seed)
    {
        long poiId;
        await using (var db = database.CreateDbContext())
            poiId = await db.CommercialServices.Where(item => item.Id == seed.ServiceId).Select(item => item.PoiId!.Value).SingleAsync();
        (await hotel.PutAsJsonAsync($"/api/v1/provider/stay-listings/{poiId}",
            new { description = "Gần biển", published = true, acceptingRequests = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        var arrival = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7)).AddDays(5);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/traveler/stay-inquiries")
        {
            Content = JsonContent.Create(new StayInquiryBody(poiId, arrival, arrival.AddDays(2), 2, "Mai", "mai@example.test", "Tầng cao", null)),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await traveler.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<StayInquiryView>())!;
    }
}