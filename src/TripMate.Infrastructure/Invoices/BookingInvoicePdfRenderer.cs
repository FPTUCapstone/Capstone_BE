using System.Globalization;

using iText.IO.Font;
using iText.IO.Font.Constants;
using iText.Kernel.Colors;
using iText.Kernel.Font;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Layout;
using iText.Layout.Borders;
using iText.Layout.Element;
using iText.Layout.Properties;

using TripMate.Application.Features.Traveler.Invoices.Common;
using TripMate.Infrastructure.Contracts.Templates;

namespace TripMate.Infrastructure.Invoices;

/// <summary>
/// Renders a Vietnamese Unicode-safe A4 PDF invoice for a paid traveler tour booking
/// using iText7 and the embedded NotoSans-Regular font.
/// </summary>
public sealed class BookingInvoicePdfRenderer : IBookingInvoicePdfRenderer
{
    private static readonly DeviceRgb BrandTeal = new(16, 59, 57);       // #103B39
    private static readonly DeviceRgb BrandTealLight = new(232, 243, 241);
    private static readonly DeviceRgb InkDark = new(24, 34, 48);
    private static readonly DeviceRgb InkMuted = new(96, 112, 128);
    private static readonly DeviceRgb BorderLight = new(222, 229, 235);
    private static readonly DeviceRgb RowAlt = new(248, 250, 252);
    private static readonly DeviceRgb SuccessGreen = new(21, 128, 61);
    private static readonly DeviceRgb WarningAmber = new(180, 83, 9);

    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    private static readonly Lazy<byte[]?> CachedFontBytes = new(() =>
    {
        try
        {
            return PdfAcroFormContractTemplateProcessor.LoadFontBytes();
        }
        catch
        {
            return null;
        }
    });

    public byte[] Render(BookingInvoiceResponse invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);

        using var output = new MemoryStream();
        using (var writer = new PdfWriter(output))
        using (var pdf = new PdfDocument(writer))
        using (var doc = new Document(pdf, PageSize.A4))
        {
            doc.SetMargins(28, 32, 28, 32);

            var font = CreateFont();
            doc.SetFont(font);
            doc.SetFontColor(InkDark);
            doc.SetFontSize(9.5f);

            AddHeaderBanner(doc, font, invoice);
            AddPartyInfoGrid(doc, font, invoice);
            AddTourSummaryBox(doc, font, invoice);
            AddLineItemsTable(doc, font, invoice);
            AddTotalsBlock(doc, font, invoice);
            AddPaymentTransactionsTable(doc, font, invoice);
            AddFooter(doc, font, invoice);
        }

        return output.ToArray();
    }

    private static PdfFont CreateFont()
    {
        var bytes = CachedFontBytes.Value;
        if (bytes is not null)
        {
            return PdfFontFactory.CreateFont(
                bytes,
                PdfEncodings.IDENTITY_H,
                PdfFontFactory.EmbeddingStrategy.FORCE_EMBEDDED);
        }

        return PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
    }

    private static void AddHeaderBanner(Document doc, PdfFont font, BookingInvoiceResponse invoice)
    {
        var banner = new Table(UnitValue.CreatePercentArray([58f, 42f]))
            .UseAllAvailableWidth()
            .SetBackgroundColor(BrandTeal)
            .SetMarginBottom(14);

        var left = new Cell()
            .SetBorder(Border.NO_BORDER)
            .SetPadding(14)
            .Add(new Paragraph("TRIPMATE")
                .SetFont(font)
                .SetFontSize(10)
                .SetFontColor(new DeviceRgb(167, 243, 208))
                .SetMarginBottom(2))
            .Add(new Paragraph("HOÁ ĐƠN THANH TOÁN DỊCH VỤ TOUR")
                .SetFont(font)
                .SetFontSize(14.5f)
                .SetFontColor(ColorConstants.WHITE)
                .SetMarginBottom(2))
            .Add(new Paragraph("Báo cáo xác nhận thanh toán điện tử")
                .SetFont(font)
                .SetFontSize(8.5f)
                .SetFontColor(new DeviceRgb(203, 232, 227)));

        var right = new Cell()
            .SetBorder(Border.NO_BORDER)
            .SetPadding(14)
            .SetTextAlignment(TextAlignment.RIGHT)
            .Add(new Paragraph($"Số hoá đơn: {invoice.InvoiceNumber}")
                .SetFont(font)
                .SetFontSize(9.5f)
                .SetFontColor(ColorConstants.WHITE)
                .SetMarginBottom(2))
            .Add(new Paragraph($"Mã đặt tour: {invoice.BookingCode}")
                .SetFont(font)
                .SetFontSize(8.5f)
                .SetFontColor(new DeviceRgb(203, 232, 227))
                .SetMarginBottom(2))
            .Add(new Paragraph($"Ngày xuất: {FormatVietnamDateTime(invoice.IssuedAtUtc)}")
                .SetFont(font)
                .SetFontSize(8.5f)
                .SetFontColor(new DeviceRgb(203, 232, 227))
                .SetMarginBottom(2))
            .Add(new Paragraph($"Trạng thái: {FormatInvoiceStatus(invoice.InvoiceStatus)}")
                .SetFont(font)
                .SetFontSize(8.5f)
                .SetFontColor(new DeviceRgb(167, 243, 208)));

        banner.AddCell(left);
        banner.AddCell(right);
        doc.Add(banner);
    }

    private static void AddPartyInfoGrid(Document doc, PdfFont font, BookingInvoiceResponse invoice)
    {
        var grid = new Table(UnitValue.CreatePercentArray([50f, 50f]))
            .UseAllAvailableWidth()
            .SetMarginBottom(12);

        var sellerCell = new Cell()
            .SetBorder(new SolidBorder(BorderLight, 0.75f))
            .SetPadding(10)
            .Add(SectionLabel(font, "ĐƠN VỊ CUNG CẤP DỊCH VỤ"))
            .Add(BodyLine(font, invoice.Seller.CompanyName, 10f, InkDark));

        if (!string.IsNullOrWhiteSpace(invoice.Seller.TaxCode))
            sellerCell.Add(BodyLine(font, $"Mã số thuế: {invoice.Seller.TaxCode}", 8.5f, InkMuted));
        if (!string.IsNullOrWhiteSpace(invoice.Seller.BusinessLicenseNo))
            sellerCell.Add(BodyLine(font, $"GPKD lữ hành: {invoice.Seller.BusinessLicenseNo}", 8.5f, InkMuted));
        if (!string.IsNullOrWhiteSpace(invoice.Seller.ContactAddress))
            sellerCell.Add(BodyLine(font, $"Địa chỉ: {invoice.Seller.ContactAddress}", 8.5f, InkMuted));
        if (!string.IsNullOrWhiteSpace(invoice.Seller.ContactPhone))
            sellerCell.Add(BodyLine(font, $"Điện thoại: {invoice.Seller.ContactPhone}", 8.5f, InkMuted));
        if (!string.IsNullOrWhiteSpace(invoice.Seller.ContactEmail))
            sellerCell.Add(BodyLine(font, $"Email: {invoice.Seller.ContactEmail}", 8.5f, InkMuted));

        var buyerCell = new Cell()
            .SetBorder(new SolidBorder(BorderLight, 0.75f))
            .SetPadding(10)
            .Add(SectionLabel(font, "THÔNG TIN KHÁCH HÀNG"))
            .Add(BodyLine(font, invoice.Buyer.FullName, 10f, InkDark));

        if (!string.IsNullOrWhiteSpace(invoice.Buyer.Email))
            buyerCell.Add(BodyLine(font, $"Email: {invoice.Buyer.Email}", 8.5f, InkMuted));
        if (!string.IsNullOrWhiteSpace(invoice.Buyer.PhoneNumber))
            buyerCell.Add(BodyLine(font, $"Điện thoại: {invoice.Buyer.PhoneNumber}", 8.5f, InkMuted));
        buyerCell.Add(BodyLine(font, $"Ngày đặt tour: {FormatVietnamDateTime(invoice.BookedAtUtc)}", 8.5f, InkMuted));
        if (!string.IsNullOrWhiteSpace(invoice.Tour.TicketCode))
            buyerCell.Add(BodyLine(font, $"Mã vé điện tử: {invoice.Tour.TicketCode}", 8.5f, BrandTeal));

        grid.AddCell(sellerCell);
        grid.AddCell(buyerCell);
        doc.Add(grid);
    }

    private static void AddTourSummaryBox(Document doc, PdfFont font, BookingInvoiceResponse invoice)
    {
        var box = new Table(UnitValue.CreatePercentArray([100f]))
            .UseAllAvailableWidth()
            .SetBackgroundColor(BrandTealLight)
            .SetKeepTogether(true)
            .SetMarginBottom(12);

        var cell = new Cell()
            .SetBorder(new SolidBorder(BorderLight, 0.75f))
            .SetPadding(10)
            .Add(SectionLabel(font, "CHI TIẾT GÓI TOUR"))
            .Add(BodyLine(font, invoice.Tour.Title, 10.5f, InkDark));

        var metaParts = new List<string>
        {
            $"Khởi hành: {FormatVietnamDateTime(invoice.Tour.DepartureStartAtUtc)}",
            $"Kết thúc: {FormatVietnamDateTime(invoice.Tour.DepartureEndAtUtc)}",
            $"Số khách: {invoice.Tour.ParticipantCount}",
        };
        if (invoice.Tour.DurationDays > 0)
            metaParts.Add($"Thời lượng: {invoice.Tour.DurationDays} ngày");

        cell.Add(BodyLine(font, string.Join("  •  ", metaParts), 8.5f, InkMuted));

        if (!string.IsNullOrWhiteSpace(invoice.Tour.DestinationSummary))
            cell.Add(BodyLine(font, $"Điểm đến: {invoice.Tour.DestinationSummary}", 8.5f, InkMuted));
        if (!string.IsNullOrWhiteSpace(invoice.Tour.MeetingPoint))
            cell.Add(BodyLine(font, $"Điểm tập trung: {invoice.Tour.MeetingPoint}", 8.5f, InkMuted));

        box.AddCell(cell);
        doc.Add(box);
    }

    private static void AddLineItemsTable(Document doc, PdfFont font, BookingInvoiceResponse invoice)
    {
        doc.Add(SectionLabel(font, "CHI TIẾT HẠNG MỤC THANH TOÁN").SetMarginBottom(4));

        var table = new Table(UnitValue.CreatePercentArray([44f, 12f, 22f, 22f]))
            .UseAllAvailableWidth()
            .SetMarginBottom(10);

        AddHeaderCell(table, font, "Hạng mục", TextAlignment.LEFT);
        AddHeaderCell(table, font, "SL", TextAlignment.CENTER);
        AddHeaderCell(table, font, "Đơn giá", TextAlignment.RIGHT);
        AddHeaderCell(table, font, "Thành tiền", TextAlignment.RIGHT);

        for (var i = 0; i < invoice.LineItems.Count; i++)
        {
            var item = invoice.LineItems[i];
            var bg = i % 2 == 1 ? RowAlt : ColorConstants.WHITE;

            table.AddCell(BodyCell(font, item.Description, TextAlignment.LEFT, bg));
            table.AddCell(BodyCell(font, item.Quantity.ToString(CultureInfo.InvariantCulture), TextAlignment.CENTER, bg));
            table.AddCell(BodyCell(font, FormatMoney(item.UnitPrice, invoice.Currency), TextAlignment.RIGHT, bg));
            table.AddCell(BodyCell(font, FormatMoney(item.LineTotal, invoice.Currency), TextAlignment.RIGHT, bg));
        }

        doc.Add(table);
    }

    private static void AddTotalsBlock(Document doc, PdfFont font, BookingInvoiceResponse invoice)
    {
        var totals = new Table(UnitValue.CreatePercentArray([55f, 45f]))
            .UseAllAvailableWidth()
            .SetKeepTogether(true)
            .SetMarginBottom(14);

        var noteCell = new Cell()
            .SetBorder(Border.NO_BORDER)
            .SetPaddingRight(12)
            .Add(new Paragraph("Ghi chú:")
                .SetFont(font)
                .SetFontSize(8.5f)
                .SetFontColor(InkMuted)
                .SetMarginBottom(2))
            .Add(new Paragraph(
                "Đây là báo cáo hoá đơn thanh toán điện tử do nền tảng TripMate lập dựa trên giao dịch đã được xác nhận. " +
                "Quý khách có thể xuất trình mã vé điện tử khi làm thủ tục tham gia tour.")
                .SetFont(font)
                .SetFontSize(8f)
                .SetFontColor(InkMuted));

        var summaryTable = new Table(UnitValue.CreatePercentArray([54f, 46f])).UseAllAvailableWidth();
        AddSummaryRow(summaryTable, font, "Tạm tính:", FormatMoney(invoice.SubtotalAmount, invoice.Currency), InkMuted, InkDark, 9f);

        if (invoice.DiscountAmount > 0m)
        {
            var voucherLabel = !string.IsNullOrWhiteSpace(invoice.VoucherCode)
                ? $"Giảm giá ({invoice.VoucherCode}):"
                : "Giảm giá khuyến mãi:";
            AddSummaryRow(summaryTable, font, voucherLabel, $"-{FormatMoney(invoice.DiscountAmount, invoice.Currency)}", InkMuted, SuccessGreen, 9f);
        }

        AddSummaryRow(summaryTable, font, "Tổng giá trị đơn:", FormatMoney(invoice.TotalAmount, invoice.Currency), InkDark, InkDark, 10f);
        AddSummaryRow(summaryTable, font, "Đã thanh toán:", FormatMoney(invoice.PaidAmount, invoice.Currency), SuccessGreen, SuccessGreen, 10.5f);

        if (invoice.RemainingAmount > 0m)
        {
            AddSummaryRow(summaryTable, font, "Số dư còn lại:", FormatMoney(invoice.RemainingAmount, invoice.Currency), WarningAmber, WarningAmber, 9.5f);
        }

        if (invoice.RefundedAmount > 0m)
        {
            AddSummaryRow(summaryTable, font, "Đã hoàn tiền:", FormatMoney(invoice.RefundedAmount, invoice.Currency), InkMuted, InkDark, 9f);
        }

        var summaryWrapper = new Cell()
            .SetBorder(new SolidBorder(BorderLight, 0.75f))
            .SetBackgroundColor(RowAlt)
            .SetPadding(8)
            .Add(summaryTable);

        totals.AddCell(noteCell);
        totals.AddCell(summaryWrapper);
        doc.Add(totals);
    }

    private static void AddPaymentTransactionsTable(Document doc, PdfFont font, BookingInvoiceResponse invoice)
    {
        if (invoice.Transactions.Count == 0)
            return;

        doc.Add(SectionLabel(font, "LỊCH SỬ GIAO DỊCH THANH TOÁN").SetMarginBottom(4));

        var table = new Table(UnitValue.CreatePercentArray([20f, 16f, 16f, 24f, 24f]))
            .UseAllAvailableWidth()
            .SetMarginBottom(14);

        AddHeaderCell(table, font, "Mã biên lai", TextAlignment.LEFT);
        AddHeaderCell(table, font, "Đợt thanh toán", TextAlignment.LEFT);
        AddHeaderCell(table, font, "Cổng TT", TextAlignment.CENTER);
        AddHeaderCell(table, font, "Thời gian", TextAlignment.LEFT);
        AddHeaderCell(table, font, "Số tiền", TextAlignment.RIGHT);

        for (var i = 0; i < invoice.Transactions.Count; i++)
        {
            var tx = invoice.Transactions[i];
            var bg = i % 2 == 1 ? RowAlt : ColorConstants.WHITE;

            var receiptText = !string.IsNullOrWhiteSpace(tx.GatewayTransactionRef)
                ? $"{tx.ReceiptNumber}\n({tx.GatewayTransactionRef})"
                : tx.ReceiptNumber;

            table.AddCell(BodyCell(font, receiptText, TextAlignment.LEFT, bg, 8f));
            table.AddCell(BodyCell(font, FormatPaymentStage(tx.PaymentStage), TextAlignment.LEFT, bg, 8.5f));
            table.AddCell(BodyCell(font, tx.Gateway, TextAlignment.CENTER, bg, 8.5f));
            table.AddCell(BodyCell(font, FormatVietnamDateTime(tx.PaidAtUtc), TextAlignment.LEFT, bg, 8.5f));
            table.AddCell(BodyCell(font, FormatMoney(tx.Amount, tx.Currency), TextAlignment.RIGHT, bg, 8.5f));
        }

        doc.Add(table);
    }

    private static void AddFooter(Document doc, PdfFont font, BookingInvoiceResponse invoice)
    {
        var line = new Table(UnitValue.CreatePercentArray([100f]))
            .UseAllAvailableWidth()
            .SetMarginTop(6);

        var cell = new Cell()
            .SetBorder(Border.NO_BORDER)
            .SetBorderTop(new SolidBorder(BorderLight, 0.75f))
            .SetPaddingTop(8)
            .SetTextAlignment(TextAlignment.CENTER)
            .Add(new Paragraph($"TripMate — Hoá đơn điện tử {invoice.InvoiceNumber} • Cảm ơn Quý khách đã đồng hành cùng TripMate!")
                .SetFont(font)
                .SetFontSize(8f)
                .SetFontColor(InkMuted));

        line.AddCell(cell);
        doc.Add(line);
    }

    private static Paragraph SectionLabel(PdfFont font, string text) =>
        new Paragraph(text)
            .SetFont(font)
            .SetFontSize(8f)
            .SetFontColor(BrandTeal)
            .SetMarginBottom(3);

    private static Paragraph BodyLine(PdfFont font, string text, float size, Color color) =>
        new Paragraph(text)
            .SetFont(font)
            .SetFontSize(size)
            .SetFontColor(color)
            .SetMarginBottom(1.5f);

    private static void AddHeaderCell(Table table, PdfFont font, string text, TextAlignment alignment)
    {
        table.AddHeaderCell(new Cell()
            .SetBackgroundColor(BrandTeal)
            .SetBorder(new SolidBorder(BrandTeal, 0.5f))
            .SetPadding(6)
            .SetTextAlignment(alignment)
            .Add(new Paragraph(text)
                .SetFont(font)
                .SetFontSize(8.5f)
                .SetFontColor(ColorConstants.WHITE)));
    }

    private static Cell BodyCell(PdfFont font, string text, TextAlignment alignment, Color background, float size = 9f) =>
        new Cell()
            .SetBackgroundColor(background)
            .SetBorder(new SolidBorder(BorderLight, 0.5f))
            .SetPadding(6)
            .SetTextAlignment(alignment)
            .Add(new Paragraph(text)
                .SetFont(font)
                .SetFontSize(size)
                .SetFontColor(InkDark));

    private static void AddSummaryRow(
        Table table,
        PdfFont font,
        string label,
        string value,
        Color labelColor,
        Color valueColor,
        float fontSize)
    {
        table.AddCell(new Cell()
            .SetBorder(Border.NO_BORDER)
            .SetPaddingTop(2)
            .SetPaddingBottom(2)
            .Add(new Paragraph(label).SetFont(font).SetFontSize(fontSize).SetFontColor(labelColor)));

        table.AddCell(new Cell()
            .SetBorder(Border.NO_BORDER)
            .SetPaddingTop(2)
            .SetPaddingBottom(2)
            .SetTextAlignment(TextAlignment.RIGHT)
            .Add(new Paragraph(value).SetFont(font).SetFontSize(fontSize).SetFontColor(valueColor)));
    }

    private static string FormatMoney(decimal amount, string currency)
    {
        var formatted = string.Format(CultureInfo.GetCultureInfo("vi-VN"), "{0:N0}", decimal.Round(amount, 0, MidpointRounding.AwayFromZero));
        var normalized = string.IsNullOrWhiteSpace(currency) ? "VND" : currency.Trim().ToUpperInvariant();
        return normalized == "VND" ? $"{formatted} ₫" : $"{formatted} {normalized}";
    }

    private static string FormatVietnamDateTime(DateTimeOffset utc)
    {
        var vn = utc.ToOffset(VietnamOffset);
        return $"{vn:dd/MM/yyyy HH:mm} (GMT+7)";
    }

    private static string FormatInvoiceStatus(string status) => status switch
    {
        InvoiceStatusValues.Paid => "Đã thanh toán đủ",
        InvoiceStatusValues.DepositPaid => "Đã đặt cọc",
        InvoiceStatusValues.PartiallyRefunded => "Đã hoàn tiền một phần",
        InvoiceStatusValues.Refunded => "Đã hoàn tiền",
        _ => status,
    };

    private static string FormatPaymentStage(string stage) => stage switch
    {
        InvoicePaymentStageValues.Full => "Thanh toán toàn bộ",
        InvoicePaymentStageValues.Deposit => "Đặt cọc giữ chỗ",
        InvoicePaymentStageValues.Balance => "Tất toán số dư",
        _ => stage,
    };
}
