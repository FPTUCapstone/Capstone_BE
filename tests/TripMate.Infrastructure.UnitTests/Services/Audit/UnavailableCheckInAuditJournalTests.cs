using FluentAssertions;

using Microsoft.Extensions.Logging;

using TripMate.Application.Features.Operator.CheckIn.Audit;
using TripMate.Infrastructure.Services.Audit;

namespace TripMate.Infrastructure.UnitTests.Services.Audit;

public sealed class UnavailableCheckInAuditJournalTests
{
    [Fact]
    public async Task AppendAsync_LogsWarningNamingDisabledConfiguration_AndReturnsUnavailable()
    {
        var logger = new TestLogger<UnavailableCheckInAuditJournal>();
        var journal = new UnavailableCheckInAuditJournal(logger);
        var auditEvent = CheckInAuditEvent.Admission(
            Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, actorUserId: 7, scheduleId: 11);

        var result = await journal.AppendAsync(auditEvent, CancellationToken.None);

        result.Should().Be(CheckInAuditWriteResult.Unavailable);
        logger.Logs.Should().ContainSingle(
            l => l.Level == LogLevel.Warning
                && l.Message.Contains("disabled by configuration", StringComparison.OrdinalIgnoreCase)
                && l.Message.Contains(auditEvent.EventId.ToString(), StringComparison.Ordinal));
    }

    private sealed class TestLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Logs { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Logs.Add((logLevel, formatter(state, exception), exception));
        }
    }
}
