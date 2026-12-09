using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Payouts.DailySettlement.Reads;

/// <summary>TM-246 (BR-189): a Tour Operator's own unrecovered debt and when it would trigger the
/// automatic lock, so the Web dashboard can warn before the lock rather than after. Read-only,
/// scoped to the signed-in operator; the lock rule itself is unchanged.</summary>
public sealed record GetOperatorOutstandingDebtQuery : IRequest<Result<OperatorOutstandingDebtDto>>;

/// <param name="HasOutstandingDebt">True when at least one debt still has an unrecovered amount.</param>
/// <param name="OutstandingAmountVnd">Sum of the unrecovered amount over every open debt.</param>
/// <param name="OldestIncurredAtUtc">When the oldest open debt was incurred; BR-189 counts from it.</param>
/// <param name="AutoLockAtUtc">Oldest incurred time plus <see cref="DailyPayoutAutoLock.UnrecoveredDebtGracePeriod"/>.</param>
/// <param name="DaysUntilAutoLock">Whole days left, rounded up, never below 0.</param>
public sealed record OperatorOutstandingDebtDto(
    bool HasOutstandingDebt,
    decimal OutstandingAmountVnd,
    DateTimeOffset? OldestIncurredAtUtc,
    DateTimeOffset? AutoLockAtUtc,
    int? DaysUntilAutoLock);

public sealed class GetOperatorOutstandingDebtQueryHandler(
    IApplicationDbContext dbContext, ICurrentUserService currentUserService, IDateTimeProvider clock)
    : IRequestHandler<GetOperatorOutstandingDebtQuery, Result<OperatorOutstandingDebtDto>>
{
    public async Task<Result<OperatorOutstandingDebtDto>> Handle(
        GetOperatorOutstandingDebtQuery request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is null || currentUserService.Role != nameof(UserRole.TourOperator))
            return Result.Failure<OperatorOutstandingDebtDto>(DailyPayoutErrorCodes.Forbidden, DailyPayoutErrorCodes.ForbiddenMessage);

        var operatorId = currentUserService.UserId.Value;

        var open = await dbContext.TourOperatorDebts.AsNoTracking()
            .Where(d => d.TourOperatorUserId == operatorId && d.RecoveredAmount < d.Amount)
            .Select(d => new { d.Amount, d.RecoveredAmount, d.IncurredAtUtc })
            .ToListAsync(cancellationToken);

        if (open.Count == 0)
            return Result.Success(new OperatorOutstandingDebtDto(false, 0m, null, null, null));

        var oldest = open.Min(d => d.IncurredAtUtc);
        var autoLockAt = oldest + DailyPayoutAutoLock.UnrecoveredDebtGracePeriod;
        var daysLeft = Math.Max(0, (int)Math.Ceiling((autoLockAt - clock.UtcNow).TotalDays));

        return Result.Success(new OperatorOutstandingDebtDto(
            true, open.Sum(d => d.Amount - d.RecoveredAmount), oldest, autoLockAt, daysLeft));
    }
}