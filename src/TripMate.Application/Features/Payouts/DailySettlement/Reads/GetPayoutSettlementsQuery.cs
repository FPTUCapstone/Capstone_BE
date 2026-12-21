using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Payouts.DailySettlement;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Payouts.DailySettlement.Reads;

/// <summary>UC-72: Staff/Administrator read-only list of settlements, filterable by status and
/// run-date range. Read-only — PC-01/PC-02 of UC-72 (no record is modified).</summary>
public sealed record GetPayoutSettlementsQuery(
    string? Status = null,
    DateOnly? RunDateFrom = null,
    DateOnly? RunDateTo = null,
    int PageNumber = 1,
    int PageSize = GetPayoutSettlementsQuery.DefaultPageSize)
    : IRequest<Result<PayoutSettlementsResponseDto>>
{
    public const int DefaultPageSize = 20;
    public const int MaximumPageSize = 100;
}

public sealed record PayoutSettlementListItemDto(
    long? SettlementId,
    long? BatchId,
    long BookingId,
    long TourOperatorUserId,
    DateOnly? RunDate,
    string Kind,
    decimal PayoutAmount,
    string Status,
    string? TransferReference,
    string? BookingCode = null);

public sealed record PayoutSettlementsResponseDto(
    int PageNumber, int PageSize, int TotalCount, IReadOnlyList<PayoutSettlementListItemDto> Items);

/// <summary>UC-72 (SRS v12 §3.9.9.1): a status this query synthesizes for display — never a real
/// <see cref="TripMate.Domain.Entities.PayoutSettlementStatus"/> persisted on any batch or
/// settlement, since no such row exists yet for a booking still Awaiting its Window.</summary>
public static class PayoutSettlementDisplayStatus
{
    public const string AwaitingWindow = "Awaiting Window";
}

public sealed class GetPayoutSettlementsQueryHandler(
    IApplicationDbContext dbContext, ICurrentUserService currentUserService,
    DailyPayoutEligibilityReader eligibilityReader, IDateTimeProvider dateTimeProvider)
    : IRequestHandler<GetPayoutSettlementsQuery, Result<PayoutSettlementsResponseDto>>
{
    public async Task<Result<PayoutSettlementsResponseDto>> Handle(GetPayoutSettlementsQuery request, CancellationToken cancellationToken)
    {
        if (currentUserService.Role != nameof(UserRole.Staff) && currentUserService.Role != nameof(UserRole.Administrator))
            return Result.Failure<PayoutSettlementsResponseDto>(DailyPayoutErrorCodes.Forbidden, DailyPayoutErrorCodes.ForbiddenMessage);

        var pageSize = PaginationPolicy.ClampPageSize(request.PageSize, GetPayoutSettlementsQuery.MaximumPageSize);
        var pageNumber = PaginationPolicy.NormalizePage(request.PageNumber);

        var statusFilter = string.IsNullOrWhiteSpace(request.Status) ? null : request.Status;
        var hasDateFilter = request.RunDateFrom is not null || request.RunDateTo is not null;

        List<PayoutSettlementListItemDto> awaitingRows = [];

        // Awaiting Window rows have no RunDate, so a date-range filter can never match one —
        // and asking for a status other than Awaiting Window excludes them anyway.
        if (!hasDateFilter && (statusFilter is null || statusFilter == PayoutSettlementDisplayStatus.AwaitingWindow))
        {
            var awaitingBookings = await eligibilityReader.LoadAwaitingWindowBookingsAsync(dateTimeProvider.UtcNow, cancellationToken);
            awaitingRows = awaitingBookings.Select(b => new PayoutSettlementListItemDto(
                SettlementId: null, BatchId: null, b.BookingId, b.TourOperatorUserId, RunDate: null, b.Kind,
                PayoutAmount: DailyPayoutAmountCalculator.CalculateAdvanceAmount(b.PaidAmount),
                PayoutSettlementDisplayStatus.AwaitingWindow, TransferReference: null)).ToList();
        }

        var includePersisted = statusFilter != PayoutSettlementDisplayStatus.AwaitingWindow;
        IQueryable<Domain.Entities.PayoutSettlement>? persistedQuery = null;
        int persistedCount = 0;

        if (includePersisted)
        {
            persistedQuery = dbContext.PayoutSettlements.AsNoTracking().AsQueryable();
            if (statusFilter is not null)
                persistedQuery = persistedQuery.Where(s => s.Status == statusFilter);
            if (request.RunDateFrom is { } from)
                persistedQuery = persistedQuery.Where(s => s.RunDate >= from);
            if (request.RunDateTo is { } to)
                persistedQuery = persistedQuery.Where(s => s.RunDate <= to);

            persistedCount = await persistedQuery.CountAsync(cancellationToken);
        }

        var totalCount = awaitingRows.Count + persistedCount;
        if (!PaginationPolicy.TryComputeOffset(pageNumber, pageSize, out var offset) || offset >= totalCount)
        {
            return Result.Success(new PayoutSettlementsResponseDto(pageNumber, pageSize, totalCount, []));
        }

        var items = new List<PayoutSettlementListItemDto>(pageSize);
        if (offset < awaitingRows.Count)
        {
            items.AddRange(awaitingRows.Skip(offset).Take(pageSize));
        }

        var remaining = pageSize - items.Count;
        if (remaining > 0 && persistedQuery is not null)
        {
            var persistedOffset = Math.Max(0, offset - awaitingRows.Count);
            if (persistedOffset < persistedCount)
            {
                var settlements = await persistedQuery
                    .OrderByDescending(s => s.RunDate).ThenBy(s => s.Id)
                    .Skip(persistedOffset)
                    .Take(remaining)
                    .Select(s => new PayoutSettlementListItemDto(
                        s.Id, s.BatchId, s.BookingId, s.TourOperatorUserId, s.RunDate, s.Kind, s.PayoutAmount, s.Status, s.TransferReference))
                    .ToListAsync(cancellationToken);
                items.AddRange(settlements);
            }
        }

        if (items.Count > 0)
        {
            var bookingIds = items.Select(x => x.BookingId).Distinct().ToList();
            var bookingCodes = await dbContext.Bookings.AsNoTracking()
                .Where(b => bookingIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, b => b.BookingCode, cancellationToken);
            items = items.Select(item => item with { BookingCode = bookingCodes.GetValueOrDefault(item.BookingId) }).ToList();
        }

        return Result.Success(new PayoutSettlementsResponseDto(pageNumber, pageSize, totalCount, items));
    }
}