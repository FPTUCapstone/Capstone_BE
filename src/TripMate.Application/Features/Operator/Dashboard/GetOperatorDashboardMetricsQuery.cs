using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Operator.Dashboard;

public sealed record GetOperatorDashboardMetricsQuery : IRequest<Result<OperatorDashboardMetricsResponse>>;

public sealed record OperatorDashboardMetricsResponse(
    int ActiveTourCount,
    int MonthlyBookingCount,
    decimal MonthlyNetAmount,
    int ActiveCouponCount,
    DateTimeOffset AsOfUtc,
    DateOnly MonthStart,
    DateOnly MonthEndExclusive,
    int UpcomingDepartureCount,
    IReadOnlyList<OperatorUpcomingDepartureSummary> NextDepartures,
    int UnscheduledTourCount,
    int PendingPaymentCount,
    decimal PendingPayoutAmount,
    int RefundsDueSoonCount);

public sealed record OperatorUpcomingDepartureSummary(
    long TourId,
    long ScheduleId,
    string Title,
    DateTimeOffset StartAtUtc);