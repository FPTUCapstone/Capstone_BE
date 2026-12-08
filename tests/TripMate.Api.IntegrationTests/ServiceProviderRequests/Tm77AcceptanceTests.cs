using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Stays;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Services;

using Xunit.Abstractions;

using DomainServiceProvider = TripMate.Domain.Entities.ServiceProvider;

namespace TripMate.Api.IntegrationTests.ServiceProviderRequests;

[Collection(nameof(TripMateApiFactory))]
public sealed class Tm77AcceptanceTests(ITestOutputHelper output)
{
    private const string Requests = "/api/v1/traveler/stay-inquiries";
    private const string ProviderRequests = "/api/v1/provider/stay-inquiries";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task SharedServiceCatalogPreservesSeparateBookingRulesAndTripHistory()
    {
        const string path = "/api/v1/traveler/service-booking-requests";
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false);
        await using var db = database.CreateDbContext();
        async Task<CommercialService> AddService(string category, string name, decimal price, string priceUnit)
        {
            var account = NewUser(category);
            account.Role = UserRole.ServiceProvider;
            db.Users.Add(account);
            await db.SaveChangesAsync();
            var provider = DomainServiceProvider.Create(name, category, DomainServiceProvider.StatusActive);
            provider.AssignAccount(account);
            var poiCategory = await db.PoiCategories.FirstOrDefaultAsync(item => item.Name == category)
                ?? PoiCategory.Create(category, null);
            var poi = PointOfInterest.Create(poiCategory, name, 16, 108, account.Id, seed.Now);
            db.ServiceProviders.Add(provider);
            db.PointsOfInterest.Add(poi);
            await db.SaveChangesAsync();
            db.ProviderPoiLinks.Add(ProviderPoiLink.Create(provider, poi));
            return CommercialService.Create(provider, category, name, price, priceUnit,
                CommercialService.AvailabilityAvailable, "VND", true, null, null, null, seed.Now, poiId: poi.Id);
        }

        var vehicle = await AddService(CommercialService.CategoryVehicle, "Motorbike", 150_000m, CommercialService.PriceUnitPerDay);
        var restaurant = await AddService(CommercialService.CategoryRestaurant, "Seafood table", 250_000m, CommercialService.PriceUnitPerPerson);
        var itinerary = Itinerary.CreateManual(seed.TravelerId, "Service route", Itinerary.DraftStatus, seed.Now);
        db.CommercialServices.AddRange(vehicle, restaurant);
        db.Itineraries.Add(itinerary);
        await db.SaveChangesAsync();
        var start = seed.Now.AddDays(1);
        db.ServiceAvailability.AddRange(
            new ServiceAvailability(vehicle.Id, start, 5),
            new ServiceAvailability(vehicle.Id, start.AddDays(1), 5),
            new ServiceAvailability(restaurant.Id, start, 10));
        await db.SaveChangesAsync();

        await using var factory = CreateApi(database, seed.Now);
        using var traveler = factory.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        async Task<HttpResponseMessage> Submit(SubmitServiceBookingBody body, Guid key)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", key.ToString());
            return await traveler.SendAsync(request);
        }

        var rental = new SubmitServiceBookingBody(vehicle.Id, start, 2, "Traveler", "+84 905-123-456",
            "traveler@example.test", ItineraryId: itinerary.Id, EndsAt: start.AddHours(25));
        var dining = rental with { ServiceId = restaurant.Id, Quantity = 3, EndsAt = start.AddMinutes(90) };
        (await Submit(rental with { EndsAt = start.AddMinutes(59) }, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Submit(dining with { EndsAt = start.AddMinutes(29) }, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var rentalKey = Guid.NewGuid();
        var rentalReceipt = await Read<CommercialServiceSubmission>(await Submit(rental, rentalKey));
        rentalReceipt.EstimatedAmount.Should().Be(600_000m);
        (await Read<CommercialServiceSubmission>(await Submit(rental, rentalKey))).Id.Should().Be(rentalReceipt.Id);
        (await Submit(rental with { EndsAt = start.AddHours(24) }, rentalKey)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var diningReceipt = await Read<CommercialServiceSubmission>(await Submit(dining, Guid.NewGuid()));
        diningReceipt.EstimatedAmount.Should().Be(750_000m);
        // TM-231 §12.2 B6: a second active request needs another start; the next day keeps it off the itinerary history.
        (await Submit(rental with { ItineraryId = null, EndsAt = null }, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.Conflict);
        await Read<CommercialServiceSubmission>(await Submit(
            rental with { ItineraryId = null, StartsAt = start.AddDays(1), EndsAt = null }, Guid.NewGuid()));

        var rentalHistory = await traveler.GetFromJsonAsync<TravelerServiceBooking[]>(
            $"{path}?category=Vehicle&itineraryId={itinerary.Id}");
        rentalHistory.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            rentalReceipt.Id,
            EndsAt = rental.EndsAt,
            ItineraryId = (long?)itinerary.Id
        });
        var diningHistory = await traveler.GetFromJsonAsync<TravelerServiceBooking[]>(
            $"{path}?category=Restaurant&itineraryId={itinerary.Id}");
        diningHistory.Should().ContainSingle().Which.Id.Should().Be(diningReceipt.Id);
        (await db.StayInquiries.CountAsync()).Should().Be(0);
        (await db.PaymentTransactions.CountAsync()).Should().Be(0);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task RetryCompetitionRejectionAndPermissionsKeepExactlyOneNotificationPerAction()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await using var db = database.CreateDbContext();
        var poi = await db.PointsOfInterest.SingleAsync();
        var stranger = NewUser("traveler-b");
        db.Users.Add(stranger);
        await db.SaveChangesAsync();
        var foreignTrip = Itinerary.CreateManual(stranger.Id, "Traveler B", Itinerary.DraftStatus, seed.Now);
        db.Itineraries.Add(foreignTrip);
        await db.SaveChangesAsync();
        await using var factory = CreateApi(database, seed.Now);
        using var traveler = factory.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var otherTraveler = factory.CreateAuthenticatedClient(stranger.Id, UserRole.Traveler);
        using var provider = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var otherProvider = factory.CreateAuthenticatedClient(seed.OtherProviderId, UserRole.ServiceProvider);
        using var guest = factory.CreateClient();
        var stayPath = $"/api/v1/stays/{poi.Id}";
        var listingPath = $"/api/v1/provider/stay-listings/{poi.Id}";
        var draft = Draft(poi.Id, seed.Now);
        var firstKey = Guid.NewGuid();
        var availability = await db.ServiceAvailability.CountAsync();
        var financialBookings = await db.ServiceBookings.CountAsync();
        var transactions = await db.PaymentTransactions.CountAsync();

        (await Send(guest, draft, firstKey)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Send(provider, draft, firstKey)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var closedResponse = await Send(traveler, draft, firstKey);
        closedResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await closedResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString()
            .Should().Be(StayInquiryHandler.FacilityClosedCode);
        (await provider.PutAsJsonAsync(listingPath, new { description = "Local acceptance", published = true, acceptingRequests = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await Send(traveler, draft with { ItineraryId = foreignTrip.Id }, firstKey)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Send(traveler, draft with { Guests = 0 }, firstKey)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(traveler, draft with { Departure = draft.Arrival }, firstKey)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(traveler, draft with { Contact = "   " }, firstKey)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(traveler, draft with { Note = new string('n', 1001) }, firstKey)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(traveler, draft, Guid.Empty)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var sends = await Task.WhenAll(Send(traveler, draft, firstKey), Send(traveler, draft, firstKey));
        var first = await Read<StayInquiryView>(sends[0]);
        (await Read<StayInquiryView>(sends[1])).Id.Should().Be(first.Id);
        (await Send(traveler, draft with { Guests = 3 }, firstKey)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await otherTraveler.GetAsync($"{Requests}/{first.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherTraveler.GetFromJsonAsync<StayInquiryView[]>(Requests)).Should().BeEmpty();
        (await otherProvider.GetAsync($"{ProviderRequests}/{first.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherProvider.PostAsJsonAsync($"{ProviderRequests}/{first.Id}/reply", new { reply = "Other", declined = false }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await provider.PutAsJsonAsync(listingPath, new { published = true, acceptingRequests = false })).StatusCode.Should().Be(HttpStatusCode.OK);
        var closed = await guest.GetFromJsonAsync<StayFacility>(stayPath);
        closed!.Published.Should().BeTrue();
        closed.AcceptingRequests.Should().BeFalse();
        (await Send(traveler, draft, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Read<StayInquiryView>(await Send(traveler, draft, firstKey))).Id.Should().Be(first.Id);

        var repliedPath = $"{ProviderRequests}/{first.Id}/reply";
        (await provider.PostAsJsonAsync(repliedPath, new { reply = " ", declined = true }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var decline = new { reply = "Không thể bố trí lưu trú.", declined = true };
        var replies = await Task.WhenAll(provider.PostAsJsonAsync(repliedPath, decline), provider.PostAsJsonAsync(repliedPath, decline));
        (await Read<StayInquiryView>(replies[0])).Status.Should().Be("Declined");
        (await Read<StayInquiryView>(replies[1])).Status.Should().Be("Declined");
        (await provider.PostAsJsonAsync(repliedPath, new { reply = "Phản hồi khác", declined = false }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        var saved = await traveler.GetFromJsonAsync<StayInquiryView>($"{Requests}/{first.Id}");
        saved!.Status.Should().Be("Declined");
        saved.Reply.Should().Be(decline.reply);

        var notices = await db.Notifications.Where(n => n.RelatedEntityType == "StayInquiry" && n.RelatedEntityId == first.Id).ToListAsync();
        notices.Select(n => (n.UserId, n.Type)).Should().BeEquivalentTo(
            new[] { (seed.ActorId, "StayInquirySent"), (seed.TravelerId, "StayInquiryResponded") });
        var responseNotice = notices.Single(n => n.UserId == seed.TravelerId);
        (await otherTraveler.PostAsync($"/api/v1/notifications/{responseNotice.Id}/read", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await traveler.PostAsync($"/api/v1/notifications/{responseNotice.Id}/read", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await db.StayInquiries.CountAsync()).Should().Be(1);
        (await db.ServiceAvailability.CountAsync()).Should().Be(availability);
        (await db.ServiceBookings.CountAsync()).Should().Be(financialBookings);
        (await db.PaymentTransactions.CountAsync()).Should().Be(transactions);
        output.WriteLine("Concurrent send + decline retry: one inquiry, one provider notice, one traveler notice; no service/payment records added.");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task CompetingOwnershipApprovalsLeaveExactlyOneOperator()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await using var db = database.CreateDbContext();
        var link = await db.ProviderPoiLinks.SingleAsync();
        var poiId = link.PointOfInterestId;
        db.ProviderPoiLinks.Remove(link);
        var first = await db.Users.SingleAsync(i => i.Id == seed.TravelerId);
        first.EmailVerifiedAtUtc = seed.Now;
        var second = NewUser("rep-b");
        second.EmailVerifiedAtUtc = seed.Now;
        var staff = NewUser("staff");
        staff.Role = UserRole.Staff;
        db.Users.AddRange(second, staff);
        await db.SaveChangesAsync();
        await using var factory = CreateApi(database, seed.Now);
        using var a = factory.CreateAuthenticatedClient(first.Id, UserRole.Traveler);
        using var b = factory.CreateAuthenticatedClient(second.Id, UserRole.Traveler);
        using var reviewer = factory.CreateAuthenticatedClient(staff.Id, UserRole.Staff);
        const string claims = "/api/v1/stays/ownership-claims";
        var request = new { poiId, evidence = "Synthetic authorization proof" };
        var claimA = await Read<StayOwnershipView>(await a.PostAsJsonAsync(claims, request));
        (await Read<StayOwnershipView>(await a.PostAsJsonAsync(claims, request))).Id.Should().Be(claimA.Id);
        var claimB = await Read<StayOwnershipView>(await b.PostAsJsonAsync(claims, request));
        (await a.GetFromJsonAsync<StayOwnershipView[]>(claims)).Should().ContainSingle(i => i.Id == claimA.Id);
        (await b.GetFromJsonAsync<StayOwnershipView[]>($"{claims}?poiId={poiId}")).Should().ContainSingle(i => i.Id == claimB.Id);
        (await a.GetFromJsonAsync<StayOwnershipView[]>($"{claims}?poiId={long.MaxValue}")).Should().BeEmpty();
        const string review = "/api/v1/admin/stay-ownership-claims";
        var approve = new { approved = true, note = "Synthetic Staff verification" };
        var outcomes = await Task.WhenAll(
            reviewer.PostAsJsonAsync($"{review}/{claimA.Id}/review", approve),
            reviewer.PostAsJsonAsync($"{review}/{claimB.Id}/review", approve));
        outcomes.Select(result => result.StatusCode).Should().BeEquivalentTo(
            new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        var owner = await db.ProviderPoiLinks.AsNoTracking().Where(i => i.PointOfInterestId == poiId)
            .Select(i => i.Provider.UserId).SingleAsync();
        owner.Should().BeOneOf(first.Id, second.Id);
        (await db.StayOwnershipClaims.CountAsync(i => i.Status == StayOwnershipClaim.Approved)).Should().Be(1);
        var loser = owner == first.Id ? claimB : claimA;
        (await reviewer.PostAsJsonAsync($"{review}/{loser.Id}/review", new { approved = false, note = "Duplicate claim" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        output.WriteLine("Concurrent Staff approval: one approved claim, one conflict, one POI owner; rejected duplicate can be closed.");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task StayInquiriesFollowOwnedVersionsAndKeepOriginalItinerary()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await using var db = database.CreateDbContext();
        var poi = await db.PointsOfInterest.SingleAsync();
        var plan = SchedulingRequest.Create(seed.TravelerId, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength),
            seed.Now.AddDays(1), "Asia/Ho_Chi_Minh", 16m, 108m, 16m, 108m, null, true, 480,
            TransportMode.Motorbike, 10m, 800_000m, "[]", RestPreference.None, seed.Now);
        var generation = Guid.NewGuid();
        plan.ClaimGeneration(generation, seed.Now.AddMinutes(1), seed.Now);
        plan.CompleteGeneration(generation, seed.Now);
        var old = Itinerary.CreateCspGenerated(plan, "Version 1", seed.Now.AddDays(1), seed.Now.AddDays(1).AddHours(4));
        db.SchedulingRequests.Add(plan);
        db.Itineraries.Add(old);
        await db.SaveChangesAsync();
        await using var factory = CreateApi(database, seed.Now);
        using var traveler = factory.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        (await provider.PutAsJsonAsync($"/api/v1/provider/stay-listings/{poi.Id}", new { published = true, acceptingRequests = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var request = await Read<StayInquiryView>(await Send(traveler, Draft(poi.Id, seed.Now) with { ItineraryId = old.Id }, Guid.NewGuid()));
        (await db.Itineraries.CountAsync()).Should().Be(1, "sending a request must not create or change the itinerary");
        var successor = Itinerary.CreateCspGenerated(plan, "Version 2", seed.Now.AddDays(1), seed.Now.AddDays(1).AddHours(4), version: 2);
        var manual = Itinerary.CreateManual(seed.TravelerId, "Manual itinerary", Itinerary.DraftStatus, seed.Now);
        var anotherManual = Itinerary.CreateManual(seed.TravelerId, "Another manual itinerary", Itinerary.DraftStatus, seed.Now);
        var stranger = NewUser("another-traveler");
        db.Users.Add(stranger);
        db.Itineraries.AddRange(successor, manual, anotherManual);
        await db.SaveChangesAsync();
        using var otherTraveler = factory.CreateAuthenticatedClient(stranger.Id, UserRole.Traveler);
        var draft = Draft(poi.Id, seed.Now);
        var fromSuccessor = await Read<StayInquiryView>(await Send(traveler, draft with { ItineraryId = successor.Id }, Guid.NewGuid()));
        var fromManual = await Read<StayInquiryView>(await Send(traveler, draft with { ItineraryId = manual.Id }, Guid.NewGuid()));
        await Send(traveler, draft, Guid.NewGuid());
        foreach (var version in new[] { old, successor })
        {
            var views = await traveler.GetFromJsonAsync<StayInquiryView[]>($"{Requests}?itineraryId={version.Id}");
            views!.Select(item => (item.Id, item.ItineraryId)).Should().BeEquivalentTo(
                new[] { (request.Id, (long?)old.Id), (fromSuccessor.Id, (long?)successor.Id) });
        }

        (await traveler.GetFromJsonAsync<StayInquiryView[]>($"{Requests}?itineraryId={manual.Id}"))!
            .Should().ContainSingle(item => item.Id == fromManual.Id);
        (await traveler.GetFromJsonAsync<StayInquiryView[]>($"{Requests}?itineraryId={anotherManual.Id}"))!
            .Should().BeEmpty();
        (await otherTraveler.GetAsync($"{Requests}?itineraryId={successor.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await traveler.GetAsync($"{Requests}?itineraryId={long.MaxValue}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task StayContactRequiresAValidEmailOrPhone()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await using var db = database.CreateDbContext();
        var poi = await db.PointsOfInterest.SingleAsync();
        await using var factory = CreateApi(database, seed.Now);
        using var traveler = factory.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        (await provider.PutAsJsonAsync($"/api/v1/provider/stay-listings/{poi.Id}", new { published = true, acceptingRequests = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var draft = Draft(poi.Id, seed.Now);
        foreach (var malformed in new[] { "abc", "traveler@", "traveler@example", "first last@example.test", "+..", "123456", "1234567890123456" })
        {
            var response = await Send(traveler, draft with { Contact = malformed }, Guid.NewGuid());
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the contact channel {0} is invalid", malformed);
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString()
                .Should().Be(StayInquiryHandler.InvalidContactCode);
        }
        (await db.StayInquiries.CountAsync()).Should().Be(0);
        foreach (var valid in new[] { " guest+stay@example.test ", " +84 (90) 123-4567 ", "1234567", "+123456789012345" })
        {
            var response = await Read<StayInquiryView>(await Send(traveler, draft with { Contact = valid }, Guid.NewGuid()));
            response.Contact.Should().Be(valid.Trim());
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task StayStatusFilterUsesFullHistoryBeforeCursorPagination()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await using var db = database.CreateDbContext();
        var poi = await db.PointsOfInterest.SingleAsync();
        var draft = Draft(poi.Id, seed.Now);
        var oldest = Add();
        oldest.TryReply(true, "Unavailable");
        var newer = Add();
        newer.TryReply(true, "Unavailable");
        for (var i = 0; i < 30; i++) Add();
        await db.SaveChangesAsync();
        await using var factory = CreateApi(database, seed.Now);
        using var traveler = factory.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);

        using var provider = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var otherProvider = factory.CreateAuthenticatedClient(seed.OtherProviderId, UserRole.ServiceProvider);

        await VerifyHistory(traveler, Requests);
        await VerifyHistory(provider, ProviderRequests);
        (await otherProvider.GetFromJsonAsync<StayInquiryView[]>($"{ProviderRequests}?status=Declined"))!.Should().BeEmpty();

        async Task VerifyHistory(HttpClient client, string path)
        {
            (await client.GetFromJsonAsync<StayInquiryView[]>(path))!.Should().HaveCount(30)
                .And.OnlyContain(item => item.Status == StayInquiry.Sent);
            (await client.GetFromJsonAsync<StayInquiryView[]>($"{path}?status=Declined"))!.Select(item => item.Id)
                .Should().Equal(newer.Id, oldest.Id);
            (await client.GetFromJsonAsync<StayInquiryView[]>($"{path}?status=Declined&beforeId={newer.Id}"))!
                .Should().ContainSingle(item => item.Id == oldest.Id);
            (await client.GetAsync($"{path}?status=Pending")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        StayInquiry Add()
        {
            var inquiry = new StayInquiry(poi.Id, seed.TravelerId, null, draft.Arrival, draft.Departure,
                draft.Guests, draft.ContactName!, draft.Contact!, null, Guid.NewGuid(), new string('a', 64), seed.Now);
            db.StayInquiries.Add(inquiry);
            return inquiry;
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task InquiryStartPointEligibilityKeepsMissingCoordinatesOutOfThePlanner()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await using var db = database.CreateDbContext();
        var hotel = await db.PointsOfInterest.Include(poi => poi.Category).SingleAsync();
        var noCoordinates = PointOfInterest.Create(hotel.Category, "Missing coordinates", 0m, 0m, seed.ActorId, seed.Now);
        var unpublished = PointOfInterest.Create(hotel.Category, "Unpublished hotel", 17m, 108m, seed.ActorId, seed.Now);
        db.PointsOfInterest.AddRange(noCoordinates, unpublished);
        await db.SaveChangesAsync();
        db.StayListings.Add(new StayListing(unpublished.Id));
        var regular = Add(hotel.Id);
        var unroutable = Add(noCoordinates.Id);
        var inaccessible = Add(unpublished.Id);
        await db.SaveChangesAsync();
        await using var factory = CreateApi(database, seed.Now);
        using var traveler = factory.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        var first = await traveler.GetFromJsonAsync<JsonElement>($"{Requests}/{regular.Id}");
        var second = await traveler.GetFromJsonAsync<JsonElement>($"{Requests}/{unroutable.Id}");
        var third = await traveler.GetFromJsonAsync<JsonElement>($"{Requests}/{inaccessible.Id}");
        first.GetProperty("canUseStartPoint").GetBoolean().Should().BeTrue();
        second.GetProperty("canUseStartPoint").GetBoolean().Should().BeFalse();
        third.GetProperty("canUseStartPoint").GetBoolean().Should().BeFalse();

        StayInquiry Add(long poiId)
        {
            var draft = Draft(poiId, seed.Now);
            var inquiry = new StayInquiry(poiId, seed.TravelerId, null, draft.Arrival, draft.Departure,
                draft.Guests, draft.ContactName!, draft.Contact!, null, Guid.NewGuid(), new string('a', 64), seed.Now);
            db.StayInquiries.Add(inquiry);
            return inquiry;
        }
    }

    [Tm77CrossPlatformFact]
    [Trait("Category", "CrossPlatformAcceptance")]
    public async Task CrossPlatformWebAndMobileShareTheSameRequests()
    {
        var script = Environment.GetEnvironmentVariable("TM77_WEB_RUNNER");
        var mobileRoot = Environment.GetEnvironmentVariable("TM77_MOBILE_ROOT");
        if (string.IsNullOrWhiteSpace(script) || string.IsNullOrWhiteSpace(mobileRoot))
            throw new InvalidOperationException("Cross-platform runner paths are required.");

        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await using var db = database.CreateDbContext();
        var traveler = await db.Users.SingleAsync(u => u.Id == seed.TravelerId);
        var provider = await db.Users.SingleAsync(u => u.Id == seed.ActorId);
        var poi = await db.PointsOfInterest.SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var password = Guid.NewGuid().ToString("N") + "Aa1!";
        traveler.PasswordHash = provider.PasswordHash = new PasswordHasherService().Hash(password);
        traveler.EmailVerifiedAtUtc = provider.EmailVerifiedAtUtc = now;
        var fixtureTrip = Itinerary.CreateManual(traveler.Id, "TM77 acceptance", Itinerary.DraftStatus, now);
        db.Itineraries.Add(fixtureTrip);
        await db.SaveChangesAsync();
        var listing = new StayListing(poi.Id);
        listing.Update("Synthetic data for local acceptance", true, true);
        db.StayListings.Add(listing);
        await db.SaveChangesAsync();

        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer, database.ConnectionString,
            environmentName: "Development", dateTimeProviderFactory: _ => new FixedClock(now));
        factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var host = factory.CreateDefaultClient();
        using var scope = factory.Services.CreateScope();
        var token = scope.ServiceProvider.GetRequiredService<IJwtTokenService>().GenerateAccessToken(traveler).Token;
        var date = Draft(poi.Id, now);
        var input = JsonSerializer.Serialize(new
        {
            origin = host.BaseAddress!.GetLeftPart(UriPartial.Authority),
            poiId = poi.Id,
            itineraryId = fixtureTrip.Id,
            name = poi.Name,
            travelerEmail = traveler.Email,
            providerEmail = provider.Email,
            password,
            token,
            mobileRoot,
            date.Arrival,
            date.Departure,
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var info = new ProcessStartInfo("node")
        {
            WorkingDirectory = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(script)!, "..")),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.ArgumentList.Add(script);
        using var process = Process.Start(info)!;
        try
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            await process.WaitForExitAsync(timeout.Token);
            output.WriteLine(await stdout);
            process.ExitCode.Should().Be(0, await stderr);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        var all = await db.StayInquiries.AsNoTracking().OrderBy(i => i.Id).ToListAsync();
        all.Should().HaveCount(2);
        all.Select(i => i.ItineraryId).Should().AllBeEquivalentTo(fixtureTrip.Id);
        all.Select(i => i.Status).Should().BeEquivalentTo(new[] { "Replied", "Declined" });
        var notices = await db.Notifications.Where(n => n.RelatedEntityType == "StayInquiry").ToListAsync();
        notices.Count(n => n.UserId == seed.ActorId && n.Type == "StayInquirySent").Should().Be(2);
        notices.Count(n => n.UserId == seed.TravelerId && n.Type == "StayInquiryResponded").Should().Be(2);
        (await db.ServiceBookings.CountAsync()).Should().Be(1);
    }

    private static TripMateApiFactory CreateApi(SqlServerTestDatabase database, DateTimeOffset time) =>
        new(sqlServerConnectionString: database.ConnectionString, dateTimeProviderFactory: _ => new FixedClock(time));

    private static StayInquiryBody Draft(long poiId, DateTimeOffset now)
    {
        var arrival = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime).AddDays(2);
        return new StayInquiryBody(poiId, arrival, arrival.AddDays(2), 2, "Traveler Test", "traveler@example.test", null, null);
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, StayInquiryBody draft, Guid key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Requests) { Content = JsonContent.Create(draft) };
        request.Headers.Add("Idempotency-Key", key.ToString());
        return await client.SendAsync(request);
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static User NewUser(string label) => new()
    {
        Role = UserRole.Traveler,
        Status = AccountStatus.Active,
        FullName = label,
        Email = $"{label}@example.test",
        CreatedAtUtc = DateTimeOffset.UtcNow,
        UpdatedAtUtc = DateTimeOffset.UtcNow,
    };

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => now;
    }
}

internal sealed class Tm77CrossPlatformFactAttribute : FactAttribute
{
    public Tm77CrossPlatformFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TM77_WEB_RUNNER")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TM77_MOBILE_ROOT")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerTestDatabase.ConnectionStringEnvironmentVariable)))
            Skip = "Requires the local SQL Server connection and the TM-77 cross-platform runner paths.";
    }
}