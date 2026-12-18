using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.TripHistory.Common;

/// <summary>Durable refund obligations classify history without rewriting service or payment facts.</summary>
public static class TripRefundHistory
{
    public static IQueryable<long> BookingIds(IApplicationDbContext db) => WholeBookingDirectCases(db).Select(c => c.BookingId)
        .Union(WholeBookingRefunds(db).Where(r => r.Status != RefundStatus.Rejected).Select(r => r.BookingId));

    /// <summary>
    /// BR-158: a refund released by cancelling only some participants belongs to a booking that is
    /// still travelling, so it must not move the whole trip to the Cancelled tab, hide its e-ticket
    /// or block its review. Those refunds stay visible on the booking detail and refund screens.
    /// </summary>
    private static IQueryable<long> PartialCancellationOperationIds(IApplicationDbContext db) =>
        db.BookingParticipants.Where(p => p.CancellationOperationId != null)
            .Select(p => p.CancellationOperationId!.Value);

    private static IQueryable<Refund> WholeBookingRefunds(IApplicationDbContext db) =>
        db.Refunds.Where(r => r.CancellationOperationId == null
            || !PartialCancellationOperationIds(db).Contains(r.CancellationOperationId.Value));

    private static IQueryable<DirectRefundCase> WholeBookingDirectCases(IApplicationDbContext db) =>
        db.DirectRefundCases.Where(c => c.SourceType != DirectRefundCase.SourcePolicyCancellation
            || c.SourceRefId == null
            || !PartialCancellationOperationIds(db).Contains(c.SourceRefId.Value));

    public sealed record State(bool Pending, bool Disputed, decimal CompletedAmount)
    {
        public string DisplayStatus(decimal total) => Disputed ? "RefundDisputed" : Pending ? "RefundPending"
            : CompletedAmount >= total ? "Refunded" : "PartiallyRefunded";
    }

    public static async Task<Dictionary<long, State>> LoadAsync(IApplicationDbContext db, long[] ids, CancellationToken ct)
    {
        var direct = await WholeBookingDirectCases(db).AsNoTracking().Where(c => ids.Contains(c.BookingId))
            .Select(c => new { c.BookingId, Amount = (decimal)c.RefundAmountVnd, Done = c.Status == DirectRefundCase.StatusCompleted, Disputed = c.Status == DirectRefundCase.StatusDisputed }).ToListAsync(ct);
        var legacy = await WholeBookingRefunds(db).AsNoTracking().Where(r => ids.Contains(r.BookingId) && r.Status != RefundStatus.Rejected)
            .Select(r => new { r.BookingId, r.Amount, Done = r.Status == RefundStatus.Processed, Disputed = false }).ToListAsync(ct);
        return direct.Concat(legacy).GroupBy(r => r.BookingId).ToDictionary(g => g.Key,
            g => new State(g.Any(r => !r.Done), g.Any(r => r.Disputed), g.Where(r => r.Done).Sum(r => r.Amount)));
    }
}