using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Media;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Uat;

/// <summary>
/// Automated HTTP API UAT coverage for Report 5 pending verification scenarios across
/// UC-01, UC-02, UC-03, UC-18, UC-30, UC-31, UC-44, UC-45, UC-64, UC-68, UC-69, UC-81, UC-82, and UC-83.
/// </summary>
public sealed class Report5PendingUatIntegrationTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 20, 4, 0, 0, TimeSpan.Zero);

    private sealed class NoOpServiceProviderRequestLock : IServiceProviderRequestLock
    {
        public Task AcquireOperationAsync(long actorUserId, Guid key, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AcquireBookingAsync(long bookingId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AcquireAvailabilityAsync(long serviceId, DateTimeOffset startsAt, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static TripMateApiFactory CreateFactory() => new(
        configureTestServices: services =>
        {
            services.RemoveAll<IServiceProviderRequestLock>();
            services.AddScoped<IServiceProviderRequestLock, NoOpServiceProviderRequestLock>();
        });

    private static async Task<User> SeedUserAsync(
        TripMateApiFactory factory,
        long id,
        UserRole role,
        AccountStatus status = AccountStatus.Active)
    {
        return await factory.WithDbContextAsync(async db =>
        {
            var user = new User
            {
                Id = id,
                Email = $"uat-{role.ToString().ToLowerInvariant()}-{id}@tripmate.test",
                FullName = $"UAT {role} {id}",
                Role = role,
                Status = status,
                CreatedAtUtc = FixedNow,
                UpdatedAtUtc = FixedNow,
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return user;
        });
    }

    private static async Task<User> SeedEligibleOperatorAsync(TripMateApiFactory factory, long id)
    {
        var user = await SeedUserAsync(factory, id, UserRole.TourOperator, AccountStatus.Active);
        await factory.WithDbContextAsync(async db =>
        {
            db.OperatorProfiles.Add(new OperatorProfile
            {
                UserId = id,
                CompanyName = $"UAT Operator {id}",
                TaxCode = $"0101234{id:D3}",
                BusinessLicenseNo = $"LIC-UAT-{id:D4}",
                ContactPhone = "0901234567",
                ApprovalStatus = OperatorApprovalStatus.Approved,
                CommissionRate = 10m,
            });
            db.OperatorContractLegacyExemptions.Add(
                OperatorContractLegacyExemption.Create(id, FixedNow, "UAT workspace eligibility"));
            await db.SaveChangesAsync();
            return true;
        });
        return user;
    }

    private static async Task<(long ServiceId, DateTimeOffset PublishedSlot, DateTimeOffset UnpublishedSlot)> SeedCommercialServiceAsync(
        TripMateApiFactory factory,
        long providerUserId,
        int publishedQty = 2)
    {
        var providerUser = await SeedUserAsync(factory, providerUserId, UserRole.ServiceProvider, AccountStatus.Active);
        return await factory.WithDbContextAsync(async db =>
        {
            var category = PoiCategory.Create("Rental", null);
            db.PoiCategories.Add(category);
            await db.SaveChangesAsync();

            var poi = PointOfInterest.Create(category, "UAT Bike Hub", 16.0544m, 108.2022m, providerUser.Id, FixedNow);
            db.PointsOfInterest.Add(poi);
            await db.SaveChangesAsync();

            var provider = TripMate.Domain.Entities.ServiceProvider.Create(
                "UAT Mobility Co", CommercialService.CategoryVehicle,
                TripMate.Domain.Entities.ServiceProvider.StatusActive, "provider@tripmate.test", "0905123456");
            var trackedUser = await db.Users.SingleAsync(u => u.Id == providerUser.Id);
            provider.AssignAccount(trackedUser);
            db.ServiceProviders.Add(provider);
            await db.SaveChangesAsync();

            db.ProviderPoiLinks.Add(ProviderPoiLink.Create(provider, poi));
            var service = CommercialService.Create(
                provider,
                CommercialService.CategoryVehicle,
                "Motorbike Daily Rental",
                150_000m,
                CommercialService.PriceUnitPerDay,
                CommercialService.AvailabilityAvailable,
                "VND",
                priceIncludesTax: true,
                refundableDepositAmount: 0m,
                coverImageUrl: null,
                attributesJson: null,
                lastUpdatedAtUtc: FixedNow,
                poiId: poi.Id,
                capacity: 5);
            db.CommercialServices.Add(service);
            await db.SaveChangesAsync();

            var publishedSlot = DateTimeOffset.UtcNow.AddDays(5).Date.AddHours(9);
            var publishedSlotOffset = new DateTimeOffset(publishedSlot, TimeSpan.Zero);
            var unpublishedSlotOffset = publishedSlotOffset.AddDays(1);
            db.ServiceAvailability.Add(new ServiceAvailability(service.Id, publishedSlotOffset, publishedQty));
            await db.SaveChangesAsync();

            return (service.Id, publishedSlotOffset, unpublishedSlotOffset);
        });
    }

    // [01] UC-01 F1-TC2: Register traveler with required fields left empty -> 400
    [Fact]
    public async Task Uc01_RegisterTraveler_EmptyRequiredFields_ReturnsBadRequest()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "uat-firebase-id-token");

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = "",
            password = "",
            fullName = "",
            phoneNumber = (string?)null,
            acceptedTerms = false,
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // [02] UC-01 F1-TC3: Register traveler with invalid email format -> 400
    [Fact]
    public async Task Uc01_RegisterTraveler_InvalidEmailFormat_ReturnsBadRequest()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "uat-firebase-id-token");

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = "invalid-email-format",
            password = "StrongPassword1!",
            fullName = "Valid Traveler",
            phoneNumber = "0901234567",
            acceptedTerms = true,
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // [03] UC-02 F2-TC3: Register Tour Operator with invalid email and weak password -> 400 with MSG02 & MSG05
    [Fact]
    public async Task Uc02_RegisterOperator_InvalidEmailAndWeakPassword_ReturnsValidationCodes()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var form = new MultipartFormDataContent
        {
            { new StringContent("uat-firebase-token"), "firebaseIdToken" },
            { new StringContent("bad-operator-email"), "email" },
            { new StringContent("weak"), "password" },
            { new StringContent("weak"), "confirmPassword" },
            { new StringContent("Da Nang Tours Co"), "companyName" },
            { new StringContent("LIC-2026-0001"), "businessLicenseNo" },
            { new StringContent("0101234567"), "taxCode" },
            { new StringContent("Nguyen Van A"), "contactPerson" },
            { new StringContent("true"), "acceptTerms" },
        };

        var response = await client.PostAsync("/api/v1/auth/register/operator", form);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors");
        errors.GetProperty("email").EnumerateArray().Select(e => e.GetString()).Should().Contain("MSG02");
        errors.GetProperty("password").EnumerateArray().Select(e => e.GetString()).Should().Contain("MSG05");
    }

    // [04] UC-03 F3-TC11: Resubmit Tour Operator application with unsupported file signature -> 400 MSG158
    [Fact]
    public async Task Uc03_ResubmitOperatorApplication_UnsupportedFileSignature_ReturnsMsg158()
    {
        await using var factory = CreateFactory();
        await SeedUserAsync(factory, 201, UserRole.TourOperator);
        using var client = factory.CreateAuthenticatedClient(201, UserRole.TourOperator);

        using var form = new MultipartFormDataContent
        {
            { new StringContent("Da Nang Tours Co"), "companyName" },
            { new StringContent("LIC-2026-0002"), "businessLicenseNo" },
            { new StringContent("0101234568"), "taxCode" },
            { new StringContent("Nguyen Van B"), "contactPerson" },
        };
        var fakeExe = new ByteArrayContent(Encoding.ASCII.GetBytes("MZ-not-a-pdf-or-image"));
        fakeExe.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fakeExe, "businessLicenseDocument", "malware.exe");

        var response = await client.PutAsync("/api/v1/operator/application/resubmit", form);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        body.Should().Contain("MSG158");
    }

    // [09] UC-18 F2-TC6: Generating & regenerating group invitation does not create any GroupMember rows
    [Fact]
    public async Task Uc18_GenerateAndRegenerateInvitation_DoesNotCreateMembership()
    {
        await using var factory = CreateFactory();
        var host = await SeedUserAsync(factory, 301, UserRole.Traveler);
        long groupId = await factory.WithDbContextAsync(async db =>
        {
            var group = TravelGroup.Create(itineraryId: 501, hostUserId: host.Id, name: "Hoi An Friends", createdAtUtc: FixedNow);
            db.TravelGroups.Add(group);
            await db.SaveChangesAsync();
            db.GroupMembers.Add(GroupMember.CreateHost(group, host.Id, FixedNow));
            await db.SaveChangesAsync();
            return group.Id;
        });

        using var client = factory.CreateAuthenticatedClient(host.Id, UserRole.Traveler);

        using var createReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/travel-groups/{groupId}/invitation");
        createReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var createResp = await client.SendAsync(createReq);
        createResp.StatusCode.Should().Be(HttpStatusCode.OK);

        using var regenReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/travel-groups/{groupId}/invitation/regenerate");
        regenReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var regenResp = await client.SendAsync(regenReq);
        regenResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var memberCount = await factory.WithDbContextAsync(db =>
            db.GroupMembers.CountAsync(m => m.GroupId == groupId));
        memberCount.Should().Be(1);
    }

    // [14] UC-30 F7-TC9: Reject reversed or >90-day availability lookup with 400
    [Fact]
    public async Task Uc30_AvailabilityLookup_ReversedOrOver90Days_ReturnsBadRequest()
    {
        await using var factory = CreateFactory();
        var (serviceId, _, _) = await SeedCommercialServiceAsync(factory, 401);
        using var client = factory.CreateClient();

        var from = Uri.EscapeDataString("2026-12-10T00:00:00Z");
        var reversedTo = Uri.EscapeDataString("2026-12-05T00:00:00Z");
        var over90To = Uri.EscapeDataString("2027-04-01T00:00:00Z");

        var reversedResp = await client.GetAsync($"/api/v1/commercial-services/{serviceId}/availability?from={from}&to={reversedTo}");
        var over90Resp = await client.GetAsync($"/api/v1/commercial-services/{serviceId}/availability?from={from}&to={over90To}");

        reversedResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        over90Resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // [15] UC-31 F8-TC8: Reject unpublished slot (409 MSG70) & quantity exceeding availability (409 MSG71)
    [Fact]
    public async Task Uc31_BookCommercialService_UnpublishedSlotAndOverCapacity_ReturnsMsg70AndMsg71()
    {
        await using var factory = CreateFactory();
        var (serviceId, publishedSlot, unpublishedSlot) = await SeedCommercialServiceAsync(factory, 411, publishedQty: 2);
        var traveler = await SeedUserAsync(factory, 412, UserRole.Traveler);
        using var client = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);

        using var unpublishedReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/traveler/service-booking-requests")
        {
            Content = JsonContent.Create(new SubmitServiceBookingBody(
                serviceId, unpublishedSlot, 1, "Traveler One", "0901234567", "traveler@tripmate.test")),
        };
        unpublishedReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var unpublishedResp = await client.SendAsync(unpublishedReq);
        var unpublishedBody = await unpublishedResp.Content.ReadAsStringAsync();

        unpublishedResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        unpublishedBody.Should().Contain(CommercialServiceBookingHandler.SlotUnavailable);

        using var overCapReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/traveler/service-booking-requests")
        {
            Content = JsonContent.Create(new SubmitServiceBookingBody(
                serviceId, publishedSlot, 5, "Traveler One", "0901234567", "traveler@tripmate.test")),
        };
        overCapReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var overCapResp = await client.SendAsync(overCapReq);
        var overCapBody = await overCapResp.Content.ReadAsStringAsync();

        overCapResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        overCapBody.Should().Contain(CommercialServiceBookingHandler.QuantityUnavailable);
    }

    // [16] UC-31 F8-TC9: Validate mandatory contact fields / email / quantity (400) & foreign itineraryId (404)
    [Fact]
    public async Task Uc31_BookCommercialService_InvalidContactReturns400_AndForeignItineraryReturns404()
    {
        await using var factory = CreateFactory();
        var (serviceId, publishedSlot, _) = await SeedCommercialServiceAsync(factory, 421, publishedQty: 3);
        var traveler = await SeedUserAsync(factory, 422, UserRole.Traveler);
        using var client = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);

        using var invalidContactReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/traveler/service-booking-requests")
        {
            Content = JsonContent.Create(new SubmitServiceBookingBody(
                serviceId, publishedSlot, 0, "", "invalid-phone", "bad-email")),
        };
        invalidContactReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var invalidContactResp = await client.SendAsync(invalidContactReq);
        invalidContactResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var foreignItineraryReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/traveler/service-booking-requests")
        {
            Content = JsonContent.Create(new SubmitServiceBookingBody(
                serviceId, publishedSlot, 1, "Traveler Two", "0901234567", "traveler2@tripmate.test", null, ItineraryId: 99999)),
        };
        foreignItineraryReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var foreignItineraryResp = await client.SendAsync(foreignItineraryReq);
        foreignItineraryResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // [17] UC-31 F8-TC10: Reject anonymous (401), TourOperator (403), and inactive Traveler (403)
    [Fact]
    public async Task Uc31_BookCommercialService_AuthorizationMatrix_Enforces401And403()
    {
        await using var factory = CreateFactory();
        var (serviceId, publishedSlot, _) = await SeedCommercialServiceAsync(factory, 431, publishedQty: 3);
        var suspendedTraveler = await SeedUserAsync(factory, 432, UserRole.Traveler, AccountStatus.Inactive);
        var operatorUser = await SeedUserAsync(factory, 433, UserRole.TourOperator, AccountStatus.Active);

        var payload = new SubmitServiceBookingBody(
            serviceId, publishedSlot, 1, "Test User", "0901234567", "test@tripmate.test");

        using var anonClient = factory.CreateClient();
        using var anonReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/traveler/service-booking-requests") { Content = JsonContent.Create(payload) };
        anonReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await anonClient.SendAsync(anonReq)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var opClient = factory.CreateAuthenticatedClient(operatorUser.Id, UserRole.TourOperator);
        using var opReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/traveler/service-booking-requests") { Content = JsonContent.Create(payload) };
        opReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await opClient.SendAsync(opReq)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var inactiveClient = factory.CreateAuthenticatedClient(suspendedTraveler.Id, UserRole.Traveler);
        using var inactiveReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/traveler/service-booking-requests") { Content = JsonContent.Create(payload) };
        inactiveReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await inactiveClient.SendAsync(inactiveReq)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // [26] UC-44 F11-TC8: HTTP-level auth, role, and contract-signed policy on /api/v1/operator/revenue/report and /tours
    [Fact]
    public async Task Uc44_OperatorRevenueEndpoints_EnforceAuthRoleAndContractPolicy()
    {
        await using var factory = CreateFactory();
        var eligibleOperator = await SeedEligibleOperatorAsync(factory, 501);
        var unsignedOperator = await SeedUserAsync(factory, 502, UserRole.TourOperator);
        var traveler = await SeedUserAsync(factory, 503, UserRole.Traveler);

        using var anonClient = factory.CreateClient();
        (await anonClient.GetAsync("/api/v1/operator/revenue/tours")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var travelerClient = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);
        (await travelerClient.GetAsync("/api/v1/operator/revenue/tours")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var unsignedClient = factory.CreateAuthenticatedClient(unsignedOperator.Id, UserRole.TourOperator);
        (await unsignedClient.GetAsync("/api/v1/operator/revenue/tours")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var opClient = factory.CreateAuthenticatedClient(eligibleOperator.Id, UserRole.TourOperator);
        (await opClient.GetAsync("/api/v1/operator/revenue/tours")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await opClient.GetAsync("/api/v1/operator/revenue/report?startDate=2026-09-01&endDate=2026-09-30&granularity=monthly"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // [29] UC-45 F12-TC10: HTTP-level integration for OperatorRevenueExportsController
    [Fact]
    public async Task Uc45_OperatorRevenueExports_EnforcesAuthAndReturnsHistoryForEligibleOperator()
    {
        await using var factory = CreateFactory();
        var eligibleOperator = await SeedEligibleOperatorAsync(factory, 511);
        var traveler = await SeedUserAsync(factory, 512, UserRole.Traveler);

        using var anonClient = factory.CreateClient();
        (await anonClient.GetAsync("/api/v1/operator/revenue/exports")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var travelerClient = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);
        (await travelerClient.GetAsync("/api/v1/operator/revenue/exports")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var opClient = factory.CreateAuthenticatedClient(eligibleOperator.Id, UserRole.TourOperator);
        var historyResp = await opClient.GetAsync("/api/v1/operator/revenue/exports");
        historyResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Non-xlsx format is rejected deterministically via HTTP endpoint.
        var badFormatResp = await opClient.PostAsJsonAsync("/api/v1/operator/revenue/exports", new
        {
            startDate = "2026-09-01",
            endDate = "2026-09-30",
            granularity = "monthly",
            tourId = (long?)null,
            format = "pdf",
            scope = "Summary",
        });
        badFormatResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // [33] UC-64 F5-TC9: Audit log query with non-matching criteria returns 200 empty page
    [Fact]
    public async Task Uc64_AdminAuditLogs_NoMatchingCriteria_ReturnsEmptyPage()
    {
        await using var factory = CreateFactory();
        var admin = await SeedUserAsync(factory, 601, UserRole.Administrator);
        using var client = factory.CreateAuthenticatedClient(admin.Id, UserRole.Administrator);

        var response = await client.GetAsync("/api/v1/admin/audit-logs?actionType=NON_EXISTENT_UAT_ACTION");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("totalCount").GetInt32().Should().Be(0);
        doc.RootElement.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    // [36] UC-68 F3-TC9: TravelerPostTripComplaintsController HTTP auth, multipart validation, and 404
    [Fact]
    public async Task Uc68_TravelerPostTripComplaints_EnforcesAuthValidationAndNotFound()
    {
        await using var factory = CreateFactory();
        var traveler = await SeedUserAsync(factory, 701, UserRole.Traveler);
        var operatorUser = await SeedUserAsync(factory, 702, UserRole.TourOperator);

        using var anonClient = factory.CreateClient();
        (await anonClient.GetAsync("/api/v1/traveler/post-trip-complaints")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var opClient = factory.CreateAuthenticatedClient(operatorUser.Id, UserRole.TourOperator);
        (await opClient.GetAsync("/api/v1/traveler/post-trip-complaints")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var travelerClient = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);
        (await travelerClient.GetAsync("/api/v1/traveler/post-trip-complaints")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await travelerClient.GetAsync("/api/v1/traveler/bookings/99999/post-trip-complaint")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Missing Idempotency-Key returns 400.
        using var form = new MultipartFormDataContent
        {
            { new StringContent("ServiceNotDelivered"), "reasonCategory" },
            { new StringContent("Missing guide"), "reasonDetail" },
        };
        var missingKeyResp = await travelerClient.PostAsync("/api/v1/traveler/bookings/99999/post-trip-complaints", form);
        missingKeyResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // [37] UC-69 F4-TC9: OperatorPostTripComplaintsController HTTP auth, list, and missing detail 404
    [Fact]
    public async Task Uc69_OperatorPostTripComplaints_EnforcesAuthAndReturnsEmptyListAnd404()
    {
        await using var factory = CreateFactory();
        var eligibleOperator = await SeedEligibleOperatorAsync(factory, 711);
        var traveler = await SeedUserAsync(factory, 712, UserRole.Traveler);

        using var anonClient = factory.CreateClient();
        (await anonClient.GetAsync("/api/v1/operator/post-trip-complaints")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var travelerClient = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);
        (await travelerClient.GetAsync("/api/v1/operator/post-trip-complaints")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var opClient = factory.CreateAuthenticatedClient(eligibleOperator.Id, UserRole.TourOperator);
        (await opClient.GetAsync("/api/v1/operator/post-trip-complaints")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await opClient.GetAsync("/api/v1/operator/post-trip-complaints/99999")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // [46] UC-81 F4-TC9: AdminCommissionReconciliationController generate & process-overdue endpoints
    [Fact]
    public async Task Uc81_CommissionStatementManualTriggers_EnforceAuthAndExecuteForStaff()
    {
        await using var factory = CreateFactory();
        var staff = await SeedUserAsync(factory, 801, UserRole.Staff);
        var traveler = await SeedUserAsync(factory, 802, UserRole.Traveler);

        using var anonClient = factory.CreateClient();
        (await anonClient.PostAsJsonAsync("/api/v1/admin/commercial-settlements/reconciliation/generate", new { period = "2026-10" }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var travelerClient = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);
        (await travelerClient.PostAsJsonAsync("/api/v1/admin/commercial-settlements/reconciliation/generate", new { period = "2026-10" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var staffClient = factory.CreateAuthenticatedClient(staff.Id, UserRole.Staff);
        (await staffClient.PostAsJsonAsync("/api/v1/admin/commercial-settlements/reconciliation/generate", new { period = "2026-10" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await staffClient.PostAsync("/api/v1/admin/commercial-settlements/reconciliation/process-overdue", content: null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // [47] UC-82 F5-TC9: ServiceProviderStatementsController HTTP auth and list
    [Fact]
    public async Task Uc82_ServiceProviderStatements_EnforcesRoleAndReturnsStatementsForProvider()
    {
        await using var factory = CreateFactory();
        await SeedCommercialServiceAsync(factory, 811);
        var traveler = await SeedUserAsync(factory, 812, UserRole.Traveler);

        using var anonClient = factory.CreateClient();
        (await anonClient.GetAsync("/api/v1/provider/commission-statements")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var travelerClient = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);
        (await travelerClient.GetAsync("/api/v1/provider/commission-statements")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var providerClient = factory.CreateAuthenticatedClient(811, UserRole.ServiceProvider);
        (await providerClient.GetAsync("/api/v1/provider/commission-statements")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // [48] UC-83 F6-TC9: AdminCommissionReconciliationController Staff-only list, detail, and reconcile endpoints
    [Fact]
    public async Task Uc83_AdminCommissionReconciliation_EnforcesStaffOnlyAccessAndHandlesMissingStatement()
    {
        await using var factory = CreateFactory();
        var staff = await SeedUserAsync(factory, 821, UserRole.Staff);
        var admin = await SeedUserAsync(factory, 822, UserRole.Administrator);
        var traveler = await SeedUserAsync(factory, 823, UserRole.Traveler);

        using var anonClient = factory.CreateClient();
        (await anonClient.GetAsync("/api/v1/admin/commercial-settlements/reconciliation")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var travelerClient = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);
        (await travelerClient.GetAsync("/api/v1/admin/commercial-settlements/reconciliation")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var adminClient = factory.CreateAuthenticatedClient(admin.Id, UserRole.Administrator);
        (await adminClient.GetAsync("/api/v1/admin/commercial-settlements/reconciliation")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var staffClient = factory.CreateAuthenticatedClient(staff.Id, UserRole.Staff);
        (await staffClient.GetAsync("/api/v1/admin/commercial-settlements/reconciliation")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await staffClient.GetAsync("/api/v1/admin/commercial-settlements/reconciliation/99999")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await staffClient.PostAsJsonAsync("/api/v1/admin/commercial-settlements/reconciliation/99999/reconcile",
            new { notes = "UAT", bankTransferReference = "FT260001", receivedAmountVnd = 100_000m }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private sealed class FakeTravelerAvatarStorage : ITravelerAvatarStorage
    {
        private int _seq;
        public List<string> UploadedPublicIds { get; } = [];
        public string AllocatePublicId(long userId) => $"tripmate/uat/avatars/{userId}-{++_seq}";
        public Task<TravelerAvatarUploadResult> UploadAsync(TravelerAvatarUpload upload, CancellationToken cancellationToken)
        {
            UploadedPublicIds.Add(upload.PublicId);
            return Task.FromResult(TravelerAvatarUploadResult.Succeeded(
                new Uri($"https://cdn.tripmate.test/{upload.PublicId}.png")));
        }
        public Task<bool> DeleteAsync(string publicId, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class FakeTravelerAvatarCleanupJournal : ITravelerAvatarCleanupJournal
    {
        public List<string> Reserved { get; } = [];
        public Task ReserveAsync(string publicId, DateTimeOffset notBeforeAtUtc, CancellationToken cancellationToken)
        {
            Reserved.Add(publicId);
            return Task.CompletedTask;
        }
        public Task CompleteAsync(string publicId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RetryNowAsync(string publicId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // [Group A - 1] UC-08 F8-TC10: Upload, replace, and remove Traveler avatar end-to-end via HTTP multipart
    [Fact]
    public async Task Uc08_TravelerProfileAvatar_UploadReplaceAndRemove_PersistsEndToEndThroughHttp()
    {
        var fakeStorage = new FakeTravelerAvatarStorage();
        var fakeJournal = new FakeTravelerAvatarCleanupJournal();
        await using var factory = new TripMateApiFactory(
            configureTestServices: services =>
            {
                services.RemoveAll<ITravelerAvatarStorage>();
                services.AddSingleton<ITravelerAvatarStorage>(fakeStorage);
                services.RemoveAll<ITravelerAvatarCleanupJournal>();
                services.AddSingleton<ITravelerAvatarCleanupJournal>(fakeJournal);
            });

        var traveler = await SeedUserAsync(factory, 901, UserRole.Traveler, AccountStatus.Active);
        using var client = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);
        byte[] validPng = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];

        // 1. Initial avatar upload
        using var uploadForm = new MultipartFormDataContent
        {
            { new StringContent("Nguyen Van UAT"), "fullName" },
            { new StringContent("0901234567"), "phoneNumber" },
        };
        var png1 = new ByteArrayContent(validPng);
        png1.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        uploadForm.Add(png1, "avatar", "avatar1.png");

        var uploadResp = await client.PutAsync("/api/v1/traveler/profile", uploadForm);
        uploadResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var uploadJson = JsonDocument.Parse(await uploadResp.Content.ReadAsStringAsync());
        var firstUrl = uploadJson.RootElement.GetProperty("profile").GetProperty("avatarUrl").GetString();
        firstUrl.Should().StartWith("https://cdn.tripmate.test/tripmate/uat/avatars/901-1");

        // 2. Replace existing avatar
        using var replaceForm = new MultipartFormDataContent
        {
            { new StringContent("Nguyen Van UAT"), "fullName" },
            { new StringContent("0901234567"), "phoneNumber" },
        };
        var png2 = new ByteArrayContent(validPng);
        png2.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        replaceForm.Add(png2, "avatar", "avatar2.png");

        var replaceResp = await client.PutAsync("/api/v1/traveler/profile", replaceForm);
        replaceResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var replaceJson = JsonDocument.Parse(await replaceResp.Content.ReadAsStringAsync());
        var secondUrl = replaceJson.RootElement.GetProperty("profile").GetProperty("avatarUrl").GetString();
        secondUrl.Should().StartWith("https://cdn.tripmate.test/tripmate/uat/avatars/901-2");
        secondUrl.Should().NotBe(firstUrl);
        fakeStorage.UploadedPublicIds.Should().HaveCount(2);
        fakeJournal.Reserved.Should().HaveCount(2);

        // 3. Remove avatar
        using var removeForm = new MultipartFormDataContent
        {
            { new StringContent("Nguyen Van UAT"), "fullName" },
            { new StringContent("0901234567"), "phoneNumber" },
            { new StringContent("true"), "removeAvatar" },
        };
        var removeResp = await client.PutAsync("/api/v1/traveler/profile", removeForm);
        removeResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var removeJson = JsonDocument.Parse(await removeResp.Content.ReadAsStringAsync());
        removeJson.RootElement.GetProperty("profile").GetProperty("avatarUrl").ValueKind.Should().Be(JsonValueKind.Null);
    }

    // [Group A - 3] UC-26 F3-TC8: Sell-out before Book Now is rejected authoritatively on UC-27 quote & reflected on Tour Detail
    [Fact]
    public async Task Uc26_DepartureSellsOutBeforeBookNow_QuoteRejectsInsufficientCapacityAndDetailRefreshes()
    {
        await using var factory = CreateFactory();
        var op = await SeedEligibleOperatorAsync(factory, 911);
        var traveler = await SeedUserAsync(factory, 912, UserRole.Traveler, AccountStatus.Active);

        var (tourId, scheduleId) = await factory.WithDbContextAsync(async db =>
        {
            var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
            SetProp(tour, nameof(Tour.Id), 9101L);
            SetProp(tour, nameof(Tour.OperatorUserId), op.Id);
            SetProp(tour, nameof(Tour.Title), "Cu Lao Cham Snorkel");
            SetProp(tour, nameof(Tour.BasePrice), 800_000m);
            SetProp(tour, nameof(Tour.DurationDays), 1);
            SetProp(tour, nameof(Tour.Status), TourStatus.Published);
            SetProp(tour, nameof(Tour.PublishedAtUtc), (DateTimeOffset?)DateTimeOffset.UtcNow.AddDays(-1));
            db.Tours.Add(tour);

            var start = DateTimeOffset.UtcNow.AddDays(10);
            var schedule = TourSchedule.Create(
                startAtUtc: start,
                endAtUtc: start.AddDays(1),
                meetingPoint: "Cua Dai Pier",
                totalCapacity: 2,
                createdAtUtc: DateTimeOffset.UtcNow.AddDays(-2));
            SetProp(schedule, nameof(TourSchedule.Id), 9201L);
            SetProp(schedule, nameof(TourSchedule.TourId), tour.Id);
            db.TourSchedules.Add(schedule);
            await db.SaveChangesAsync();
            return (tour.Id, schedule.Id);
        });

        using var client = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);

        // 1. Before sell-out: quote succeeds with 2 remaining slots
        var quoteBefore = await client.PostAsJsonAsync("/api/v1/traveler/tour-bookings/quote", new
        {
            tourScheduleId = scheduleId.ToString(),
            participantCounts = new { adult = 2, child = 0, infant = 0 },
            voucherCode = (string?)null,
        });
        quoteBefore.StatusCode.Should().Be(HttpStatusCode.OK);
        var beforeDoc = JsonDocument.Parse(await quoteBefore.Content.ReadAsStringAsync());
        beforeDoc.RootElement.GetProperty("remainingSlots").GetInt32().Should().Be(2);

        // 2. Concurrent buyer sells out the last 2 slots before this traveler clicks Book Now
        await factory.WithDbContextAsync(async db =>
        {
            var sched = await db.TourSchedules.SingleAsync(s => s.Id == scheduleId);
            SetProp(sched, nameof(TourSchedule.ReservedCapacity), 2);
            await db.SaveChangesAsync();
            return true;
        });

        // 3. Authoritative quote now rejects with 409 InsufficientCapacity (BR-61)
        var quoteAfter = await client.PostAsJsonAsync("/api/v1/traveler/tour-bookings/quote", new
        {
            tourScheduleId = scheduleId.ToString(),
            participantCounts = new { adult = 1, child = 0, infant = 0 },
            voucherCode = (string?)null,
        });
        quoteAfter.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await quoteAfter.Content.ReadAsStringAsync()).Should().Contain("0 slot");

        // 4. Refreshing Tour Detail reflects updated sold-out availability
        var detailResp = await client.GetAsync($"/api/v1/tours/{tourId}");
        detailResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var detailBody = await detailResp.Content.ReadAsStringAsync();
        detailBody.Should().Contain("\"remainingSlots\":0");
    }

    // [Fixed Issue 1] UC-05 F5-TC5: Signed-out access token rejected immediately while Device B stays refreshable
    [Fact]
    public async Task Uc05_F5Tc5_SignOut_ImmediatelyRejectsSignedOutJwtAndRefreshWhileKeepingOtherDeviceRefreshable()
    {
        await using var factory = new TripMateApiFactory(authenticationMode: ApiTestAuthenticationMode.JwtBearer);
        var traveler = await SeedUserAsync(factory, 931, UserRole.Traveler, AccountStatus.Active);

        const string deviceAToken = "uat-device-a-refresh";
        const string deviceBToken = "uat-device-b-refresh";
        string deviceAJwt;
        using (var scope = factory.Services.CreateScope())
        {
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            deviceAJwt = jwt.GenerateAccessToken(traveler).Token;
            await factory.WithDbContextAsync(async db =>
            {
                db.RefreshTokens.AddRange(
                    new RefreshToken
                    {
                        UserId = traveler.Id,
                        TokenHash = jwt.HashRefreshToken(deviceAToken),
                        CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10),
                        ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7),
                    },
                    new RefreshToken
                    {
                        UserId = traveler.Id,
                        TokenHash = jwt.HashRefreshToken(deviceBToken),
                        CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10),
                        ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7),
                    });
                await db.SaveChangesAsync();
                return true;
            });
        }

        // 1. Before sign-out: Device A JWT accesses protected endpoint cleanly
        using var deviceAClient = factory.CreateJwtClient(deviceAJwt);
        (await deviceAClient.GetAsync("/api/v1/traveler/profile")).StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. Sign out Device A
        using var anonClient = factory.CreateClient();
        (await anonClient.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = deviceAToken }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. Reusing signed-out JWT immediately returns 401 Unauthorized
        (await deviceAClient.GetAsync("/api/v1/traveler/profile"))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 4. Reusing revoked Device A refresh token returns 401 Unauthorized
        (await anonClient.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = deviceAToken }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 5. Device B remains active and refreshes into a valid new JWT (SessionVersion = 1)
        var refreshB = await anonClient.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = deviceBToken });
        refreshB.StatusCode.Should().Be(HttpStatusCode.OK);
        var refreshDoc = JsonDocument.Parse(await refreshB.Content.ReadAsStringAsync());
        var newDeviceBJwt = refreshDoc.RootElement.GetProperty("data").GetProperty("accessToken").GetString()!;
        using var deviceBClient = factory.CreateJwtClient(newDeviceBJwt);
        (await deviceBClient.GetAsync("/api/v1/traveler/profile")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // [Fixed Issue 3] UC-75 F9-TC8: Full 2-round negotiation BE contract (CounterOffer -> Reconsideration -> Round 2 Decline -> StaffReview)
    [Fact]
    public async Task Uc75_F9Tc8_PartialRefundProposal_FullTwoRoundNegotiationAndStaffEscalation()
    {
        await using var factory = CreateFactory();
        var op = await SeedEligibleOperatorAsync(factory, 941);
        var traveler = await SeedUserAsync(factory, 942, UserRole.Traveler, AccountStatus.Active);

        var complaintId = await factory.WithDbContextAsync(async db =>
        {
            var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
            SetProp(tour, nameof(Tour.Id), 9401L);
            SetProp(tour, nameof(Tour.OperatorUserId), op.Id);
            SetProp(tour, nameof(Tour.Title), "Ba Na Hills UAT");
            SetProp(tour, nameof(Tour.BasePrice), 1_200_000m);
            SetProp(tour, nameof(Tour.DurationDays), 1);
            SetProp(tour, nameof(Tour.Status), TourStatus.Published);
            SetProp(tour, nameof(Tour.PublishedAtUtc), (DateTimeOffset?)DateTimeOffset.UtcNow.AddDays(-10));
            db.Tours.Add(tour);

            var schedule = TourSchedule.Create(
                startAtUtc: DateTimeOffset.UtcNow.AddDays(-5),
                endAtUtc: DateTimeOffset.UtcNow.AddDays(-4),
                meetingPoint: "Da Nang Center",
                totalCapacity: 10,
                createdAtUtc: DateTimeOffset.UtcNow.AddDays(-20));
            SetProp(schedule, nameof(TourSchedule.Id), 9402L);
            SetProp(schedule, nameof(TourSchedule.TourId), tour.Id);
            db.TourSchedules.Add(schedule);

            var booking = Booking.Create(
                traveler.Id,
                schedule.Id,
                1,
                1_200_000m,
                BookingStatus.Completed,
                PaymentStatus.Paid);
            SetProp(booking, nameof(Booking.Id), 9403L);
            SetProp(booking, nameof(Booking.BookingCode), "BK-UAT-75");
            db.Bookings.Add(booking);

            var now = DateTimeOffset.UtcNow;
            var complaint = PostTripComplaint.Create(
                booking.Id,
                traveler.Id,
                PostTripComplaintReasonCategory.ItineraryNotAsAdvertised,
                "Skipped main attraction due to cable car downtime.",
                now.AddHours(-6),
                now.AddDays(3),
                1_200_000m);
            complaint.ProposePartialRefund(
                op.Id,
                500_000m,
                "Initial partial refund offer",
                now.AddHours(-2),
                now.AddDays(3));
            SetProp(complaint, nameof(PostTripComplaint.Id), 9404L);
            db.PostTripComplaints.Add(complaint);
            await db.SaveChangesAsync();
            return complaint.Id;
        });

        using var travelerClient = factory.CreateAuthenticatedClient(traveler.Id, UserRole.Traveler);
        var url = $"/api/v1/traveler/complaints/{complaintId}/partial-refund-proposal";

        // 1. Round 1 GET exposes round=1, canCounterOffer=true, canDeclineFinally=false, refundableAmount=1200000
        var getR1 = await travelerClient.GetAsync(url);
        getR1.StatusCode.Should().Be(HttpStatusCode.OK);
        var r1Doc = JsonDocument.Parse(await getR1.Content.ReadAsStringAsync()).RootElement;
        r1Doc.GetProperty("round").GetInt32().Should().Be(1);
        r1Doc.GetProperty("canCounterOffer").GetBoolean().Should().BeTrue();
        r1Doc.GetProperty("canDeclineFinally").GetBoolean().Should().BeFalse();
        r1Doc.GetProperty("refundableAmount").GetDecimal().Should().Be(1_200_000m);
        r1Doc.GetProperty("proposalReason").GetString().Should().Be("Initial partial refund offer");

        // 2. Round 1 Decline is rejected (409 ResponseClosed); CounterOffer succeeds -> AwaitingOperatorReconsideration
        (await travelerClient.PostAsJsonAsync($"{url}/response", new { decision = "Decline", reason = "Not allowed in R1" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        var counterResp = await travelerClient.PostAsJsonAsync($"{url}/response", new
        {
            decision = "CounterOffer",
            reason = "Requesting higher compensation",
            requestedAmount = 800_000m,
        });
        counterResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var counterDoc = JsonDocument.Parse(await counterResp.Content.ReadAsStringAsync()).RootElement;
        counterDoc.GetProperty("status").GetString().Should().Be("AwaitingOperatorReconsideration");
        counterDoc.GetProperty("counterOfferAmount").GetDecimal().Should().Be(800_000m);

        // 3. Operator submits Round 2 revised offer -> GET exposes round=2, canDeclineFinally=true
        await factory.WithDbContextAsync(async db =>
        {
            var c = await db.PostTripComplaints.SingleAsync(x => x.Id == complaintId);
            c.ProposePartialRefund(
                op.Id,
                700_000m,
                "Final revised offer",
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow.AddDays(3));
            await db.SaveChangesAsync();
            return true;
        });

        var getR2 = await travelerClient.GetAsync(url);
        getR2.StatusCode.Should().Be(HttpStatusCode.OK);
        var r2Doc = JsonDocument.Parse(await getR2.Content.ReadAsStringAsync()).RootElement;
        r2Doc.GetProperty("round").GetInt32().Should().Be(2);
        r2Doc.GetProperty("canCounterOffer").GetBoolean().Should().BeFalse();
        r2Doc.GetProperty("canDeclineFinally").GetBoolean().Should().BeTrue();

        // 4. Round 2 final Decline with reason transitions to AwaitingStaffReview
        var declineResp = await travelerClient.PostAsJsonAsync($"{url}/response", new
        {
            decision = "Decline",
            reason = "Still unfair; requesting staff review",
        });
        declineResp.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonDocument.Parse(await declineResp.Content.ReadAsStringAsync()).RootElement
            .GetProperty("status").GetString().Should().Be("AwaitingStaffReview");
    }

    // [Fixed Issue 4] UC-39 F6-TC9: Operator coupon list, BR-99 usage conflict, update, deactivate & reactivate
    [Fact]
    public async Task Uc39_F6Tc9_OperatorCoupons_ListUpdateDeactivateReactivateAndEnforceBr99()
    {
        await using var factory = CreateFactory();
        var op = await SeedEligibleOperatorAsync(factory, 951);
        var now = DateTimeOffset.UtcNow;

        var (tourId, couponId) = await factory.WithDbContextAsync(async db =>
        {
            var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
            SetProp(tour, nameof(Tour.Id), 9501L);
            SetProp(tour, nameof(Tour.OperatorUserId), op.Id);
            SetProp(tour, nameof(Tour.Title), "Son Tra UAT Tour");
            SetProp(tour, nameof(Tour.BasePrice), 900_000m);
            SetProp(tour, nameof(Tour.DurationDays), 1);
            SetProp(tour, nameof(Tour.Status), TourStatus.Published);
            SetProp(tour, nameof(Tour.PublishedAtUtc), (DateTimeOffset?)now.AddDays(-2));
            db.Tours.Add(tour);
            await db.SaveChangesAsync();

            var voucher = Voucher.Create(
                op.Id,
                "UATCOUPON15",
                "Initial Promo",
                VoucherDiscountType.Percentage,
                15m,
                200_000m,
                500_000m,
                20,
                2,
                now.AddDays(1),
                now.AddDays(30),
                [tour],
                now);
            SetProp(voucher, nameof(Voucher.UsedCount), 5);
            db.Vouchers.Add(voucher);
            await db.SaveChangesAsync();
            return (tour.Id, voucher.Id);
        });

        using var opClient = factory.CreateAuthenticatedClient(op.Id, UserRole.TourOperator);

        // 1. List coupons returns owned coupon
        var listResp = await opClient.GetAsync("/api/v1/operator/coupons");
        listResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await listResp.Content.ReadAsStringAsync()).Should().Contain("UATCOUPON15");

        // 2. BR-99: reducing usageLimit below usedCount (5) returns 409 Conflict
        var conflictResp = await opClient.PutAsJsonAsync($"/api/v1/operator/coupons/{couponId}", new
        {
            name = "Invalid Limit",
            discountType = "Percentage",
            discountValue = 15m,
            maxDiscountAmount = 200_000m,
            minOrderAmount = 500_000m,
            usageLimit = 3,
            usageLimitPerUser = 2,
            validFromUtc = now.AddDays(1),
            validToUtc = now.AddDays(30),
            applicableTourIds = new[] { tourId },
        });
        conflictResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await conflictResp.Content.ReadAsStringAsync()).Should().Contain("coupon.usage_conflict");

        // 3. Valid update succeeds
        var updateResp = await opClient.PutAsJsonAsync($"/api/v1/operator/coupons/{couponId}", new
        {
            name = "Updated UAT Promo",
            discountType = "Percentage",
            discountValue = 20m,
            maxDiscountAmount = 250_000m,
            minOrderAmount = 500_000m,
            usageLimit = 50,
            usageLimitPerUser = 3,
            validFromUtc = now.AddDays(1),
            validToUtc = now.AddDays(45),
            applicableTourIds = new[] { tourId },
        });
        updateResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var updatedDoc = JsonDocument.Parse(await updateResp.Content.ReadAsStringAsync()).RootElement;
        updatedDoc.GetProperty("name").GetString().Should().Be("Updated UAT Promo");
        updatedDoc.GetProperty("discountValue").GetDecimal().Should().Be(20m);

        // 4. Deactivate -> Disabled, then Reactivate -> Active
        var deactivateResp = await opClient.PostAsync($"/api/v1/operator/coupons/{couponId}/deactivate", null);
        deactivateResp.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonDocument.Parse(await deactivateResp.Content.ReadAsStringAsync()).RootElement
            .GetProperty("status").GetString().Should().Be("Disabled");

        var activateResp = await opClient.PostAsync($"/api/v1/operator/coupons/{couponId}/activate", null);
        activateResp.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonDocument.Parse(await activateResp.Content.ReadAsStringAsync()).RootElement
            .GetProperty("status").GetString().Should().Be("Active");
    }

    private static void SetProp<T>(object instance, string property, T value) =>
        instance.GetType()
            .GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(instance, value);
}