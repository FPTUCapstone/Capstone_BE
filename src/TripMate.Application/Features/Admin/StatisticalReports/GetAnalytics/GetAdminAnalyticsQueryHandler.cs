using System.Globalization;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.StatisticalReports.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Admin.StatisticalReports.GetAnalytics;

public sealed class GetAdminAnalyticsQueryHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser,
    IDateTimeProvider clock) : IRequestHandler<GetAdminAnalyticsQuery, Result<AdminAnalyticsDto>>
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public async Task<Result<AdminAnalyticsDto>> Handle(GetAdminAnalyticsQuery request, CancellationToken ct)
    {
        if (currentUser.UserId is null || currentUser.Role != nameof(UserRole.Administrator))
            return Result.Failure<AdminAnalyticsDto>(StatisticalReportErrorCodes.Forbidden, "Administrator access is required.");

        var now = clock.UtcNow;

        var revenue7 = await BuildRevenueAsync(now, 7, ct);
        var revenue30 = await BuildRevenueAsync(now, 30, ct);
        var revenue90 = await BuildRevenueAsync(now, 90, ct);

        var bookings7 = await BuildBookingsAsync(now, 7, ct);
        var bookings30 = await BuildBookingsAsync(now, 30, ct);
        var bookings90 = await BuildBookingsAsync(now, 90, ct);

        var services7 = await BuildServicesAsync(now, 7, ct);
        var services30 = await BuildServicesAsync(now, 30, ct);
        var services90 = await BuildServicesAsync(now, 90, ct);

        var system7 = await BuildSystemActivityAsync(now, 7, ct);
        var system30 = await BuildSystemActivityAsync(now, 30, ct);
        var system90 = await BuildSystemActivityAsync(now, 90, ct);

        return Result.Success(new AdminAnalyticsDto(
            new Dictionary<string, AdminRevenueCategoryDto> { ["7D"] = revenue7, ["30D"] = revenue30, ["90D"] = revenue90 },
            new Dictionary<string, AdminBookingsCategoryDto> { ["7D"] = bookings7, ["30D"] = bookings30, ["90D"] = bookings90 },
            new Dictionary<string, AdminServicesCategoryDto> { ["7D"] = services7, ["30D"] = services30, ["90D"] = services90 },
            new Dictionary<string, AdminSystemActivityCategoryDto> { ["7D"] = system7, ["30D"] = system30, ["90D"] = system90 }));
    }

    private async Task<AdminRevenueCategoryDto> BuildRevenueAsync(DateTimeOffset now, int days, CancellationToken ct)
    {
        var since = now.AddDays(-days);
        string rangeLabel = $"{days}D";

        var payments = await db.PaymentTransactions.AsNoTracking()
            .Where(p => p.TransactionType == PaymentTransaction.TypePayment
                && p.Status == PaymentTransactionStatus.Success
                && (p.Booking.Status == BookingStatus.Confirmed || p.Booking.Status == BookingStatus.Completed)
                && p.Booking.PaymentStatus == PaymentStatus.Paid
                && (p.SucceededAtUtc ?? p.CreatedAtUtc) >= since
                && (p.SucceededAtUtc ?? p.CreatedAtUtc) <= now)
            .Select(p => new
            {
                PaidAtUtc = p.SucceededAtUtc ?? p.CreatedAtUtc,
                p.Amount,
                Commission = Math.Round(p.Amount * (p.CommissionRateApplied ?? 0m) / 100m, 2),
            })
            .ToListAsync(ct);

        var refunds = await db.Refunds.AsNoTracking()
            .Where(r => r.Status == RefundStatus.Processed && r.ProcessedAtUtc != null
                && r.ProcessedAtUtc >= since && r.ProcessedAtUtc <= now)
            .Select(r => new { r.ProcessedAtUtc, r.Amount })
            .ToListAsync(ct);

        decimal grossVolume = payments.Sum(p => p.Amount);
        decimal totalCommission = payments.Sum(p => p.Commission);
        decimal totalRefunds = refunds.Sum(r => r.Amount);
        decimal avgBookingValue = payments.Count > 0 ? grossVolume / payments.Count : 0;

        var kpis = new List<AnalyticsKpiDto>
        {
            new("rev-gross", "Tổng doanh thu nền tảng", FormatVnd(grossVolume), $"GMV {rangeLabel}", null, "account_balance_wallet"),
            new("rev-comm", "Hoa hồng nền tảng", FormatVnd(totalCommission), "Phí hoa hồng", null, "payments"),
            new("rev-aov", "Giá trị đơn trung bình", FormatVnd(avgBookingValue), $"{payments.Count} đơn hàng", null, "shopping_bag"),
            new("rev-refund", "Hoàn tiền", FormatVnd(totalRefunds), $"{refunds.Count} lượt hoàn", null, "price_check"),
        };

        var grouped = GroupByTimeBucket(payments, p => p.PaidAtUtc, days);
        var trend = grouped.Select(g => new TimeSeriesPointDto(g.Date, g.Label, g.Items.Sum(p => p.Amount))).ToList();

        var composition = grouped.Select(g =>
        {
            decimal bucketGross = g.Items.Sum(p => p.Amount);
            decimal bucketComm = g.Items.Sum(p => p.Commission);
            return new StackedBarPointDto(g.Label, g.Date, new List<StackedSegmentDto>
            {
                new("payout", "Chi trả TO", bucketGross - bucketComm, "#174B4A"),
                new("comm", "Hoa hồng", bucketComm, "#5B6E69"),
            });
        }).ToList();

        return new AdminRevenueCategoryDto(kpis, trend, composition);
    }

    private async Task<AdminBookingsCategoryDto> BuildBookingsAsync(DateTimeOffset now, int days, CancellationToken ct)
    {
        var since = now.AddDays(-days);
        string rangeLabel = $"{days}D";

        var bookings = await db.Bookings.AsNoTracking()
            .Where(b => b.BookedAtUtc >= since && b.BookedAtUtc <= now)
            .Select(b => new { b.BookedAtUtc, b.Status })
            .ToListAsync(ct);

        int total = bookings.Count;
        int confirmed = bookings.Count(b => b.Status == BookingStatus.Confirmed);
        int completed = bookings.Count(b => b.Status == BookingStatus.Completed);
        int cancelled = bookings.Count(b => b.Status == BookingStatus.Cancelled);
        int pending = bookings.Count(b => b.Status == BookingStatus.PendingPayment || b.Status == BookingStatus.DepositPaid);
        int other = total - confirmed - completed - cancelled - pending;

        decimal confirmRate = total > 0 ? Math.Round((confirmed + completed) * 100m / total, 1) : 0;
        decimal cancelRate = total > 0 ? Math.Round(cancelled * 100m / total, 1) : 0;

        var kpis = new List<AnalyticsKpiDto>
        {
            new("bk-total", "Tổng đơn đặt", $"{total} đơn", $"Trong {rangeLabel}", null, "book_online"),
            new("bk-conf", "Tỉ lệ xác nhận", $"{confirmRate}%", "Đã xác nhận + hoàn thành", null, "verified"),
            new("bk-comp", "Tour hoàn thành", $"{completed} chuyến", "Đã kết thúc", null, "task_alt"),
            new("bk-canc", "Tỉ lệ hủy", $"{cancelRate}%", $"{cancelled} đơn hủy", null, "cancel"),
        };

        var grouped = GroupByTimeBucket(bookings, b => b.BookedAtUtc, days);
        var volumeTrend = grouped.Select(g => new TimeSeriesPointDto(g.Date, g.Label, g.Items.Count)).ToList();

        int safeTotal = Math.Max(total, 1);
        var statusDistribution = new List<DonutSegmentDto>
        {
            new("completed", "Hoàn thành", completed, (int)Math.Round(completed * 100m / safeTotal), "#174B4A"),
            new("confirmed", "Đã xác nhận", confirmed, (int)Math.Round(confirmed * 100m / safeTotal), "#5B6E69"),
            new("pending", "Chờ thanh toán", pending, (int)Math.Round(pending * 100m / safeTotal), "#C88A36"),
            new("cancelled", "Đã hủy", cancelled, (int)Math.Round(cancelled * 100m / safeTotal), "#B96D4C"),
        };

        return new AdminBookingsCategoryDto(kpis, volumeTrend, statusDistribution);
    }

    private async Task<AdminServicesCategoryDto> BuildServicesAsync(DateTimeOffset now, int days, CancellationToken ct)
    {
        var since = now.AddDays(-days);
        string rangeLabel = $"{days}D";

        int activeTours = await db.Tours.CountAsync(t => t.Status == TourStatus.Published, ct);
        int totalTours = await db.Tours.CountAsync(ct);

        var tourBookings = await db.PaymentTransactions.AsNoTracking()
            .Where(p => p.TransactionType == PaymentTransaction.TypePayment
                && p.Status == PaymentTransactionStatus.Success
                && (p.Booking.Status == BookingStatus.Confirmed || p.Booking.Status == BookingStatus.Completed)
                && (p.SucceededAtUtc ?? p.CreatedAtUtc) >= since
                && (p.SucceededAtUtc ?? p.CreatedAtUtc) <= now)
            .Select(p => new
            {
                PaidAtUtc = p.SucceededAtUtc ?? p.CreatedAtUtc,
                p.Amount,
                p.Booking.Quantity,
            })
            .ToListAsync(ct);

        int tourBookingCount = tourBookings.Count;
        decimal tourRevenue = tourBookings.Sum(b => b.Amount);

        var kpis = new List<AnalyticsKpiDto>
        {
            new("srv-active", "Tour đang hoạt động", $"{activeTours} tour", "Đang công khai", null, "inventory_2"),
            new("srv-top", "Tổng tour hệ thống", $"{totalTours} tour", "Toàn bộ tour", null, "tour"),
            new("srv-bookings", "Đơn tour đã thanh toán", $"{tourBookingCount} đơn", $"Trong {rangeLabel}", null, "local_activity"),
            new("srv-revenue", "Doanh thu tour", FormatVnd(tourRevenue), $"Trong {rangeLabel}", null, "payments"),
        };

        int safeTourRevenue = Math.Max((int)tourRevenue, 1);
        var byCategory = new List<CategoryMetricDto>
        {
            new("tours", "Tour du lịch", tourRevenue, FormatVnd(tourRevenue), 100, $"{tourBookingCount} đơn"),
        };

        var grouped = GroupByTimeBucket(tourBookings, b => b.PaidAtUtc, days);
        var trendComparison = grouped.Select(g => new TimeSeriesPointDto(
            g.Date, g.Label, g.Items.Count, g.Items.Sum(x => x.Quantity))).ToList();

        return new AdminServicesCategoryDto(kpis, byCategory, trendComparison);
    }

    private async Task<AdminSystemActivityCategoryDto> BuildSystemActivityAsync(DateTimeOffset now, int days, CancellationToken ct)
    {
        var since = now.AddDays(-days);
        string rangeLabel = $"{days}D";

        int newUsers = await db.Users.CountAsync(u => u.CreatedAtUtc >= since && u.CreatedAtUtc <= now, ct);
        int newTravelers = await db.Users.CountAsync(u => u.Role == UserRole.Traveler && u.CreatedAtUtc >= since && u.CreatedAtUtc <= now, ct);
        int newOperators = await db.Users.CountAsync(u => u.Role == UserRole.TourOperator && u.CreatedAtUtc >= since && u.CreatedAtUtc <= now, ct);

        int bookingActivity = await db.Bookings.CountAsync(b => b.BookedAtUtc >= since && b.BookedAtUtc <= now, ct);
        int reviewActivity = await db.Reviews.CountAsync(r => r.CreatedAtUtc >= since && r.CreatedAtUtc <= now, ct);

        var kpis = new List<AnalyticsKpiDto>
        {
            new("sys-users", "Người dùng mới", $"{newUsers} tài khoản", $"Đăng ký trong {rangeLabel}", null, "person_add"),
            new("sys-travelers", "Du khách mới", $"{newTravelers} du khách", "Tài khoản du khách", null, "route"),
            new("sys-operators", "Nhà điều hành mới", $"{newOperators} TO", "Tài khoản TO", null, "business"),
            new("sys-activity", "Hoạt động đặt tour", $"{bookingActivity} đơn", $"Trong {rangeLabel}", null, "trending_up"),
        };

        var userRegistrations = await db.Users.AsNoTracking()
            .Where(u => u.CreatedAtUtc >= since && u.CreatedAtUtc <= now)
            .Select(u => new { u.CreatedAtUtc })
            .ToListAsync(ct);

        var grouped = GroupByTimeBucket(userRegistrations, u => u.CreatedAtUtc, days);
        var activityTrend = grouped.Select(g => new TimeSeriesPointDto(g.Date, g.Label, g.Items.Count)).ToList();

        int totalActivity = newUsers + bookingActivity + reviewActivity;
        int safeTotalActivity = Math.Max(totalActivity, 1);
        var activityComposition = new List<DonutSegmentDto>
        {
            new("registrations", "Đăng ký mới", newUsers, (int)Math.Round(newUsers * 100m / safeTotalActivity), "#174B4A"),
            new("bookings", "Đặt tour", bookingActivity, (int)Math.Round(bookingActivity * 100m / safeTotalActivity), "#5B6E69"),
            new("reviews", "Đánh giá", reviewActivity, (int)Math.Round(reviewActivity * 100m / safeTotalActivity), "#C88A36"),
        };

        return new AdminSystemActivityCategoryDto(kpis, activityTrend, activityComposition);
    }

    private record TimeBucket<T>(string Date, string Label, List<T> Items);

    private List<TimeBucket<T>> GroupByTimeBucket<T>(List<T> items, Func<T, DateTimeOffset> getDate, int totalDays)
    {
        var now = clock.UtcNow;
        var buckets = new List<TimeBucket<T>>();

        if (totalDays <= 7)
        {
            for (int i = totalDays - 1; i >= 0; i--)
            {
                var dayUtc = now.AddDays(-i);
                var dayVn = dayUtc.ToOffset(VietnamOffset);
                var dateOnly = DateOnly.FromDateTime(dayVn.DateTime);
                string dateStr = dateOnly.ToString("yyyy-MM-dd");
                string label = dayVn.ToString("ddd", Vi);
                var dayStart = dayUtc.Date;
                var dayEnd = dayStart.AddDays(1);
                var bucket = items.Where(x => getDate(x).UtcDateTime >= dayStart && getDate(x).UtcDateTime < dayEnd).ToList();
                buckets.Add(new TimeBucket<T>(dateStr, label, bucket));
            }
        }
        else if (totalDays <= 30)
        {
            int weeks = (totalDays + 6) / 7;
            for (int w = weeks - 1; w >= 0; w--)
            {
                var weekEnd = now.AddDays(-w * 7);
                var weekStart = weekEnd.AddDays(-7);
                string dateStr = DateOnly.FromDateTime(weekStart.ToOffset(VietnamOffset).DateTime).ToString("yyyy-MM-dd");
                string label = $"Tuần {weeks - w}";
                var bucket = items.Where(x => getDate(x) > weekStart && getDate(x) <= weekEnd).ToList();
                buckets.Add(new TimeBucket<T>(dateStr, label, bucket));
            }
        }
        else
        {
            int months = (totalDays + 29) / 30;
            for (int m = months - 1; m >= 0; m--)
            {
                var monthEnd = now.AddDays(-m * 30);
                var monthStart = monthEnd.AddDays(-30);
                var monthVn = monthEnd.ToOffset(VietnamOffset);
                string dateStr = monthVn.ToString("yyyy-MM");
                string label = $"Tháng {monthVn.Month}";
                var bucket = items.Where(x => getDate(x) > monthStart && getDate(x) <= monthEnd).ToList();
                buckets.Add(new TimeBucket<T>(dateStr, label, bucket));
            }
        }

        return buckets;
    }

    private static string FormatVnd(decimal amount)
    {
        if (amount >= 1_000_000_000)
            return $"{amount / 1_000_000_000:N1} tỷ ₫";
        if (amount >= 1_000_000)
            return $"{amount / 1_000_000:N1} triệu ₫";
        return $"{amount:N0} ₫";
    }
}
