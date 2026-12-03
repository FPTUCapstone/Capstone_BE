using FluentAssertions;

using Microsoft.Extensions.Logging;

using StackExchange.Redis;

using TripMate.Application.Features.Operator.CheckIn.Audit;
using TripMate.Infrastructure.Services.Audit;

namespace TripMate.Infrastructure.UnitTests.Services.Audit;

/// <summary>
/// Covers the "disabled by configuration" and "not connected" early-return log diagnostics
/// in <see cref="RedisCheckInAuditJournal.AppendAsync"/>, without requiring a live Redis server.
/// Behavior (returning <see cref="CheckInAuditWriteResult.Unavailable"/>) is unchanged; only the
/// added log lines are new. Live-Redis append/retry behavior stays covered by
/// CheckInAuditRedisJournalTests ([RedisFact]) in the integration suite.
/// </summary>
public sealed class RedisCheckInAuditJournalDiagnosticsTests
{
    [Fact]
    public async Task AppendAsync_WhenDisabled_LogsWarning_AndReturnsUnavailable_WithoutTouchingConnection()
    {
        // Disabled options short-circuit before any connection use, so a connection that would
        // throw if actually used still proves the branch never reaches it.
        await using var connection = CreateUnconnectableConnection();
        var options = new CheckInAuditJournalOptions { Enabled = false };
        var logger = new TestLogger<RedisCheckInAuditJournal>();
        var journal = new RedisCheckInAuditJournal(connection, options, logger);
        var auditEvent = CheckInAuditEvent.Admission(
            Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, actorUserId: 7, scheduleId: 11);

        var result = await journal.AppendAsync(auditEvent, CancellationToken.None);

        result.Should().Be(CheckInAuditWriteResult.Unavailable);
        logger.Logs.Should().ContainSingle(
            l => l.Level == LogLevel.Warning
                && l.Message.Contains("disabled by configuration", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AppendAsync_WhenEnabledButNotConnected_LogsError_AndReturnsUnavailable()
    {
        await using var connection = CreateUnconnectableConnection();
        var options = new CheckInAuditJournalOptions { Enabled = true };
        var logger = new TestLogger<RedisCheckInAuditJournal>();
        var journal = new RedisCheckInAuditJournal(connection, options, logger);
        var auditEvent = CheckInAuditEvent.Admission(
            Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, actorUserId: 7, scheduleId: 11);

        var result = await journal.AppendAsync(auditEvent, CancellationToken.None);

        result.Should().Be(CheckInAuditWriteResult.Unavailable);
        logger.Logs.Should().ContainSingle(
            l => l.Level == LogLevel.Error
                && l.Message.Contains("not connected", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A multiplexer pointed at a closed local port with AbortOnConnectFail=false and a short
    /// timeout: construction succeeds (matches production's resilient-connect posture) but
    /// IsConnected is false, exercising the same branch a real outage would hit. No network
    /// dependency beyond the loopback interface rejecting the connection immediately.
    /// </summary>
    private static CheckInAuditRedisConnection CreateUnconnectableConnection()
    {
        var configuration = new ConfigurationOptions
        {
            EndPoints = { { "127.0.0.1", 1 } },
            AbortOnConnectFail = false,
            ConnectTimeout = 200,
            ConnectRetry = 0,
        };
        var multiplexer = ConnectionMultiplexer.Connect(configuration);
        return new CheckInAuditRedisConnection(multiplexer);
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
