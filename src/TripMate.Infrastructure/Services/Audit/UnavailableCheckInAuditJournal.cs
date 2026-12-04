using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Operator.CheckIn.Audit;

namespace TripMate.Infrastructure.Services.Audit;

internal sealed class UnavailableCheckInAuditJournal(
    ILogger<UnavailableCheckInAuditJournal>? logger = null) : ICheckInAuditJournal
{
    private readonly ILogger<UnavailableCheckInAuditJournal> _logger =
        logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<UnavailableCheckInAuditJournal>.Instance;

    public Task<CheckInAuditWriteResult> AppendAsync(
        CheckInAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        _logger.LogWarning(
            "Check-in audit journal is disabled by configuration (CheckInAuditJournal:Enabled=false); " +
            "rejecting check-in attempt {EventId} as unavailable (MSG127). This is expected until the " +
            "journal is deliberately enabled for this environment.",
            auditEvent.EventId);
        return Task.FromResult(CheckInAuditWriteResult.Unavailable);
    }
}