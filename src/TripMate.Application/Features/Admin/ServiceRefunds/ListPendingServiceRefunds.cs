using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Admin.ServiceRefunds;

/// <summary>
/// TM-231 §12.4 D5: Staff visibility of service-booking refunds the provider still owes (spec P6). Staff can review disputed transfers separately. <paramref name="OlderThanDays"/> keeps only the
/// refunds waiting at least that long (P6 uses 3 days).
/// </summary>
public sealed record ListPendingServiceRefunds(int? OlderThanDays = null, int PageNumber = 1,
    int PageSize = ListPendingServiceRefunds.DefaultPageSize) : IRequest<Result<PendingServiceRefundPage>>
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxOlderThanDays = 365;
}

/// <summary>No traveler contact details: Staff only needs to see who owes what and for how long.</summary>
public sealed record PendingServiceRefundItem(long BookingId, string RequestCode, long ServiceId, string ServiceName,
    string ProviderName, string Status, string? CancelledBy, decimal AmountPaid, decimal RefundAmount,
    DateTimeOffset PendingSinceUtc, int DaysPending, decimal RefundReported = 0, string? RefundReference = null,
    DateTimeOffset? RefundDisputedAt = null, string? RefundVersion = null);

public sealed record PendingServiceRefundPage(IReadOnlyList<PendingServiceRefundItem> Items, int TotalCount,
    int PageNumber, int PageSize);

public sealed class ListPendingServiceRefundsHandler(IApplicationDbContext db, ICurrentUserService current,
    IDateTimeProvider clock) : IRequestHandler<ListPendingServiceRefunds, Result<PendingServiceRefundPage>>
{
    public async Task<Result<PendingServiceRefundPage>> Handle(ListPendingServiceRefunds request, CancellationToken token)
    {
        if (current.UserId is not long staffId || current.Role != nameof(UserRole.Staff)
            || !await db.Users.AnyAsync(user => user.Id == staffId && user.Role == UserRole.Staff
                && user.Status == AccountStatus.Active && !user.MustChangePassword, token))
            return Result.Failure<PendingServiceRefundPage>(ProviderRequestErrors.Forbidden,
                "An active Staff account is required.");
        if (request.OlderThanDays is < 0 or > ListPendingServiceRefunds.MaxOlderThanDays
            || request.PageNumber < 1 || request.PageNumber > 1_000_000
            || request.PageSize is < 1 or > ListPendingServiceRefunds.MaxPageSize)
            return Result.Failure<PendingServiceRefundPage>(ProviderRequestErrors.InvalidInput,
                "The refund filters are invalid.");

        var now = clock.UtcNow;
        // A refund is pending since the later of the cancellation and the last successful payment: a duplicate (C11) or
        // a late payment on a cancelled booking (C10) opens a refund at the moment the money arrives. The schema keeps
        // no separate refund-opened time, so the booking's own dates are the fallback for rows without an attempt.
        var withLastPayment = db.ServiceBookings.AsNoTracking()
            .Where(booking => booking.RefundStatus == ServiceBooking.RefundStatusPending)
            .Select(booking => new
            {
                booking.Id,
                booking.ServiceId,
                ServiceName = booking.Service.Name,
                ProviderName = db.ServiceProviders.Where(provider => booking.RespondedByUserId != null
                    && provider.UserId == booking.RespondedByUserId).Select(provider => provider.Name)
                    .FirstOrDefault() ?? booking.Service.Provider.Name,
                booking.Status,
                booking.CancelledBy,
                booking.AmountPaid,
                RefundAmount = booking.RefundAmount - booking.RefundSettled,
                booking.RefundReported,
                booking.RefundReference,
                booking.RefundDisputedAt,
                booking.RowVersion,
                booking.CancelledAtUtc,
                booking.PaidAtUtc,
                booking.CreatedAtUtc,
                LastPaymentAtUtc = db.ServicePaymentAttempts
                    .Where(attempt => attempt.ServiceBookingId == booking.Id && attempt.Status == ServicePaymentAttempt.Success)
                    .Max(attempt => (DateTimeOffset?)attempt.UpdatedAtUtc),
            });
        var refunds = withLastPayment.Select(row => new
        {
            row.Id,
            row.ServiceId,
            row.ServiceName,
            row.ProviderName,
            row.Status,
            row.CancelledBy,
            row.AmountPaid,
            row.RefundAmount,
            row.RefundReported,
            row.RefundReference,
            row.RefundDisputedAt,
            row.RowVersion,
            Since = row.CancelledAtUtc != null && (row.LastPaymentAtUtc == null || row.CancelledAtUtc > row.LastPaymentAtUtc)
                ? row.CancelledAtUtc
                : (row.LastPaymentAtUtc ?? row.PaidAtUtc ?? row.CreatedAtUtc),
        });
        if (request.OlderThanDays is int days)
        {
            var cutoff = now.AddDays(-days);
            refunds = refunds.Where(row => row.Since <= cutoff);
        }

        var total = await refunds.CountAsync(token);
        long offset = ((long)request.PageNumber - 1) * request.PageSize;
        if (offset > int.MaxValue)
            return Result.Success(new PendingServiceRefundPage([], total, request.PageNumber, request.PageSize));

        var rows = await refunds.OrderByDescending(row => row.RefundDisputedAt != null).ThenBy(row => row.Since).ThenBy(row => row.Id)
            .Skip((int)offset).Take(request.PageSize).ToListAsync(token);

        var items = rows.Select(row => new PendingServiceRefundItem(row.Id, $"SR-{row.Id}", row.ServiceId,
            row.ServiceName, row.ProviderName, row.Status, row.CancelledBy, row.AmountPaid, row.RefundAmount,
            row.Since!.Value, Math.Max(0, (int)(now - row.Since.Value).TotalDays), row.RefundReported, row.RefundReference, row.RefundDisputedAt, Convert.ToBase64String(row.RowVersion))).ToList();
        return Result.Success(new PendingServiceRefundPage(items, total, request.PageNumber, request.PageSize));
    }
}