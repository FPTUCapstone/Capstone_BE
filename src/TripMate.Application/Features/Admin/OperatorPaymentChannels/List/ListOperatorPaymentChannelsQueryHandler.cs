using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.OperatorPaymentChannels.Common;
using TripMate.Application.Features.Operator.PaymentChannels.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Admin.OperatorPaymentChannels.List;

public sealed class ListOperatorPaymentChannelsQueryHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser)
    : IRequestHandler<ListOperatorPaymentChannelsQuery, Result<AdminChannelListDto>>
{
    public async Task<Result<AdminChannelListDto>> Handle(
        ListOperatorPaymentChannelsQuery request, CancellationToken cancellationToken)
    {
        if (currentUser.Role != nameof(UserRole.Administrator))
        {
            return Result.Failure<AdminChannelListDto>(
                PaymentChannelErrorCodes.Forbidden, "Administrator access is required.");
        }

        var query = db.OperatorPaymentChannels.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(request.StatusFilter))
            query = query.Where(c => c.Status == request.StatusFilter);

        var total = await query.CountAsync(cancellationToken);
        var pageSize = PaginationPolicy.ClampPageSize(request.PageSize);
        var page = PaginationPolicy.NormalizePage(request.Page);

        if (!PaginationPolicy.TryComputeOffset(page, pageSize, out var offset) || offset >= total)
        {
            return Result.Success(new AdminChannelListDto([], total, page, pageSize));
        }

        var rows = await query
            .OrderByDescending(c => c.UpdatedAtUtc)
            .ThenByDescending(c => c.Id)
            .Skip(offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        // The owner is a Tour Operator or a Service Provider: resolve a readable name per owner id in separate small
        // queries (a single COALESCE would mix the columns' different collations).
        var ownerIds = rows.Select(c => c.TourOperatorUserId).Distinct().ToList();
        var providerNames = await db.ServiceProviders.AsNoTracking()
            .Where(p => p.UserId != null && ownerIds.Contains(p.UserId.Value))
            .Select(p => new { UserId = p.UserId!.Value, p.Name })
            .ToListAsync(cancellationToken);
        var companyNames = await db.OperatorProfiles.AsNoTracking()
            .Where(o => ownerIds.Contains(o.UserId))
            .Select(o => new { o.UserId, o.CompanyName })
            .ToListAsync(cancellationToken);
        var userNames = await db.Users.AsNoTracking()
            .Where(u => ownerIds.Contains(u.Id))
            .Select(u => new { UserId = u.Id, u.FullName })
            .ToListAsync(cancellationToken);
        string? OwnerName(long userId) =>
            providerNames.FirstOrDefault(p => p.UserId == userId)?.Name
            ?? companyNames.FirstOrDefault(o => o.UserId == userId)?.CompanyName
            ?? userNames.FirstOrDefault(u => u.UserId == userId)?.FullName;

        var items = rows.Select(c => new AdminChannelDto(
                c.Id,
                c.OpaqueId,
                c.TourOperatorUserId,
                OwnerName(c.TourOperatorUserId),
                c.Status,
                c.ChannelVersion,
                c.BeneficiaryAccountNumber == null ? null : "••••" + (c.BeneficiaryAccountNumber.Length <= 4 ? c.BeneficiaryAccountNumber : c.BeneficiaryAccountNumber[^4..]),
                c.BeneficiaryAccountName,
                c.BeneficiaryBankCode,
                c.WebhookRegisteredAtUtc,
                c.ConnectedAtUtc,
                c.LastVerifiedAtUtc,
                c.CreatedAtUtc,
                c.UpdatedAtUtc))
            .ToList();

        return Result.Success(new AdminChannelListDto(items, total, page, pageSize));
    }
}