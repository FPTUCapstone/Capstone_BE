using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Coupons.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Coupons.List;

public sealed record ListOperatorCouponsPagedQuery(
    string? Status = null,
    string? Search = null,
    int Page = PaginationPolicy.DefaultPage,
    int PageSize = ListOperatorCouponsPagedQuery.DefaultPageSize)
    : IRequest<Result<OperatorCouponPageResponse>>
{
    public const int DefaultPageSize = 10;
    public const int MaxPageSize = PaginationPolicy.MaxPageSize;
    public const int MaxSearchLength = 200;

    public const string StatusAll = "All";
    public const string StatusActive = "Active";
    public const string StatusScheduled = "Scheduled";
    public const string StatusInactive = "Inactive";
    public const string StatusExpired = "Expired";
}

public sealed record OperatorCouponTabCountsDto(
    int All,
    int Active,
    int Scheduled,
    int Inactive,
    int Expired);

public sealed record OperatorCouponPageResponse(
    IReadOnlyList<OperatorCouponResponse> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    OperatorCouponTabCountsDto TabCounts,
    int TotalRedemptions = 0);

public sealed class ListOperatorCouponsPagedQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock)
    : IRequestHandler<ListOperatorCouponsPagedQuery, Result<OperatorCouponPageResponse>>
{
    public async Task<Result<OperatorCouponPageResponse>> Handle(
        ListOperatorCouponsPagedQuery request,
        CancellationToken cancellationToken)
    {
        if (!currentUser.UserId.HasValue)
        {
            return Denied();
        }

        var operatorId = currentUser.UserId.Value;
        var eligible = await dbContext.OperatorProfiles.AsNoTracking().AnyAsync(
            profile => profile.UserId == operatorId
                && profile.ApprovalStatus == OperatorApprovalStatus.Approved
                && profile.User.Role == UserRole.TourOperator
                && profile.User.Status == AccountStatus.Active,
            cancellationToken);
        if (!eligible)
        {
            return Denied();
        }

        if (request.Page < 1 || request.PageSize is < 1 or > ListOperatorCouponsPagedQuery.MaxPageSize
            || request.Search?.Length > ListOperatorCouponsPagedQuery.MaxSearchLength)
        {
            return Result.Failure<OperatorCouponPageResponse>(
                CouponErrorCodes.InvalidFilter,
                "Invalid coupon pagination or filter parameters.");
        }

        var normalizedStatus = string.IsNullOrWhiteSpace(request.Status)
            ? null
            : request.Status.Trim();
        if (normalizedStatus is not null
            && !string.Equals(normalizedStatus, ListOperatorCouponsPagedQuery.StatusAll, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(normalizedStatus, ListOperatorCouponsPagedQuery.StatusActive, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(normalizedStatus, ListOperatorCouponsPagedQuery.StatusScheduled, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(normalizedStatus, ListOperatorCouponsPagedQuery.StatusInactive, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(normalizedStatus, ListOperatorCouponsPagedQuery.StatusExpired, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<OperatorCouponPageResponse>(
                CouponErrorCodes.InvalidFilter,
                "The status filter is not a valid coupon status.");
        }

        var now = clock.UtcNow;
        var operatorScope = dbContext.Vouchers.AsNoTracking()
            .Where(voucher => voucher.OwnerOperatorUserId == operatorId);

        var statusSnapshots = await operatorScope
            .Select(voucher => new { voucher.Status, voucher.ValidFromUtc, voucher.ValidToUtc, voucher.UsedCount })
            .ToListAsync(cancellationToken);

        int activeCount = 0, scheduledCount = 0, inactiveCount = 0, expiredCount = 0, totalRedemptions = 0;
        foreach (var snap in statusSnapshots)
        {
            totalRedemptions += snap.UsedCount;
            if (snap.Status == VoucherStatus.Expired || snap.ValidToUtc <= now)
            {
                expiredCount++;
            }
            else if (snap.Status == VoucherStatus.Disabled)
            {
                inactiveCount++;
            }
            else if (snap.ValidFromUtc > now)
            {
                scheduledCount++;
            }
            else
            {
                activeCount++;
            }
        }

        var tabCounts = new OperatorCouponTabCountsDto(
            statusSnapshots.Count,
            activeCount,
            scheduledCount,
            inactiveCount,
            expiredCount);

        var query = operatorScope;
        if (normalizedStatus is not null
            && !string.Equals(normalizedStatus, ListOperatorCouponsPagedQuery.StatusAll, StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(normalizedStatus, ListOperatorCouponsPagedQuery.StatusExpired, StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(voucher => voucher.Status == VoucherStatus.Expired || voucher.ValidToUtc <= now);
            }
            else if (string.Equals(normalizedStatus, ListOperatorCouponsPagedQuery.StatusInactive, StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(voucher => voucher.Status == VoucherStatus.Disabled && voucher.ValidToUtc > now);
            }
            else if (string.Equals(normalizedStatus, ListOperatorCouponsPagedQuery.StatusScheduled, StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(voucher => voucher.Status == VoucherStatus.Active && voucher.ValidToUtc > now && voucher.ValidFromUtc > now);
            }
            else if (string.Equals(normalizedStatus, ListOperatorCouponsPagedQuery.StatusActive, StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(voucher => voucher.Status == VoucherStatus.Active && voucher.ValidToUtc > now && voucher.ValidFromUtc <= now);
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            query = query.Where(voucher => voucher.Code.Contains(term) || voucher.Name.Contains(term));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var totalPages = PaginationPolicy.ComputeTotalPages(totalCount, request.PageSize);
        if (!PaginationPolicy.TryComputeOffset(request.Page, request.PageSize, out var offset) || offset >= totalCount)
        {
            return Result.Success(new OperatorCouponPageResponse(
                [],
                request.Page,
                request.PageSize,
                totalCount,
                totalPages,
                tabCounts,
                totalRedemptions));
        }

        var pageCoupons = await query
            .Include(voucher => voucher.ApplicableTours)
            .OrderByDescending(voucher => voucher.UpdatedAtUtc)
            .ThenByDescending(voucher => voucher.Id)
            .Skip(offset)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);

        var items = pageCoupons.Select(OperatorCouponResponse.From).ToArray();
        return Result.Success(new OperatorCouponPageResponse(
            items,
            request.Page,
            request.PageSize,
            totalCount,
            totalPages,
            tabCounts,
            totalRedemptions));
    }

    private static Result<OperatorCouponPageResponse> Denied() =>
        Result.Failure<OperatorCouponPageResponse>(
            CouponErrorCodes.OperatorAccessRequired,
            "An active approved Tour Operator account is required.");
}
