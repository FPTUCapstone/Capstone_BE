using System.Text;

using FluentAssertions;

using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas.Parser;

using TripMate.Application.Features.Traveler.Invoices.Common;
using TripMate.Infrastructure.Invoices;
using TripMate.Infrastructure.Services;

namespace TripMate.Infrastructure.UnitTests.Invoices;

public sealed class BookingInvoicePdfRendererTests
{
    [Fact]
    public void Render_ProducesValidVietnamesePdfWithExpectedContentAndSinglePage()
    {
        var renderer = new BookingInvoicePdfRenderer();
        var now = new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

        var invoice = new BookingInvoiceResponse(
            InvoiceNumber: "INV-BK-20261207-00001",
            BookingId: 42,
            BookingCode: "BK-20261207-00001",
            BookingStatus: "Confirmed",
            PaymentStatus: "Paid",
            InvoiceStatus: InvoiceStatusValues.Paid,
            IssuedAtUtc: now,
            BookedAtUtc: now.AddMinutes(-15),
            Currency: "VND",
            SubtotalAmount: 3_500_000m,
            DiscountAmount: 500_000m,
            VoucherCode: "WINTER500",
            VoucherName: "Ưu đãi mùa đông",
            TotalAmount: 3_000_000m,
            PaidAmount: 3_000_000m,
            RemainingAmount: 0m,
            RefundedAmount: 0m,
            Seller: new InvoiceSellerDto(
                CompanyName: "Công ty Du lịch Biển Xanh",
                TaxCode: "0401234567",
                BusinessLicenseNo: "48-123/2025/TCDL-GP",
                ContactAddress: "123 Bạch Đằng, Hải Châu, Đà Nẵng",
                ContactPhone: "02363888999",
                ContactEmail: "billing@bienxanh.vn",
                PlatformName: "TripMate"),
            Buyer: new InvoiceBuyerDto(
                FullName: "Nguyễn Văn An",
                Email: "an.nguyen@test.local",
                PhoneNumber: "0901234567"),
            Tour: new InvoiceTourSummaryDto(
                TourId: 10,
                Title: "Tour Đà Nẵng - Hội An 3N2Đ",
                DestinationSummary: "Đà Nẵng, Hội An",
                DurationDays: 3,
                DepartureStartAtUtc: now.AddDays(5),
                DepartureEndAtUtc: now.AddDays(8),
                MeetingPoint: "Sân bay Quốc tế Đà Nẵng",
                TicketCode: "TK-000042",
                ParticipantCount: 2),
            LineItems:
            [
                new InvoiceLineItemDto("Vé người lớn", "Adult", 1, 2_000_000m, 2_000_000m),
                new InvoiceLineItemDto("Vé trẻ em", "Child", 1, 1_500_000m, 1_500_000m),
            ],
            Transactions:
            [
                new InvoicePaymentItemDto(
                    PaymentId: 77,
                    ReceiptNumber: "RCP-900001",
                    OrderCode: 900001,
                    Gateway: "PayOS",
                    GatewayTransactionRef: "FT263410001",
                    Amount: 3_000_000m,
                    Currency: "VND",
                    PaidAtUtc: now,
                    PaymentStage: InvoicePaymentStageValues.Full),
            ]);

        var bytes = renderer.Render(invoice);

        bytes.Length.Should().BeGreaterThan(1000);
        Encoding.ASCII.GetString(bytes, 0, 5).Should().Be("%PDF-");

        using var reader = new PdfReader(new MemoryStream(bytes));
        using var pdf = new PdfDocument(reader);
        pdf.GetNumberOfPages().Should().Be(1);

        var extracted = PdfTextExtractor.GetTextFromPage(pdf.GetPage(1));
        extracted.Should().Contain("HOÁ ĐƠN THANH TOÁN DỊCH VỤ TOUR");
        extracted.Should().Contain("INV-BK-20261207-00001");
        extracted.Should().Contain("Công ty Du lịch Biển Xanh");
        extracted.Should().Contain("0401234567");
        extracted.Should().Contain("Nguyễn Văn An");
        extracted.Should().Contain("Tour Đà Nẵng - Hội An 3N2Đ");
        extracted.Should().Contain("WINTER500");
        extracted.Should().Contain("RCP-900001");
        extracted.Should().Contain("3.000.000");
    }

    [Fact]
    public void BookingInvoiceEmailCooldown_BlocksWithinWindowAllowsAfterWindowAndSupportsRelease()
    {
        var cooldown = new BookingInvoiceEmailCooldown();
        var t0 = new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

        cooldown.TryAcquire(10, t0, out var retry1).Should().BeTrue();
        retry1.Should().Be(0);

        cooldown.TryAcquire(10, t0.AddSeconds(20), out var retry2).Should().BeFalse();
        retry2.Should().Be(40);

        cooldown.Release(10, t0);
        cooldown.TryAcquire(10, t0.AddSeconds(21), out var retryAfterRelease).Should().BeTrue();
        retryAfterRelease.Should().Be(0);

        cooldown.TryAcquire(10, t0.AddSeconds(82), out var retry3).Should().BeTrue();
        retry3.Should().Be(0);
    }
}
