using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Traveler.Payments.Webhook;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;

namespace TripMate.Api.IntegrationTests.DirectPayment;

public sealed class OperatorWebhookAuditEndpointTests
{
    private const string TestChecksumKey = "unmatched-webhook-test-key";
    private const string TestBankAccount = "111222333444";
    private const string UnmatchedAction = AuditActionTypes.PaymentCallbackUnmatched;

    [Fact]
    public async Task SignedUnknownOrderDuringRegistration_IsAuditedAndDoesNotCreatePaymentOnRedelivery()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();
        var channelId = await SeedChannelAsync(factory);
        var payload = SignedPayload();
        var path = $"/api/v1/payments/payos/channel/{channelId}/webhook";

        using var first = await client.PostAsJsonAsync(path, payload);
        using var second = await client.PostAsJsonAsync(path, payload);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var audits = await factory.WithDbContextAsync(db => db.AuditLogs
            .Where(audit => audit.ActionType == UnmatchedAction).ToListAsync());
        audits.Should().NotBeEmpty().And.OnlyContain(audit => audit.AffectedEntityId == channelId);
        foreach (var audit in audits)
        {
            using var detail = JsonDocument.Parse(audit.AfterData!);
            detail.RootElement.GetProperty("orderCode").GetInt64().Should().Be(7001);
            detail.RootElement.GetProperty("channelStatus").GetString().Should().Be(OperatorPaymentChannel.StatusPendingVerification);
            audit.AfterData.Should().NotContain(TestBankAccount).And.NotContain(payload.Signature);
        }
        (await factory.WithDbContextAsync(db => db.PaymentTransactions.AnyAsync())).Should().BeFalse();
        (await factory.WithDbContextAsync(db => db.Tickets.AnyAsync())).Should().BeFalse();
    }

    [Fact]
    public async Task SignedUnknownOrder_WhenUnmatchedAuditCannotBeSaved_ReturnsServerError()
    {
        await using var factory = new TripMateApiFactory(saveChangesInterceptor: new RejectUnmatchedAuditWrite());
        using var client = factory.CreateClient();
        var channelId = await SeedChannelAsync(factory);

        using var response = await client.PostAsJsonAsync($"/api/v1/payments/payos/channel/{channelId}/webhook", SignedPayload());

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await factory.WithDbContextAsync(db => db.AuditLogs.AnyAsync(audit => audit.ActionType == UnmatchedAction))).Should().BeFalse();
        (await factory.WithDbContextAsync(db => db.PaymentTransactions.AnyAsync())).Should().BeFalse();
    }

    private static Task<long> SeedChannelAsync(TripMateApiFactory factory) => factory.WithDbContextAsync(async db =>
    {
        var protector = factory.Services.GetRequiredService<IPaymentCredentialProtector>();
        var now = DateTimeOffset.UtcNow;
        var channel = OperatorPaymentChannel.Create(1, now);
        channel.SetCredentialRefs(protector.Protect("test-client"), protector.Protect("test-api"),
            protector.Protect(TestChecksumKey), TestBankAccount, "Test Operator", "970422", now);
        db.OperatorPaymentChannels.Add(channel);
        await db.SaveChangesAsync();
        return channel.Id;
    });

    private static PayOsWebhookPayload SignedPayload()
    {
        var data = new PayOsWebhookData(7001, 100, "test", TestBankAccount, "reference", "2026-11-25 12:00:00",
            "VND", "link-1", "00", "success");
        var properties = JsonSerializer.SerializeToElement(data).EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal);
        var serialized = string.Join('&', properties.Select(item => $"{item.Name}={item.Value}"));
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(TestChecksumKey), Encoding.UTF8.GetBytes(serialized));
        return new("00", "success", data, Convert.ToHexStringLower(signature));
    }

    private sealed class RejectUnmatchedAuditWrite : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<AuditLog>().Any(entry =>
                    entry.State == EntityState.Added && entry.Entity.ActionType == UnmatchedAction))
                throw new DbUpdateException("Test audit persistence failure.");

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}