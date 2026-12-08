using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Admin.StatisticalReports.GetAnalytics;

public sealed record GetAdminAnalyticsQuery : IRequest<Result<AdminAnalyticsDto>>;

public sealed record AnalyticsKpiDto(string Id, string Label, string Value, string HelperText, AnalyticsTrendDto? Trend, string Icon);
public sealed record AnalyticsTrendDto(string Value, bool IsPositive);
public sealed record TimeSeriesPointDto(string Date, string Label, decimal PrimaryValue, decimal? SecondaryValue = null);
public sealed record DonutSegmentDto(string Id, string Label, int Value, int Percentage, string Color);
public sealed record CategoryMetricDto(string Id, string Name, decimal Value, string FormattedValue, int Percentage, string? SecondaryLabel = null);
public sealed record StackedSegmentDto(string Id, string Label, decimal Value, string Color);
public sealed record StackedBarPointDto(string Label, string? Date, IReadOnlyList<StackedSegmentDto> Segments);

public sealed record AdminRevenueCategoryDto(
    IReadOnlyList<AnalyticsKpiDto> Kpis,
    IReadOnlyList<TimeSeriesPointDto> Trend,
    IReadOnlyList<StackedBarPointDto> Composition);

public sealed record AdminBookingsCategoryDto(
    IReadOnlyList<AnalyticsKpiDto> Kpis,
    IReadOnlyList<TimeSeriesPointDto> VolumeTrend,
    IReadOnlyList<DonutSegmentDto> StatusDistribution);

public sealed record AdminServicesCategoryDto(
    IReadOnlyList<AnalyticsKpiDto> Kpis,
    IReadOnlyList<CategoryMetricDto> ByCategory,
    IReadOnlyList<TimeSeriesPointDto> TrendComparison);

public sealed record AdminSystemActivityCategoryDto(
    IReadOnlyList<AnalyticsKpiDto> Kpis,
    IReadOnlyList<TimeSeriesPointDto> ActivityTrend,
    IReadOnlyList<DonutSegmentDto> ActivityComposition);

public sealed record AdminAnalyticsDto(
    IReadOnlyDictionary<string, AdminRevenueCategoryDto> Revenue,
    IReadOnlyDictionary<string, AdminBookingsCategoryDto> Bookings,
    IReadOnlyDictionary<string, AdminServicesCategoryDto> Services,
    IReadOnlyDictionary<string, AdminSystemActivityCategoryDto> SystemActivity);
