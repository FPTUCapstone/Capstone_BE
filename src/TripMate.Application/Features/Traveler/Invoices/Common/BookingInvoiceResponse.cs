namespace TripMate.Application.Features.Traveler.Invoices.Common;

public static class InvoiceStatusValues
{
    public const string Paid = "Paid";
    public const string DepositPaid = "DepositPaid";
    public const string PartiallyRefunded = "PartiallyRefunded";
    public const string Refunded = "Refunded";
}

public static class InvoicePaymentStageValues
{
    public const string Full = "Full";
    public const string Deposit = "Deposit";
    public const string Balance = "Balance";
}

public sealed record BookingInvoiceResponse(
    string InvoiceNumber,
    long BookingId,
    string BookingCode,
    string BookingStatus,
    string PaymentStatus,
    string InvoiceStatus,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset BookedAtUtc,
    string Currency,
    decimal SubtotalAmount,
    decimal DiscountAmount,
    string? VoucherCode,
    string? VoucherName,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal RemainingAmount,
    decimal RefundedAmount,
    InvoiceSellerDto Seller,
    InvoiceBuyerDto Buyer,
    InvoiceTourSummaryDto Tour,
    IReadOnlyList<InvoiceLineItemDto> LineItems,
    IReadOnlyList<InvoicePaymentItemDto> Transactions);

public sealed record InvoiceSellerDto(
    string CompanyName,
    string? TaxCode,
    string? BusinessLicenseNo,
    string? ContactAddress,
    string? ContactPhone,
    string? ContactEmail,
    string PlatformName);

public sealed record InvoiceBuyerDto(
    string FullName,
    string? Email,
    string? PhoneNumber);

public sealed record InvoiceTourSummaryDto(
    long TourId,
    string Title,
    string DestinationSummary,
    int DurationDays,
    DateTimeOffset DepartureStartAtUtc,
    DateTimeOffset DepartureEndAtUtc,
    string? MeetingPoint,
    string? TicketCode,
    int ParticipantCount);

public sealed record InvoiceLineItemDto(
    string Description,
    string ParticipantType,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal);

public sealed record InvoicePaymentItemDto(
    long PaymentId,
    string ReceiptNumber,
    long OrderCode,
    string Gateway,
    string? GatewayTransactionRef,
    decimal Amount,
    string Currency,
    DateTimeOffset PaidAtUtc,
    string PaymentStage);

public sealed record BookingInvoicePdfFile(
    string FileName,
    string ContentType,
    byte[] Bytes);

public sealed record ResendBookingInvoiceEmailResponse(
    string InvoiceNumber,
    string RecipientEmail,
    DateTimeOffset SentAtUtc,
    string DeliveryStatus);
