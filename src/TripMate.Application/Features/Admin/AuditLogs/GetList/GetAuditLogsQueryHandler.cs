using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.AuditLogs.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Admin.AuditLogs.GetList;

public class GetAuditLogsQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService)
    : IRequestHandler<GetAuditLogsQuery, Result<PaginatedList<AuditLogSummaryDto>>>
{
    private static readonly TimeSpan VietnamUtcOffset = TimeSpan.FromHours(7);

    internal static IQueryable<AuditLog> ApplyFilters(
        IQueryable<AuditLog> query,
        string? actionType,
        UserRole? actorRole,
        string? affectedEntity,
        DateTimeOffset? fromDateUtc,
        DateTimeOffset? toDateUtc,
        string? keyword)
    {
        if (!string.IsNullOrWhiteSpace(actionType))
        {
            query = query.Where(a => a.ActionType == actionType);
        }

        if (actorRole.HasValue)
        {
            query = query.Where(a => a.ActorUser != null && a.ActorUser.Role == actorRole.Value);
        }

        if (!string.IsNullOrWhiteSpace(affectedEntity))
        {
            query = query.Where(a => a.AffectedEntity == affectedEntity);
        }

        if (fromDateUtc.HasValue)
        {
            query = query.Where(a => a.CreatedAtUtc >= fromDateUtc.Value);
        }

        if (toDateUtc.HasValue)
        {
            query = query.Where(a => a.CreatedAtUtc <= toDateUtc.Value);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            var isNumericKeyword = long.TryParse(kw, out var keywordEntityId);

            query = query.Where(a =>
                (a.ActorUser != null && (
                    EF.Functions.Like(a.ActorUser.Email, $"%{kw}%") ||
                    EF.Functions.Like(a.ActorUser.FullName, $"%{kw}%"))) ||
                EF.Functions.Like(a.ActionType, $"%{kw}%") ||
                EF.Functions.Like(a.AffectedEntity, $"%{kw}%") ||
                (isNumericKeyword && a.AffectedEntityId == keywordEntityId));
        }

        return query
            .OrderByDescending(a => a.CreatedAtUtc)
            .ThenByDescending(a => a.Id);
    }

    public async Task<Result<PaginatedList<AuditLogSummaryDto>>> Handle(
        GetAuditLogsQuery request,
        CancellationToken cancellationToken)
    {
        // 1. Authorization check (SRS 3.1.3 / CR-11, locked MSG126)
        if (currentUserService.UserId is null || currentUserService.Role != "Administrator")
        {
            return Result.Failure<PaginatedList<AuditLogSummaryDto>>(
                AuditLogErrorCodes.Forbidden,
                "You do not have permission to access this function.");
        }

        // 3. Base Query with LEFT JOIN to Users (handles system actions & missing users safely)
        var query = ApplyFilters(
            dbContext.AuditLogs
                .AsNoTracking()
                .Include(a => a.ActorUser)
                .AsQueryable(),
            request.ActionType,
            request.ActorRole,
            request.AffectedEntity,
            request.FromDateUtc,
            request.ToDateUtc,
            request.Keyword);

        // 10. Execute count & paginated fetch
        var totalCount = await query.CountAsync(cancellationToken);

        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 20 : (request.PageSize > 100 ? 100 : request.PageSize);
        long offset = ((long)pageNumber - 1) * pageSize;

        var logs = offset > int.MaxValue
            ? []
            : await query
                .Skip((int)offset)
                .Take(pageSize)
                .ToListAsync(cancellationToken);

        // 11. Project DTO with CR-07 timezone conversion (Asia/Ho_Chi_Minh UTC+7)
        var dtoItems = logs.Select(a => new AuditLogSummaryDto(
            a.Id,
            a.ActionType,
            a.ActorUserId,
            a.ActorUser?.Email,
            a.ActorUser?.FullName ?? "System",
            a.ActorUser?.Role,
            a.AffectedEntity,
            a.AffectedEntityId,
            a.IpAddress,
            a.CreatedAtUtc,
            a.CreatedAtUtc.ToOffset(VietnamUtcOffset).ToString("dd/MM/yyyy HH:mm:ss"),
            a.Result?.ToString()
        )).ToList();

        var result = new PaginatedList<AuditLogSummaryDto>(dtoItems, totalCount, pageNumber, pageSize);
        return Result.Success(result);
    }
}