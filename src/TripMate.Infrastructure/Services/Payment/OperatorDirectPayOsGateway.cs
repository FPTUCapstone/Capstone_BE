using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Domain.Enums;

namespace TripMate.Infrastructure.Services.Payment;

/// <summary>
/// payOS gateway instance for OperatorDirect bookings. Uses per-TO credentials
/// supplied via OperatorChannelSnapshot — never platform PaymentOptions.
/// </summary>
public sealed class OperatorDirectPayOsGateway(
    HttpClient httpClient,
    OperatorChannelSnapshot snapshot) : IPaymentGateway
{
    private const string PayOsApiBaseUrl = "https://api-merchant.payos.vn/v2/payment-requests";

    public PaymentGateway Gateway => PaymentGateway.PayOS;

    public async Task<PaymentLinkResult> CreatePaymentLinkAsync(
        PaymentLinkRequest request,
        CancellationToken cancellationToken)
    {
        var amountLong = (long)request.Amount;
        var cancelUrl = string.IsNullOrWhiteSpace(request.CancelUrl) ? snapshot.CancelUrl : request.CancelUrl;
        var returnUrl = string.IsNullOrWhiteSpace(request.ReturnUrl) ? snapshot.ReturnUrl : request.ReturnUrl;

        var signatureData =
            $"amount={amountLong}&cancelUrl={cancelUrl}&description={request.Description}&orderCode={request.OrderCode}&returnUrl={returnUrl}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(snapshot.ChecksumKey));
        var signature = Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(signatureData)));

        var payload = new
        {
            orderCode = request.OrderCode,
            amount = amountLong,
            description = request.Description,
            cancelUrl = cancelUrl,
            returnUrl = returnUrl,
            signature = signature,
            expiredAt = request.ExpiresAtUtc?.ToUnixTimeSeconds(),
        };

        using var requestMessage = new HttpRequestMessage(HttpMethod.Post, PayOsApiBaseUrl);
        requestMessage.Headers.Add("x-client-id", snapshot.ClientId);
        requestMessage.Headers.Add("x-api-key", snapshot.ApiKey);
        requestMessage.Content = JsonContent.Create(payload);

        using var response = await httpClient.SendAsync(requestMessage, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException(
                $"PayOS (operator) create payment link failed with status {response.StatusCode}: {errorBody}");
        }

        var json = await response.Content.ReadFromJsonAsync<PayOsCreateResponse>(
            cancellationToken: cancellationToken);
        if (json is null)
            throw new InvalidOperationException("PayOS (operator) returned an empty response.");

        if (!string.Equals(json.Code, "00", StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"PayOS (operator) rejected payment link creation (code {json.Code ?? "unknown"}): {json.Desc ?? "No description."}");

        if (json.Data is null || string.IsNullOrWhiteSpace(json.Data.CheckoutUrl))
            throw new InvalidOperationException("PayOS (operator) returned a successful response without checkoutUrl.");

        DateTimeOffset? expiresAt = null;
        if (json.Data.ExpiredAt.HasValue && json.Data.ExpiredAt.Value > 0)
            expiresAt = DateTimeOffset.FromUnixTimeSeconds(json.Data.ExpiredAt.Value);

        return new PaymentLinkResult(
            PaymentLinkId: json.Data.PaymentLinkId ?? request.OrderCode.ToString(),
            CheckoutUrl: json.Data.CheckoutUrl,
            ExpiresAtUtc: expiresAt ?? request.ExpiresAtUtc,
            QrCode: json.Data.QrCode);
    }

    public async Task CancelPaymentLinkAsync(
        PaymentLinkCancellationRequest request,
        CancellationToken cancellationToken)
    {
        var identifier = string.IsNullOrWhiteSpace(request.PaymentLinkId)
            ? request.OrderCode.ToString()
            : request.PaymentLinkId;
        var url = $"{PayOsApiBaseUrl}/{Uri.EscapeDataString(identifier)}/cancel";

        using var requestMessage = new HttpRequestMessage(HttpMethod.Post, url);
        requestMessage.Headers.Add("x-client-id", snapshot.ClientId);
        requestMessage.Headers.Add("x-api-key", snapshot.ApiKey);
        requestMessage.Content = JsonContent.Create(new
        {
            cancellationReason = string.IsNullOrWhiteSpace(request.Reason)
                ? "Traveler cancelled payment"
                : request.Reason,
        });

        using var response = await httpClient.SendAsync(requestMessage, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException(
                $"PayOS (operator) cancel payment link failed with status {response.StatusCode}: {errorBody}");
        }

        var json = await response.Content.ReadFromJsonAsync<PayOsCancelResponse>(cancellationToken: cancellationToken);
        if (json is null || !string.Equals(json.Code, "00", StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"PayOS (operator) rejected cancel (code {json?.Code ?? "unknown"}): {json?.Desc ?? "No description."}");
    }

    /// <summary>TM-231 C0/C15: GET /v2/payment-requests/{orderCode} with the channel's own credentials.</summary>
    public async Task<PaymentLinkStatus?> GetPaymentLinkStatusAsync(long orderCode, CancellationToken cancellationToken)
    {
        using var requestMessage = new HttpRequestMessage(HttpMethod.Get, $"{PayOsApiBaseUrl}/{orderCode}");
        requestMessage.Headers.Add("x-client-id", snapshot.ClientId);
        requestMessage.Headers.Add("x-api-key", snapshot.ApiKey);

        using var response = await httpClient.SendAsync(requestMessage, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException(
                $"PayOS (operator) payment status query failed with status {response.StatusCode}: {errorBody}");
        }

        var json = await response.Content.ReadFromJsonAsync<PayOsStatusResponse>(cancellationToken: cancellationToken);
        var data = json?.Data;
        // Never trust a body about another order.
        if (!string.Equals(json?.Code, "00", StringComparison.Ordinal) || data?.OrderCode != orderCode) return null;

        // The payOS docs show "transactions" as {} when there is none, so only an array is read.
        var transaction = data.Transactions is { ValueKind: JsonValueKind.Array } transactions
            && transactions.GetArrayLength() > 0
            ? transactions[0].Deserialize<PayOsStatusTransaction>()
            : null;
        var paid = data.Amount > 0 && data.AmountPaid >= data.Amount;
        return new PaymentLinkStatus(orderCode, data.Amount, data.AmountPaid, data.Status, data.Id,
            transaction?.Reference, paid ? ParsePayOsTime(transaction?.TransactionDateTime) : null);
    }

    /// <summary>payOS sends ISO 8601 with an offset, or "yyyy-MM-dd HH:mm:ss" in Vietnam time (webhook format).</summary>
    private static DateTimeOffset? ParsePayOsTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return new DateTimeOffset(local, TimeSpan.FromHours(7)).ToUniversalTime();
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed.ToUniversalTime()
            : null;
    }

    public Task<RefundSubmissionResult> SubmitRefundAsync(
        RefundSubmissionRequest request,
        CancellationToken cancellationToken) => Task.FromResult(new RefundSubmissionResult(
        false,
        FailureCode: "payment.refund.manual_review_required",
        FailureMessage: "PayOS refunds require manual operations review.",
        IsRetryable: false,
        RequiresManualReview: true));

    private sealed record PayOsCreateResponse(
        [property: JsonPropertyName("code")] string? Code,
        [property: JsonPropertyName("desc")] string? Desc,
        [property: JsonPropertyName("data")] PayOsCreateData? Data);

    private sealed record PayOsCreateData(
        [property: JsonPropertyName("paymentLinkId")] string? PaymentLinkId,
        [property: JsonPropertyName("checkoutUrl")] string? CheckoutUrl,
        [property: JsonPropertyName("qrCode")] string? QrCode,
        [property: JsonPropertyName("expiredAt")] long? ExpiredAt);

    private sealed record PayOsStatusResponse(
        [property: JsonPropertyName("code")] string? Code,
        [property: JsonPropertyName("desc")] string? Desc,
        [property: JsonPropertyName("data")] PayOsStatusData? Data);

    private sealed record PayOsStatusData(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("orderCode")] long OrderCode,
        [property: JsonPropertyName("amount")] long Amount,
        [property: JsonPropertyName("amountPaid")] long AmountPaid,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("transactions")] JsonElement? Transactions);

    private sealed record PayOsStatusTransaction(
        [property: JsonPropertyName("reference")] string? Reference,
        [property: JsonPropertyName("transactionDateTime")] string? TransactionDateTime);

    private sealed record PayOsCancelResponse(
        [property: JsonPropertyName("code")] string? Code,
        [property: JsonPropertyName("desc")] string? Desc);
}