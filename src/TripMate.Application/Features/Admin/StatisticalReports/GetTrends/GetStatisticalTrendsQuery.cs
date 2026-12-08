using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Admin.StatisticalReports.GetTrends;

public sealed record GetStatisticalTrendsQuery : IRequest<Result<StatisticalTrendsDto>>;

public sealed record StatisticalTrendsDto(
    IReadOnlyList<MonthlyTrendPointDto> Months);

public sealed record MonthlyTrendPointDto(
    string PeriodKey,
    string Label,
    int NewUsers,
    int NewTravelers,
    int NewOperators,
    int TotalBookings,
    int CompletedBookings,
    int CancelledBookings,
    decimal GrossRevenueVnd,
    decimal CommissionVnd,
    decimal RefundsVnd,
    int ActiveTours,
    int NewReviews);
