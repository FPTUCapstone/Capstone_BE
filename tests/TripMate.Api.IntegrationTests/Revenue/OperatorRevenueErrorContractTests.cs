using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.Operator.Revenue.Exports.Common;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Revenue;

public sealed class OperatorRevenueErrorContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
    private const string ReportPath = "/api/v1/operator/revenue/report?startDate=2026-09-01&endDate=2026-09-30";
    private const string ExportPath = "/api/v1/operator/revenue/exports";

    [Fact]
    public async Task Report_WithForeignOrMissingTour_ReturnsTheSameForbiddenError()
    {
        await using var factory = new TripMateApiFactory();
        await SeedOperatorAsync(factory, 1);
        await SeedOperatorAsync(factory, 2);
        var foreignTourId = await SeedTourAsync(factory, 2);
        using var client = factory.CreateAuthenticatedClient(1, UserRole.TourOperator);

        using var foreign = await client.GetAsync($"{ReportPath}&tourId={foreignTourId}");
        using var missing = await client.GetAsync($"{ReportPath}&tourId=9999");

        foreign.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        missing.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(foreign)).Should().Be(OperatorTourErrorCodes.AccessRequired);
        (await ErrorCodeAsync(missing)).Should().Be(OperatorTourErrorCodes.AccessRequired);
    }

    [Fact]
    public async Task Report_WithOwnedEmptyTourOrNoFilter_ReturnsAnEmptyReport()
    {
        await using var factory = new TripMateApiFactory();
        await SeedOperatorAsync(factory, 1);
        var ownedTourId = await SeedTourAsync(factory, 1);
        using var client = factory.CreateAuthenticatedClient(1, UserRole.TourOperator);

        using var owned = await client.GetAsync($"{ReportPath}&tourId={ownedTourId}");
        using var unfiltered = await client.GetAsync(ReportPath);

        foreach (var response in new[] { owned, unfiltered })
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            body.RootElement.GetProperty("tourDetails").GetArrayLength().Should().Be(0);
        }
    }

    [Fact]
    public async Task Export_WithReversedDates_ReturnsBadRequestOnlyForAnAuthorizedOperator()
    {
        await using var factory = new TripMateApiFactory();
        await SeedOperatorAsync(factory, 1);
        using var eligible = factory.CreateAuthenticatedClient(1, UserRole.TourOperator);
        using var forbidden = factory.CreateAuthenticatedClient(2, UserRole.Traveler);
        using var anonymous = factory.CreateClient();
        var request = new { startDate = "2026-09-30", endDate = "2026-09-01", granularity = "monthly", format = "xlsx", scope = "summary" };

        using var badRequest = await eligible.PostAsJsonAsync(ExportPath, request);
        using var denied = await forbidden.PostAsJsonAsync(ExportPath, request);
        using var challenge = await anonymous.PostAsJsonAsync(ExportPath, request);

        badRequest.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeAsync(badRequest)).Should().Be(RevenueExportErrorCodes.ValidationFailed);
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        challenge.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await factory.WithDbContextAsync(db => db.RevenueExports.AnyAsync())).Should().BeFalse();
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("errorCode").GetString();
    }

    private static Task<bool> SeedOperatorAsync(TripMateApiFactory factory, long id) => factory.WithDbContextAsync(async db =>
    {
        var user = new User { Id = id, Email = $"operator-{id}@test.local", FullName = "Test Operator", Role = UserRole.TourOperator, Status = AccountStatus.Active };
        db.Users.Add(user);
        db.OperatorProfiles.Add(new OperatorProfile
        {
            User = user,
            CompanyName = "Test Operator",
            TaxCode = $"TAX-{id}",
            BusinessLicenseNo = $"LIC-{id}",
            ApprovalStatus = OperatorApprovalStatus.Approved,
        });
        db.OperatorContractLegacyExemptions.Add(OperatorContractLegacyExemption.Create(id, Now, "Test workspace eligibility"));
        await db.SaveChangesAsync();
        return true;
    });

    private static Task<long> SeedTourAsync(TripMateApiFactory factory, long ownerId) => factory.WithDbContextAsync(async db =>
    {
        var policy = CancellationPolicyTemplate.Create("Test policy", null, Now,
            [CancellationPolicyTemplateRule.Create(30, 0), CancellationPolicyTemplateRule.Create(0, 100)]);
        db.CancellationPolicyTemplates.Add(policy);
        await db.SaveChangesAsync();
        var tour = Tour.CreateDraft(ownerId, null, "Test tour", "Tour for revenue tests", 100_000m, 1,
            [1L], "Test destination", policy, [TourItineraryItem.Create(1, 1, 1, null, 60, null)],
            [TourSchedule.Create(Now.AddDays(20), Now.AddDays(21), "Lobby", 10, Now, adultPrice: 100_000m)], Now);
        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        return tour.Id;
    });
}