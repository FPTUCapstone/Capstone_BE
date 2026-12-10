using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Features.Providers.CommissionStatements;
using TripMate.Infrastructure.Services;

using Xunit;

namespace TripMate.Infrastructure.UnitTests.Services;

public sealed class CommissionStatementLifecycleHostedServiceTests
{
    [Fact]
    public async Task RunCycleAsync_OnDay2AfterDay1Outage_CatchesUpPreviousMonthOnceAndRunsNextMonth()
    {
        var commissionService = new FakeCommissionStatementService();
        var scopeFactory = new FakeScopeFactory(commissionService);

        var hostedService = new CommissionStatementLifecycleHostedService(
            scopeFactory,
            NullLogger<CommissionStatementLifecycleHostedService>.Instance);

        // Day 2 of December (VN time) after day-1 downtime -> catches up 2026-11
        await hostedService.RunCycleAsync(new DateTimeOffset(2026, 12, 2, 3, 0, 0, TimeSpan.Zero), CancellationToken.None);
        // Second cycle later the same month -> should not re-trigger generation for 2026-11
        await hostedService.RunCycleAsync(new DateTimeOffset(2026, 12, 2, 4, 0, 0, TimeSpan.Zero), CancellationToken.None);
        // Next month (January 2027, VN time) -> generates 2026-12
        await hostedService.RunCycleAsync(new DateTimeOffset(2027, 1, 2, 3, 0, 0, TimeSpan.Zero), CancellationToken.None);

        commissionService.GeneratedPeriods.Should().Equal("2026-11", "2026-12");
        commissionService.OverdueRuns.Should().Be(3);
    }

    private sealed class FakeCommissionStatementService : ICommissionStatementService
    {
        public List<string?> GeneratedPeriods { get; } = [];
        public int OverdueRuns { get; private set; }

        public Task<StatementGenerationSummaryDto> GenerateStatementsAsync(string? targetPeriod = null, CancellationToken cancellationToken = default)
        {
            GeneratedPeriods.Add(targetPeriod);
            return Task.FromResult(new StatementGenerationSummaryDto(targetPeriod ?? string.Empty, 1, 0, 10_000m));
        }

        public Task<OverdueProcessingSummaryDto> ProcessOverdueStatementsAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default)
        {
            OverdueRuns++;
            return Task.FromResult(new OverdueProcessingSummaryDto(0, 0));
        }
    }

    private sealed class FakeScopeFactory(ICommissionStatementService service) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new FakeScope(service);
    }

    private sealed class FakeScope(ICommissionStatementService service) : IServiceScope
    {
        public IServiceProvider ServiceProvider { get; } = new FakeServiceProvider(service);
        public void Dispose() { }
    }

    private sealed class FakeServiceProvider(ICommissionStatementService service) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(ICommissionStatementService) ? service : null;
    }
}
