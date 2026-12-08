using System.Net;
using System.Text;

using FluentAssertions;

using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Infrastructure.Services.Payment;

namespace TripMate.Infrastructure.UnitTests.Payment;

/// <summary>TM-231 C0/C15: the server-side status query of a payOS order (GET /v2/payment-requests/{orderCode}).</summary>
public sealed class OperatorDirectPayOsGatewayStatusTests
{
    private static readonly OperatorChannelSnapshot Snapshot =
        new("client-1", "api-1", "checksum-1", "https://app.example/return", "https://app.example/cancel");

    [Fact]
    public async Task APaidOrder_ReturnsItsAmountsReferenceAndVietnamPaidTime()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """
            {"code":"00","desc":"success","data":{"id":"link-1","orderCode":7000000000000123,"amount":200000,
             "amountPaid":200000,"amountRemaining":0,"status":"PAID","createdAt":"2026-12-09T09:00:00+07:00",
             "transactions":[{"reference":"FT26120900001","amount":200000,"transactionDateTime":"2026-12-09T09:05:00+07:00"}]}}
            """);
        var gateway = new OperatorDirectPayOsGateway(new HttpClient(handler), Snapshot);

        var status = await gateway.GetPaymentLinkStatusAsync(7000000000000123, default);

        status.Should().NotBeNull();
        status!.OrderCode.Should().Be(7000000000000123);
        status.Amount.Should().Be(200_000);
        status.AmountPaid.Should().Be(200_000);
        status.IsPaid.Should().BeTrue();
        status.PaymentLinkId.Should().Be("link-1");
        status.Reference.Should().Be("FT26120900001");
        status.PaidAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-09T02:05:00Z"));
        handler.Request!.Method.Should().Be(HttpMethod.Get);
        handler.Request.RequestUri!.AbsoluteUri.Should().Be("https://api-merchant.payos.vn/v2/payment-requests/7000000000000123");
        handler.Request.Headers.GetValues("x-client-id").Should().Equal("client-1");
        handler.Request.Headers.GetValues("x-api-key").Should().Equal("api-1");
    }

    [Fact]
    public async Task AnUnpaidOrder_IsNotPaid_WhateverItsStatusText()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """
            {"code":"00","desc":"success","data":{"id":"link-1","orderCode":7000000000000123,"amount":200000,
             "amountPaid":0,"amountRemaining":200000,"status":"PAID","transactions":[]}}
            """);
        var gateway = new OperatorDirectPayOsGateway(new HttpClient(handler), Snapshot);

        var status = await gateway.GetPaymentLinkStatusAsync(7000000000000123, default);

        status!.IsPaid.Should().BeFalse();
        status.PaidAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task TransactionsAsAnEmptyObject_AsInThePayOsDocs_IsAccepted()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """
            {"code":"00","desc":"success","data":{"id":"link-1","orderCode":7000000000000123,"amount":200000,
             "amountPaid":0,"amountRemaining":200000,"status":"PENDING","transactions":{}}}
            """);
        var gateway = new OperatorDirectPayOsGateway(new HttpClient(handler), Snapshot);

        var status = await gateway.GetPaymentLinkStatusAsync(7000000000000123, default);

        status!.IsPaid.Should().BeFalse();
        status.Reference.Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"code":"101","desc":"Payment request not found","data":null}""")]
    [InlineData(HttpStatusCode.NotFound, "{}")]
    public async Task AnUnknownOrder_ReturnsNull(HttpStatusCode code, string body)
    {
        var gateway = new OperatorDirectPayOsGateway(new HttpClient(new StubHandler(code, body)), Snapshot);

        (await gateway.GetPaymentLinkStatusAsync(7000000000000123, default)).Should().BeNull();
    }

    [Fact]
    public async Task AnotherOrdersData_IsNeverTrusted()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """
            {"code":"00","desc":"success","data":{"id":"link-9","orderCode":7000000000000999,"amount":200000,
             "amountPaid":200000,"status":"PAID","transactions":[]}}
            """);
        var gateway = new OperatorDirectPayOsGateway(new HttpClient(handler), Snapshot);

        (await gateway.GetPaymentLinkStatusAsync(7000000000000123, default)).Should().BeNull();
    }

    [Fact]
    public async Task AServerError_Throws_SoTheCallerCanRetryLater()
    {
        var gateway = new OperatorDirectPayOsGateway(
            new HttpClient(new StubHandler(HttpStatusCode.InternalServerError, "oops")), Snapshot);

        await gateway.Invoking(g => g.GetPaymentLinkStatusAsync(7000000000000123, default))
            .Should().ThrowAsync<HttpRequestException>();
    }

    private sealed class StubHandler(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(code)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}