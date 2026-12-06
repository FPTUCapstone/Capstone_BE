using FluentAssertions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Admin.StatisticalReports.GetDashboard;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Admin.StatisticalReports;

public sealed class GetAdminDashboardQueryTests
{
    [Fact]
    public async Task CountsTravelersAndOperatorProfilesByStatus()
    {
        await using var db = TestDbContext.Create();
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var active = new User { Role = UserRole.TourOperator, Status = AccountStatus.Active, Email = "active@example.test" };
        var locked = new User { Role = UserRole.TourOperator, Status = AccountStatus.Locked, Email = "locked@example.test" };
        var pending = new User { Role = UserRole.TourOperator, Email = "pending@example.test" };
        db.Users.AddRange(
            active, locked, pending,
            new User { Role = UserRole.Traveler, CreatedAtUtc = now.AddDays(-30), Email = "recent@example.test" },
            new User { Role = UserRole.Traveler, CreatedAtUtc = now.AddDays(-31), Email = "old@example.test" });
        await db.SaveChangesAsync();
        db.OperatorProfiles.AddRange(
            new OperatorProfile { User = active, ApprovalStatus = OperatorApprovalStatus.Approved },
            new OperatorProfile { User = locked, ApprovalStatus = OperatorApprovalStatus.Approved },
            new OperatorProfile { User = pending, ApprovalStatus = OperatorApprovalStatus.PendingApproval });
        await db.SaveChangesAsync();

        var handler = new GetAdminDashboardQueryHandler(db, new CurrentUser(1, nameof(UserRole.Administrator)), new Clock(now));
        var result = await handler.Handle(new GetAdminDashboardQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new AdminDashboardDto(2, 1, 0, 0, 1, 1, 0, now.AddDays(-30), now));
    }

    [Fact]
    public async Task StaffCannotReadPlatformCounts()
    {
        await using var db = TestDbContext.Create();
        var handler = new GetAdminDashboardQueryHandler(db, new CurrentUser(1, nameof(UserRole.Staff)), new Clock(DateTimeOffset.UtcNow));

        var result = await handler.Handle(new GetAdminDashboardQuery(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
    }

    private sealed record CurrentUser(long? UserId, string? Role) : ICurrentUserService;
    private sealed record Clock(DateTimeOffset UtcNow) : IDateTimeProvider;
}
