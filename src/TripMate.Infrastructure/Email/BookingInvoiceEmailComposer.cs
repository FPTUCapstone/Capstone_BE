using System.Globalization;
using System.Net;
using System.Text;

using TripMate.Application.Features.Traveler.Invoices.Common;

namespace TripMate.Infrastructure.Email;

internal sealed record BookingInvoiceEmailContent(
    string Subject,
    string TextBody,
    string HtmlBody,
    string AttachmentFileName);

internal static class BookingInvoiceEmailComposer
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public static BookingInvoiceEmailContent Compose(BookingInvoiceResponse invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);

        var subject = $"[TripMate] Hoá đơn thanh toán {invoice.InvoiceNumber} — {invoice.Tour.Title}";
        var fileName = $"TripMate-Invoice-{SanitizeFileName(invoice.InvoiceNumber)}.pdf";
        var issuedVn = invoice.IssuedAtUtc.ToOffset(VietnamOffset).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        var departureVn = invoice.Tour.DepartureStartAtUtc.ToOffset(VietnamOffset).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        var paidText = FormatMoney(invoice.PaidAmount, invoice.Currency);
        var totalText = FormatMoney(invoice.TotalAmount, invoice.Currency);
        var remainingText = FormatMoney(invoice.RemainingAmount, invoice.Currency);
        var statusLabel = FormatStatus(invoice.InvoiceStatus);

        var text = new StringBuilder()
            .AppendLine($"Xin chào {invoice.Buyer.FullName},")
            .AppendLine()
            .AppendLine("Cảm ơn bạn đã thanh toán trên nền tảng TripMate. Dưới đây là báo cáo hoá đơn cho đơn đặt tour của bạn:")
            .AppendLine()
            .AppendLine($"- Số hoá đơn: {invoice.InvoiceNumber}")
            .AppendLine($"- Mã đặt tour: {invoice.BookingCode}")
            .AppendLine($"- Gói tour: {invoice.Tour.Title}")
            .AppendLine($"- Đơn vị tổ chức: {invoice.Seller.CompanyName}")
            .AppendLine($"- Khởi hành: {departureVn} (GMT+7)")
            .AppendLine($"- Số khách: {invoice.Tour.ParticipantCount}")
            .AppendLine($"- Tổng giá trị đơn: {totalText}")
            .AppendLine($"- Số tiền đã thanh toán: {paidText}");

        if (invoice.RemainingAmount > 0m)
        {
            text.AppendLine($"- Số dư còn lại: {remainingText}");
        }

        if (!string.IsNullOrWhiteSpace(invoice.Tour.TicketCode))
        {
            text.AppendLine($"- Mã vé điện tử: {invoice.Tour.TicketCode}");
        }

        text.AppendLine($"- Trạng thái: {statusLabel}")
            .AppendLine($"- Thời điểm xuất hoá đơn: {issuedVn} (GMT+7)")
            .AppendLine()
            .AppendLine("Tệp hoá đơn chi tiết định dạng PDF được đính kèm trong email này để bạn dễ dàng lưu trữ hoặc đối chiếu.")
            .AppendLine()
            .AppendLine("Trân trọng,")
            .AppendLine("Đội ngũ TripMate");

        static string Encode(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
        var html = new StringBuilder()
            .AppendLine("<!DOCTYPE html><html lang=\"vi\"><body style=\"margin:0;padding:24px;background:#f4f7f6;font-family:Arial,Helvetica,sans-serif;color:#182230;\">")
            .AppendLine("<div style=\"max-width:600px;margin:0 auto;background:#ffffff;border-radius:16px;overflow:hidden;border:1px solid #dce5e3;\">")
            .AppendLine("<div style=\"background:#103B39;padding:24px;color:#ffffff;\">")
            .AppendLine("<div style=\"font-size:11px;letter-spacing:1.2px;text-transform:uppercase;color:#a7f3d0;font-weight:bold;\">TripMate</div>")
            .AppendLine("<h1 style=\"margin:6px 0 4px;font-size:20px;\">Hoá Đơn Thanh Toán Điện Tử</h1>")
            .AppendLine($"<p style=\"margin:0;font-size:13px;color:#cde7e2;\">Số hoá đơn: <strong>{Encode(invoice.InvoiceNumber)}</strong> • Mã đặt tour: <strong>{Encode(invoice.BookingCode)}</strong></p>")
            .AppendLine("</div>")
            .AppendLine("<div style=\"padding:24px;\">")
            .AppendLine($"<p style=\"margin:0 0 12px;font-size:14px;\">Xin chào <strong>{Encode(invoice.Buyer.FullName)}</strong>,</p>")
            .AppendLine("<p style=\"margin:0 0 18px;font-size:13.5px;color:#475569;line-height:1.5;\">TripMate xác nhận giao dịch thanh toán của bạn đã hoàn tất. Bản hoá đơn PDF chi tiết được đính kèm theo email này.</p>")
            .AppendLine("<table style=\"width:100%;border-collapse:collapse;font-size:13px;margin-bottom:16px;\">")
            .AppendLine(HtmlRow("Gói tour", Encode(invoice.Tour.Title)))
            .AppendLine(HtmlRow("Nhà điều hành", Encode(invoice.Seller.CompanyName)))
            .AppendLine(HtmlRow("Khởi hành", $"{Encode(departureVn)} (GMT+7)"))
            .AppendLine(HtmlRow("Số khách", invoice.Tour.ParticipantCount.ToString(CultureInfo.InvariantCulture)))
            .AppendLine(HtmlRow("Trạng thái", Encode(statusLabel)))
            .AppendLine(HtmlRow("Tổng giá trị", Encode(totalText)))
            .AppendLine(HtmlRow("Đã thanh toán", $"<strong style=\"color:#15803d;font-size:15px;\">{Encode(paidText)}</strong>"));

        if (invoice.RemainingAmount > 0m)
        {
            html.AppendLine(HtmlRow("Số dư còn lại", $"<strong style=\"color:#b45309;\">{Encode(remainingText)}</strong>"));
        }

        if (!string.IsNullOrWhiteSpace(invoice.Tour.TicketCode))
        {
            html.AppendLine(HtmlRow("Mã vé điện tử", $"<code>{Encode(invoice.Tour.TicketCode)}</code>"));
        }

        html.AppendLine("</table>")
            .AppendLine($"<p style=\"margin:16px 0 0;font-size:12px;color:#64748b;\">Xuất lúc {Encode(issuedVn)} (GMT+7). Cảm ơn bạn đã tin chọn TripMate!</p>")
            .AppendLine("</div></div></body></html>");

        return new BookingInvoiceEmailContent(subject, text.ToString(), html.ToString(), fileName);
    }

    private static string HtmlRow(string label, string htmlValue) =>
        $"<tr><td style=\"padding:8px 0;border-bottom:1px solid #eef2f4;color:#64748b;\">{WebUtility.HtmlEncode(label)}</td>" +
        $"<td style=\"padding:8px 0;border-bottom:1px solid #eef2f4;text-align:right;color:#0f172a;font-weight:600;\">{htmlValue}</td></tr>";

    private static string FormatMoney(decimal amount, string currency)
    {
        var formatted = string.Format(CultureInfo.GetCultureInfo("vi-VN"), "{0:N0}", decimal.Round(amount, 0, MidpointRounding.AwayFromZero));
        var normalized = string.IsNullOrWhiteSpace(currency) ? "VND" : currency.Trim().ToUpperInvariant();
        return normalized == "VND" ? $"{formatted} ₫" : $"{formatted} {normalized}";
    }

    private static string FormatStatus(string status) => status switch
    {
        InvoiceStatusValues.Paid => "Đã thanh toán đủ",
        InvoiceStatusValues.DepositPaid => "Đã đặt cọc",
        InvoiceStatusValues.PartiallyRefunded => "Đã hoàn tiền một phần",
        InvoiceStatusValues.Refunded => "Đã hoàn tiền",
        _ => status,
    };

    private static string SanitizeFileName(string value)
    {
        var chars = value.Trim()
            .Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            .ToArray();
        return chars.Length > 0 ? new string(chars) : "Invoice";
    }
}
