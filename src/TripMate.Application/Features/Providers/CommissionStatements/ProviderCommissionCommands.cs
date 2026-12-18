using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Providers.CommissionStatements;

public sealed record ReportCommissionPaymentCommand(
    long StatementId,
    long CurrentUserId,
    string BankTransferReference,
    string? IdempotencyKey = null);

public sealed class ReportCommissionPaymentCommandHandler
{
    public const string PaymentReportedAuditAction = "CommissionPaymentReported";
    private readonly IApplicationDbContext _context;

    public ReportCommissionPaymentCommandHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Result<ProviderStatementItemDto>> HandleAsync(
        ReportCommissionPaymentCommand command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.BankTransferReference))
        {
            return Result<ProviderStatementItemDto>.Failure(
                CommissionStatementErrorCodes.MissingBankReference,
                "Bank transfer reference is required.");
        }

        var normalizedRef = command.BankTransferReference.Trim();
        if (normalizedRef.Length > ServiceCommissionStatement.BankTransferReferenceMaxLength)
        {
            return Result<ProviderStatementItemDto>.Failure(
                CommissionStatementErrorCodes.InvalidInput,
                $"Bank transfer reference cannot exceed {ServiceCommissionStatement.BankTransferReferenceMaxLength} characters.");
        }

        var normalizedIdempotencyKey = string.IsNullOrWhiteSpace(command.IdempotencyKey)
            ? null
            : command.IdempotencyKey.Trim();

        var provider = await _context.ServiceProviders
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.UserId == command.CurrentUserId, cancellationToken);

        if (provider is null)
        {
            return Result<ProviderStatementItemDto>.Failure(
                CommissionStatementErrorCodes.Forbidden,
                "The current account is not linked to a service provider.");
        }

        var statement = await _context.ServiceCommissionStatements
            .FirstOrDefaultAsync(s => s.Id == command.StatementId, cancellationToken);

        if (statement is null)
        {
            return Result<ProviderStatementItemDto>.Failure(
                CommissionStatementErrorCodes.NotFound,
                "Commission statement was not found.");
        }

        // BR-193: Service Provider can only report payment for their own statement
        if (statement.ProviderId != provider.Id)
        {
            return Result<ProviderStatementItemDto>.Failure(
                CommissionStatementErrorCodes.Forbidden,
                "You do not have permission to modify this statement.");
        }

        if (statement.CommissionAmount == 0)
        {
            return Result<ProviderStatementItemDto>.Failure(
                CommissionStatementErrorCodes.InvalidState,
                "No payment is due for this commission statement.");
        }

        if (statement.Status == ServiceCommissionStatement.StatusPaymentReported
            && normalizedIdempotencyKey is not null
            && string.Equals(statement.BankTransferReference, normalizedRef, StringComparison.OrdinalIgnoreCase))
        {
            var priorReports = await _context.AuditLogs
                .AsNoTracking()
                .Where(log => log.ActionType == PaymentReportedAuditAction
                    && log.AffectedEntity == nameof(ServiceCommissionStatement)
                    && log.AffectedEntityId == statement.Id
                    && log.ActorUserId == command.CurrentUserId
                    && log.AfterData != null)
                .Select(log => log.AfterData!)
                .ToListAsync(cancellationToken);

            if (priorReports.Any(data => MatchesIdempotentReport(data, normalizedIdempotencyKey, normalizedRef)))
            {
                return Result<ProviderStatementItemDto>.Success(ToDto(statement));
            }
        }

        // Validate state: must be Issued or Overdue
        if (statement.Status is not (ServiceCommissionStatement.StatusIssued or ServiceCommissionStatement.StatusOverdue))
        {
            return Result<ProviderStatementItemDto>.Failure(
                CommissionStatementErrorCodes.InvalidState,
                "Payment can only be reported for statements in Issued or Overdue status.");
        }

        var nowUtc = DateTimeOffset.UtcNow;
        statement.ReportPayment(command.BankTransferReference, nowUtc);

        if (normalizedIdempotencyKey is not null)
        {
            _context.AuditLogs.Add(new AuditLog(
                actorUserId: command.CurrentUserId,
                actionType: PaymentReportedAuditAction,
                affectedEntity: nameof(ServiceCommissionStatement),
                affectedEntityId: statement.Id,
                createdAtUtc: nowUtc,
                afterData: JsonSerializer.Serialize(new
                {
                    IdempotencyKey = normalizedIdempotencyKey,
                    BankTransferReference = normalizedRef,
                })));
        }

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<ProviderStatementItemDto>.Failure(
                CommissionStatementErrorCodes.InvalidState,
                "The statement was modified concurrently. Please reload and try again.");
        }

        return Result<ProviderStatementItemDto>.Success(ToDto(statement));
    }

    private static bool MatchesIdempotentReport(string afterData, string idempotencyKey, string bankTransferReference)
    {
        try
        {
            using var doc = JsonDocument.Parse(afterData);
            var root = doc.RootElement;
            if (!root.TryGetProperty("IdempotencyKey", out var keyProp)
                || !root.TryGetProperty("BankTransferReference", out var refProp))
            {
                return false;
            }

            return string.Equals(keyProp.GetString(), idempotencyKey, StringComparison.Ordinal)
                && string.Equals(refProp.GetString(), bankTransferReference, StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static ProviderStatementItemDto ToDto(ServiceCommissionStatement statement) =>
        new(
            statement.Id,
            statement.StatementCode,
            statement.Period,
            statement.TotalRequests,
            statement.TotalActualAmount,
            statement.CommissionRate,
            statement.CommissionAmount,
            statement.IssueDate,
            statement.DueDate,
            statement.Status,
            statement.BankTransferReference,
            statement.ReportedAtUtc,
            statement.ConfirmedAtUtc,
            statement.ReceiptNumber);
}