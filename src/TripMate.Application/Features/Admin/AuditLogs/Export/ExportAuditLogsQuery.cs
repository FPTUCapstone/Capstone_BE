using System.Globalization;
using System.Text;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.AuditLogs.Common;
using TripMate.Application.Features.Admin.AuditLogs.GetList;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Admin.AuditLogs.Export;

public sealed record ExportAuditLogsQuery(
    string? ActionType = null,
    UserRole? ActorRole = null,
    string? AffectedEntity = null,
    DateTimeOffset? FromDateUtc = null,
    DateTimeOffset? ToDateUtc = null,
    string? Keyword = null)
    : IRequest<Result<ExportedAuditLogFileDto>>;

public sealed record ExportedAuditLogFileDto(
    byte[] Content,
    string ContentType,
    string FileName);

public sealed class ExportAuditLogsQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService)
    : IRequestHandler<ExportAuditLogsQuery, Result<ExportedAuditLogFileDto>>
{
    private const int MaxExportRows = 10_000;
    private static readonly TimeSpan VietnamUtcOffset = TimeSpan.FromHours(7);

    public async Task<Result<ExportedAuditLogFileDto>> Handle(
        ExportAuditLogsQuery request,
        CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is null || currentUserService.Role != nameof(UserRole.Administrator))
        {
            return Result.Failure<ExportedAuditLogFileDto>(
                AuditLogErrorCodes.Forbidden,
                "You do not have permission to access this function.");
        }

        var query = GetAuditLogsQueryHandler.ApplyFilters(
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

        var logs = await query
            .Take(MaxExportRows)
            .ToListAsync(cancellationToken);

        var sb = new StringBuilder();
        sb.AppendLine("Id,Timestamp(UTC+7),ActionType,ActorEmail,ActorName,ActorRole,AffectedEntity,AffectedEntityId,IpAddress,Result");
        foreach (var log in logs)
        {
            sb.AppendLine(string.Join(',',
                Csv(log.Id.ToString(CultureInfo.InvariantCulture)),
                Csv(log.CreatedAtUtc.ToOffset(VietnamUtcOffset).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)),
                Csv(log.ActionType),
                Csv(log.ActorUser?.Email),
                Csv(log.ActorUser?.FullName ?? "System"),
                Csv(log.ActorUser?.Role.ToString()),
                Csv(log.AffectedEntity),
                Csv(log.AffectedEntityId?.ToString(CultureInfo.InvariantCulture)),
                Csv(log.IpAddress),
                Csv(log.Result?.ToString())));
        }

        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var bytes = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);

        var stamp = DateTimeOffset.UtcNow.ToOffset(VietnamUtcOffset).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return Result.Success(new ExportedAuditLogFileDto(
            bytes,
            "text/csv; charset=utf-8",
            $"audit-logs-{stamp}.csv"));
    }

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sanitized = value;
        if (sanitized[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            sanitized = "'" + sanitized;
        }

        if (sanitized.IndexOfAny([',', '"', '\r', '\n']) >= 0)
        {
            return $"\"{sanitized.Replace("\"", "\"\"")}\"";
        }

        return sanitized;
    }
}
