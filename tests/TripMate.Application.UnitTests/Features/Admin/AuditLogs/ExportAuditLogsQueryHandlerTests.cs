using System.Text;

using FluentAssertions;

using TripMate.Application.Features.Admin.AuditLogs.Common;
using TripMate.Application.Features.Admin.AuditLogs.Export;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using Xunit;

namespace TripMate.Application.UnitTests.Features.Admin.AuditLogs;

public sealed class ExportAuditLogsQueryHandlerTests
{
    [Fact]
    public async Task Handle_ExportsOnlyEntriesMatchingAppliedFilters()
    {
        using var db = TestDbContext.Create();
        var admin = new User
        {
            Id = 1,
            FullName = "Admin User",
            Email = "admin@tripmate.vn",
            PhoneNumber = "0900000001",
            PasswordHash = "hash",
            Role = UserRole.Administrator,
            Status = AccountStatus.Active,
        };
        db.Users.Add(admin);
        db.AuditLogs.AddRange(
            new AuditLog(1, "LockUser", "User", 10, DateTimeOffset.Parse("2026-12-01T10:00:00Z"), ipAddress: "127.0.0.1"),
            new AuditLog(1, "LandingContentPublish", "LandingContentVersion", 2, DateTimeOffset.Parse("2026-12-02T10:00:00Z"), ipAddress: "127.0.0.1"));
        await db.SaveChangesAsync();

        var currentUser = new FakeCurrentUserService { UserId = 1, Role = nameof(UserRole.Administrator) };
        var handler = new ExportAuditLogsQueryHandler(db, currentUser);

        var result = await handler.Handle(new ExportAuditLogsQuery(ActionType: "LockUser"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ContentType.Should().Be("text/csv; charset=utf-8");
        result.Value.FileName.Should().StartWith("audit-logs-").And.EndWith(".csv");

        var csv = Encoding.UTF8.GetString(result.Value.Content);
        csv.Should().Contain("LockUser");
        csv.Should().NotContain("LandingContentPublish");
    }

    [Fact]
    public async Task Handle_WhenNotAdministrator_ReturnsForbidden()
    {
        using var db = TestDbContext.Create();
        var staff = new FakeCurrentUserService { UserId = 2, Role = nameof(UserRole.Staff) };
        var handler = new ExportAuditLogsQueryHandler(db, staff);

        var result = await handler.Handle(new ExportAuditLogsQuery(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(AuditLogErrorCodes.Forbidden);
    }
}
