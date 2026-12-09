using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Payouts;

/// <summary>TM-246 (BR-189): GET /api/v1/operator/payout-settlements/outstanding-debt.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class OperatorOutstandingDebtEndpointTests
{
    private const string Route = "/api/v1/operator/payout-settlements/outstanding-debt";

    [Fact]
    public async Task Anonymous_ReturnsUnauthorized()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(Route);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(UserRole.Staff)]
    [InlineData(UserRole.Traveler)]
    public async Task NonOperator_ReturnsForbidden(UserRole role)
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(1, role);

        var response = await client.GetAsync(Route);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Operator_WithOpenDebt_ReturnsItsAmountAndLockDate()
    {
        await using var factory = new TripMateApiFactory();
        var operatorId = await factory.WithDbContextAsync(async db =>
        {
            var user = new User
            {
                Email = $"outstanding-debt-{Guid.NewGuid():N}@test.local",
                FullName = "Outstanding Debt Test Operator",
                Role = UserRole.TourOperator,
                Status = AccountStatus.Active,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            };
            db.Users.Add(user);
            await db.SaveChangesAsync(CancellationToken.None);

            db.OperatorProfiles.Add(new OperatorProfile
            {
                UserId = user.Id,
                User = user,
                CompanyName = "Outstanding Debt Test Co",
                TaxCode = $"DEBT-TAX-{user.Id}",
                BusinessLicenseNo = $"DEBT-LIC-{user.Id}",
                ApprovalStatus = OperatorApprovalStatus.Approved,
                CommissionRate = 10m,
            });
            db.TourOperatorDebts.Add(TourOperatorDebt.Create(
                user.Id, 750_000m, DateTimeOffset.UtcNow.AddDays(-4), DateTimeOffset.UtcNow.AddDays(-4)));
            await db.SaveChangesAsync(CancellationToken.None);
            return user.Id;
        });
        using var client = factory.CreateAuthenticatedClient(operatorId, UserRole.TourOperator);

        var response = await client.GetAsync(Route);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("hasOutstandingDebt").GetBoolean().Should().BeTrue();
        body.RootElement.GetProperty("outstandingAmountVnd").GetDecimal().Should().Be(750_000m);
        body.RootElement.GetProperty("daysUntilAutoLock").GetInt32().Should().Be(11);
    }
}