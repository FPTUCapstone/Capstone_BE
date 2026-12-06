using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.StatisticalReports.Common;
using TripMate.Application.Features.Tours.Shared;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Admin.StatisticalReports.GetDashboard;

public sealed record GetAdminDashboardQuery : IRequest<Result<AdminDashboardDto>>;

public sealed record AdminDashboardDto(
    int Travelers,
    int NewTravelers,
    int PublicTours,
    int TotalTours,
    int ActiveOperators,
    int PendingOperators,
    int ConfirmedBookings,
    DateTimeOffset WindowStartUtc,
    DateTimeOffset AsOfUtc);

public sealed class GetAdminDashboardQueryHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser,
    IDateTimeProvider clock) : IRequestHandler<GetAdminDashboardQuery, Result<AdminDashboardDto>>
{
    public async Task<Result<AdminDashboardDto>> Handle(GetAdminDashboardQuery request, CancellationToken ct)
    {
        if (currentUser.UserId is null || currentUser.Role != nameof(UserRole.Administrator))
            return Result.Failure<AdminDashboardDto>(StatisticalReportErrorCodes.Forbidden, "Administrator access is required.");

        var now = clock.UtcNow;
        var since = now.AddDays(-30);
        var travelers = db.Users.Where(user => user.Role == UserRole.Traveler);
        var operators = db.OperatorProfiles.Where(profile => profile.User.Role == UserRole.TourOperator);

        var confirmedBookings = await db.PaymentTransactions
            .Where(payment => payment.TransactionType == PaymentTransaction.TypePayment
                && payment.Status == PaymentTransactionStatus.Success
                && (payment.Booking.Status == BookingStatus.Confirmed || payment.Booking.Status == BookingStatus.Completed)
                && payment.Booking.PaymentStatus == PaymentStatus.Paid)
            .GroupBy(payment => payment.BookingId)
            .Select(group => group.Max(payment => payment.SucceededAtUtc ?? payment.CreatedAtUtc))
            .CountAsync(paidAt => paidAt >= since && paidAt <= now, ct);

        return Result.Success(new AdminDashboardDto(
            await travelers.CountAsync(ct),
            await travelers.CountAsync(user => user.CreatedAtUtc >= since && user.CreatedAtUtc <= now, ct),
            await db.Tours.CountAsync(TourVisibility.PublicTour(now), ct),
            await db.Tours.CountAsync(ct),
            await operators.CountAsync(profile => profile.ApprovalStatus == OperatorApprovalStatus.Approved
                && profile.User.Status == AccountStatus.Active, ct),
            await operators.CountAsync(profile => profile.ApprovalStatus == OperatorApprovalStatus.PendingApproval, ct),
            confirmedBookings,
            since,
            now));
    }
}
