using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Invoices.Common;

/// <summary>
/// Assembles a canonical traveler invoice report from existing commerce/payment records
/// (Bookings, PaymentTransactions, TourSchedules, Tours, OperatorProfiles, Users, Vouchers, Tickets)
/// without introducing new database tables or leaking participant identity-document PII.
/// </summary>
public sealed class BookingInvoiceAssembler(IApplicationDbContext dbContext)
{
    private const string PlatformName = "TripMate";

    public async Task<Result<BookingInvoiceResponse>> BuildAsync(
        long bookingId,
        long? requiredTravelerUserId,
        CancellationToken cancellationToken)
    {
        if (bookingId <= 0)
        {
            return Result.Failure<BookingInvoiceResponse>(
                InvoiceErrorCodes.NotFound,
                "Không tìm thấy đơn đặt tour.");
        }

        var booking = await dbContext.Bookings
            .AsNoTracking()
            .Include(b => b.Participants)
            .Include(b => b.TourSchedule)
                .ThenInclude(s => s.Tour)
                    .ThenInclude(t => t.OperatorProfile)
            .FirstOrDefaultAsync(b => b.Id == bookingId, cancellationToken);

        if (booking is null)
        {
            return Result.Failure<BookingInvoiceResponse>(
                InvoiceErrorCodes.NotFound,
                "Không tìm thấy đơn đặt tour.");
        }

        if (requiredTravelerUserId.HasValue && booking.TravelerUserId != requiredTravelerUserId.Value)
        {
            return Result.Failure<BookingInvoiceResponse>(
                InvoiceErrorCodes.NotFound,
                "Không tìm thấy đơn đặt tour.");
        }

        var transactions = await dbContext.PaymentTransactions
            .AsNoTracking()
            .Where(t => t.BookingId == booking.Id && t.Status == PaymentTransactionStatus.Success)
            .OrderBy(t => t.SucceededAtUtc ?? t.CreatedAtUtc)
            .ThenBy(t => t.Id)
            .ToListAsync(cancellationToken);

        var paymentTransactions = transactions
            .Where(t => string.Equals(t.TransactionType, PaymentTransaction.TypePayment, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var refundTransactions = transactions
            .Where(t => string.Equals(t.TransactionType, PaymentTransaction.TypeRefund, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var isPaidBookingStatus = booking.PaymentStatus is PaymentStatus.Paid
            or PaymentStatus.Refunded
            or PaymentStatus.PartiallyRefunded;

        if ((booking.Status == BookingStatus.Expired && !isPaidBookingStatus)
            || (paymentTransactions.Count == 0 && !isPaidBookingStatus))
        {
            return Result.Failure<BookingInvoiceResponse>(
                InvoiceErrorCodes.NotAvailable,
                "Hoá đơn chỉ khả dụng sau khi đơn đặt tour có giao dịch thanh toán thành công.");
        }

        var buyer = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == booking.TravelerUserId)
            .Select(u => new InvoiceBuyerDto(u.FullName, u.Email, u.PhoneNumber))
            .FirstOrDefaultAsync(cancellationToken)
            ?? new InvoiceBuyerDto("Khách hàng TripMate", null, null);

        string? voucherCode = null;
        string? voucherName = null;
        if (booking.VoucherId is long voucherId)
        {
            var voucher = await dbContext.Vouchers
                .AsNoTracking()
                .Where(v => v.Id == voucherId)
                .Select(v => new { v.Code, v.Name })
                .FirstOrDefaultAsync(cancellationToken);
            voucherCode = voucher?.Code;
            voucherName = voucher?.Name;
        }

        string? ticketCode = null;
        try
        {
            ticketCode = await dbContext.Tickets
                .AsNoTracking()
                .Where(t => t.BookingId == booking.Id)
                .OrderByDescending(t => t.Id)
                .Select(t => t.TicketCode)
                .FirstOrDefaultAsync(cancellationToken);
        }
        catch (NotSupportedException)
        {
            // Some lightweight test DbContext implementations do not expose Tickets.
        }

        var schedule = booking.TourSchedule;
        var tour = schedule?.Tour;
        var operatorProfile = tour?.OperatorProfile;

        if (operatorProfile is null && tour is not null)
        {
            operatorProfile = await dbContext.OperatorProfiles
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.UserId == tour.OperatorUserId, cancellationToken);
        }

        var currency = paymentTransactions.FirstOrDefault()?.Currency
            ?? PaymentTransaction.DefaultCurrency;

        var totalPaidFromTx = paymentTransactions.Sum(t => t.Amount);
        var paidAmount = totalPaidFromTx > 0m
            ? totalPaidFromTx
            : (isPaidBookingStatus ? booking.TotalAmount : 0m);
        var remainingAmount = Math.Max(0m, booking.TotalAmount - paidAmount);

        var refundedAmount = refundTransactions.Sum(t => t.Amount);
        if (refundedAmount == 0m && booking.PaymentStatus == PaymentStatus.Refunded)
        {
            refundedAmount = paidAmount;
        }

        var invoiceStatus = ResolveInvoiceStatus(booking.PaymentStatus, paidAmount, booking.TotalAmount);
        if (refundedAmount > 0m && refundedAmount < paidAmount
            && booking.Status is BookingStatus.Confirmed or BookingStatus.Completed)
        {
            // BR-158: some participants were cancelled and refunded while the rest still travel.
            invoiceStatus = InvoiceStatusValues.PartiallyRefunded;
        }
        var bookingCode = string.IsNullOrWhiteSpace(booking.BookingCode)
            ? $"BK-{booking.Id:D6}"
            : booking.BookingCode.Trim();
        var invoiceNumber = $"INV-{bookingCode}";

        var issuedAtUtc = paymentTransactions
            .Select(t => t.SucceededAtUtc ?? t.CreatedAtUtc)
            .DefaultIfEmpty(booking.BookedAtUtc == default ? DateTimeOffset.UtcNow : booking.BookedAtUtc)
            .Max();

        var lineItems = BuildLineItems(booking, schedule, tour);
        var paymentItems = BuildPaymentItems(paymentTransactions, booking.TotalAmount);

        var seller = new InvoiceSellerDto(
            CompanyName: !string.IsNullOrWhiteSpace(operatorProfile?.CompanyName)
                ? operatorProfile.CompanyName
                : PlatformName,
            TaxCode: string.IsNullOrWhiteSpace(operatorProfile?.TaxCode) ? null : operatorProfile.TaxCode,
            BusinessLicenseNo: string.IsNullOrWhiteSpace(operatorProfile?.BusinessLicenseNo)
                ? null
                : operatorProfile.BusinessLicenseNo,
            ContactAddress: operatorProfile?.ContactAddress,
            ContactPhone: operatorProfile?.ContactPhone,
            ContactEmail: operatorProfile?.ContactEmail,
            PlatformName: PlatformName);

        var tourSummary = new InvoiceTourSummaryDto(
            TourId: tour?.Id ?? 0,
            Title: tour?.Title ?? $"Gói tour #{booking.TourScheduleId}",
            DestinationSummary: tour?.DestinationSummary ?? string.Empty,
            DurationDays: tour?.DurationDays ?? 1,
            DepartureStartAtUtc: schedule?.StartAtUtc ?? booking.BookedAtUtc,
            DepartureEndAtUtc: schedule?.EndAtUtc ?? booking.BookedAtUtc,
            MeetingPoint: schedule?.MeetingPoint,
            TicketCode: ticketCode,
            ParticipantCount: booking.Participants.Count > 0 ? booking.Participants.Count : booking.Quantity);

        return Result.Success(new BookingInvoiceResponse(
            InvoiceNumber: invoiceNumber,
            BookingId: booking.Id,
            BookingCode: bookingCode,
            BookingStatus: booking.Status.ToString(),
            PaymentStatus: booking.PaymentStatus.ToString(),
            InvoiceStatus: invoiceStatus,
            IssuedAtUtc: issuedAtUtc,
            BookedAtUtc: booking.BookedAtUtc,
            Currency: currency,
            SubtotalAmount: booking.SubtotalAmount,
            DiscountAmount: booking.DiscountAmount,
            VoucherCode: voucherCode,
            VoucherName: voucherName,
            TotalAmount: booking.TotalAmount,
            PaidAmount: paidAmount,
            RemainingAmount: remainingAmount,
            RefundedAmount: refundedAmount,
            Seller: seller,
            Buyer: buyer,
            Tour: tourSummary,
            LineItems: lineItems,
            Transactions: paymentItems));
    }

    private static string ResolveInvoiceStatus(
        PaymentStatus paymentStatus,
        decimal paidAmount,
        decimal totalAmount)
    {
        if (paymentStatus == PaymentStatus.Refunded)
            return InvoiceStatusValues.Refunded;
        if (paymentStatus == PaymentStatus.PartiallyRefunded)
            return InvoiceStatusValues.PartiallyRefunded;
        if (totalAmount > 0m && paidAmount > 0m && paidAmount < totalAmount)
            return InvoiceStatusValues.DepositPaid;
        return InvoiceStatusValues.Paid;
    }

    private static IReadOnlyList<InvoiceLineItemDto> BuildLineItems(
        Booking booking,
        TourSchedule? schedule,
        Tour? tour)
    {
        var subtotal = booking.SubtotalAmount;

        if (booking.Participants.Count > 0 && schedule is not null && tour is not null)
        {
            var grouped = booking.Participants
                .GroupBy(p => p.ParticipantType)
                .OrderBy(g => g.Key)
                .Select(group =>
                {
                    // The seat price snapshotted at booking time wins over today's schedule price,
                    // which the operator may have changed after the Traveler paid.
                    var unitPrice = group.Select(p => p.ListPrice).FirstOrDefault(price => price.HasValue)
                        ?? schedule.GetEffectivePrice(group.Key, tour.BasePrice);
                    var count = group.Count();
                    return new InvoiceLineItemDto(
                        Description: FormatParticipantDescription(group.Key),
                        ParticipantType: group.Key.ToString(),
                        Quantity: count,
                        UnitPrice: unitPrice,
                        LineTotal: unitPrice * count);
                })
                .ToList();

            if (grouped.Sum(item => item.LineTotal) == subtotal)
            {
                return grouped;
            }
        }

        var quantity = Math.Max(1, booking.Quantity);
        var fallbackUnitPrice = booking.UnitPrice > 0m && booking.UnitPrice * quantity == subtotal
            ? booking.UnitPrice
            : decimal.Round(subtotal / quantity, 2, MidpointRounding.AwayFromZero);

        return
        [
            new InvoiceLineItemDto(
                Description: tour?.Title is { Length: > 0 } title
                    ? $"Vé tham gia tour: {title}"
                    : "Vé tham gia gói tour",
                ParticipantType: "Standard",
                Quantity: quantity,
                UnitPrice: fallbackUnitPrice,
                LineTotal: subtotal),
        ];
    }

    private static IReadOnlyList<InvoicePaymentItemDto> BuildPaymentItems(
        IReadOnlyList<PaymentTransaction> paymentTransactions,
        decimal bookingTotalAmount)
    {
        if (paymentTransactions.Count == 0)
            return [];

        var results = new List<InvoicePaymentItemDto>(paymentTransactions.Count);
        decimal cumulative = 0m;

        for (var i = 0; i < paymentTransactions.Count; i++)
        {
            var tx = paymentTransactions[i];
            cumulative += tx.Amount;

            string stage;
            if (paymentTransactions.Count == 1 && tx.Amount >= bookingTotalAmount)
            {
                stage = InvoicePaymentStageValues.Full;
            }
            else if (i == 0 && tx.Amount < bookingTotalAmount)
            {
                stage = InvoicePaymentStageValues.Deposit;
            }
            else if (cumulative >= bookingTotalAmount)
            {
                stage = InvoicePaymentStageValues.Balance;
            }
            else
            {
                stage = InvoicePaymentStageValues.Deposit;
            }

            var receiptNumber = tx.OrderCode > 0
                ? $"RCP-{tx.OrderCode}"
                : $"RCP-{tx.Id:D6}";

            results.Add(new InvoicePaymentItemDto(
                PaymentId: tx.Id,
                ReceiptNumber: receiptNumber,
                OrderCode: tx.OrderCode,
                Gateway: tx.Gateway.ToString(),
                GatewayTransactionRef: tx.GatewayTransactionRef,
                Amount: tx.Amount,
                Currency: tx.Currency,
                PaidAtUtc: tx.SucceededAtUtc ?? tx.CreatedAtUtc,
                PaymentStage: stage));
        }

        return results;
    }

    private static string FormatParticipantDescription(ParticipantType type) => type switch
    {
        ParticipantType.Adult => "Vé người lớn",
        ParticipantType.Child => "Vé trẻ em",
        ParticipantType.Infant => "Vé em bé",
        _ => "Vé tham gia tour",
    };
}