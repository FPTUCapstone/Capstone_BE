using System.Globalization;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.CommissionStatements;

public sealed record DirectCommissionGenerationSummary(string Period, int GeneratedCount, int SkippedCount, int FailedCount);
public sealed record DirectCommissionOverdueSummary(int MarkedOverdueCount);

public interface IDirectCommissionStatementAutomationService
{
    /// <summary>Auto-issues a statement for every Tour Operator with unbilled OperatorDirect revenue/credits
    /// in the given period (previous closed Vietnam calendar month when <paramref name="targetPeriod"/> is omitted).
    /// Never throws for a single operator's failure; it is recorded via audit log and the batch continues.</summary>
    Task<DirectCommissionGenerationSummary> GenerateStatementsAsync(string? targetPeriod = null, CancellationToken cancellationToken = default);

    /// <summary>Persists a real <c>Overdue</c> status (instead of only computing it transiently at query time)
    /// for payable statements past their due date, and queues one reminder notification per statement.
    /// Deliberately does not lock the account or revoke sessions — unlike the Service Provider equivalent.</summary>
    Task<DirectCommissionOverdueSummary> ProcessOverdueStatementsAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default);
}

public sealed class DirectCommissionStatementAutomationService(IApplicationDbContext db, IDateTimeProvider clock)
    : IDirectCommissionStatementAutomationService
{
    public const string AutoIssueFailedActionType = "DirectCommissionAutoIssueFailed";
    public const string OverdueReminderNotificationType = "DirectCommissionStatementOverdueReminder";
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private static readonly CultureInfo VietnamCulture = CultureInfo.GetCultureInfo("vi-VN");

    public async Task<DirectCommissionGenerationSummary> GenerateStatementsAsync(
        string? targetPeriod = null, CancellationToken cancellationToken = default)
    {
        var period = targetPeriod ?? PreviousClosedPeriod(clock.UtcNow);

        // Attempt every operator that has a commission profile at all (not just a currently-valid rate),
        // so a bad/missing rate is surfaced via an audit log entry rather than silently never attempted.
        var candidateIds = await db.OperatorProfiles.AsNoTracking()
            .Select(profile => profile.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);

        int generated = 0, skipped = 0, failed = 0;
        foreach (var tourOperatorUserId in candidateIds)
        {
            Result<IssueDirectCommissionStatementResponse> result;
            try
            {
                result = await DirectCommissionStatementIssuer.IssueAsync(
                    db, clock, actorUserId: null, tourOperatorUserId, period, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                await RecordFailureAsync(tourOperatorUserId, period, exception.Message, cancellationToken);
                failed++;
                continue;
            }

            if (result.IsSuccess)
            {
                generated++;
                continue;
            }

            if (result.ErrorCode is "commission.no_eligible_base" or "commission.duplicate_period")
            {
                skipped++;
                continue;
            }

            await RecordFailureAsync(tourOperatorUserId, period, result.ErrorMessage ?? result.ErrorCode ?? "unknown", cancellationToken);
            failed++;
        }

        return new DirectCommissionGenerationSummary(period, generated, skipped, failed);
    }

    private async Task RecordFailureAsync(long tourOperatorUserId, string period, string reason, CancellationToken cancellationToken)
    {
        // A rolled-back issuance can leave Added/Modified entries tracked. Do not retry those
        // writes while recording its failure or processing the next operator in this batch.
        db.ClearTrackedEntities();
        var now = clock.UtcNow;
        db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
            actorUserId: null,
            actionType: AutoIssueFailedActionType,
            affectedEntity: "DirectCommissionStatement",
            affectedEntityId: null,
            createdAtUtc: now,
            result: AuditOutcome.Failure,
            reason: reason.Length > AuditLog.ReasonMaxLength ? reason[..AuditLog.ReasonMaxLength] : reason,
            afterData: System.Text.Json.JsonSerializer.Serialize(new { TourOperatorUserId = tourOperatorUserId, Period = period })));
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string PreviousClosedPeriod(DateTimeOffset nowUtc)
    {
        var nowVn = nowUtc.ToOffset(VietnamOffset);
        var prevMonth = nowVn.DateTime.AddMonths(-1);
        return $"{prevMonth.Year:D4}-{prevMonth.Month:D2}";
    }

    public async Task<DirectCommissionOverdueSummary> ProcessOverdueStatementsAsync(
        DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default)
    {
        var effectiveNowUtc = (nowUtc ?? clock.UtcNow).ToUniversalTime();
        var todayVn = DateOnly.FromDateTime(effectiveNowUtc.ToOffset(VietnamOffset).DateTime);

        // No lock, no refresh-token revocation, no AccountStatus change here by design (confirmed decision):
        // this only makes the already-dead DirectCommissionStatement.MarkOverdue real and notifies the TO.
        var pastDueStatements = await db.DirectCommissionStatements
            .Where(s => s.CommissionAmountVnd > 0
                        && (s.Status == DirectCommissionStatement.StatusIssued || s.Status == DirectCommissionStatement.StatusPaymentReported)
                        && todayVn > s.DueDate)
            .ToListAsync(cancellationToken);

        if (pastDueStatements.Count == 0)
            return new DirectCommissionOverdueSummary(0);

        var statementIds = pastDueStatements.Select(s => s.Id).ToArray();
        var alreadyReminded = (await db.Notifications.AsNoTracking()
            .Where(notice => notice.Type == OverdueReminderNotificationType
                && notice.RelatedEntityType == nameof(DirectCommissionStatement)
                && notice.RelatedEntityId.HasValue && statementIds.Contains(notice.RelatedEntityId.Value))
            .Select(notice => notice.RelatedEntityId!.Value)
            .ToListAsync(cancellationToken)).ToHashSet();

        foreach (var statement in pastDueStatements)
        {
            statement.MarkOverdue(effectiveNowUtc);
            if (alreadyReminded.Contains(statement.Id)) continue;

            var amount = statement.CommissionAmountVnd.ToString("N0", VietnamCulture);
            var dueDate = statement.DueDate.ToString("dd/MM/yyyy", VietnamCulture);
            db.Notifications.Add(new Notification
            {
                UserId = statement.TourOperatorUserId,
                Channel = NotificationChannel.Email,
                Type = OverdueReminderNotificationType,
                Title = "Commission statement overdue",
                Body = $"Commission statement {statement.StatementCode} for {statement.Period} ({amount} VND) was due on {dueDate}. " +
                       "Check Hoa hồng & Thanh toán in TripMate to pay. If you already transferred the money, contact support with the transfer reference before sending another payment.",
                RelatedEntityType = nameof(DirectCommissionStatement),
                RelatedEntityId = statement.Id,
                Status = NotificationStatus.Pending,
                CreatedAtUtc = effectiveNowUtc,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        return new DirectCommissionOverdueSummary(pastDueStatements.Count);
    }
}