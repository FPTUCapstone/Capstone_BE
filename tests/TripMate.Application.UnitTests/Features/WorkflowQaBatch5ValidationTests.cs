using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Admin.UserAccounts;
using TripMate.Application.Features.Operator.Payouts.BankAccount;
using TripMate.Application.Features.Operator.Payouts.Common;
using TripMate.Application.Features.Traveler.Preferences.Common;
using TripMate.Application.Features.Traveler.Preferences.Update;
using TripMate.Application.Features.TripAlerts.Common;
using TripMate.Application.Features.TripAlerts.PushDevices;
using TripMate.Application.Features.TripHistory.Common;
using TripMate.Application.Features.TripHistory.List;
using TripMate.Application.UnitTests.Features.Operator.Payouts;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features;

public sealed class WorkflowQaBatch5ValidationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 8, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(151, 10, 10)]
    [InlineData(10, 151, 10)]
    [InlineData(10, 10, 31)]
    [InlineData(10, 10, 3)]
    public async Task B5_01_UpsertBeneficiaryBankAccount_RejectsInvalidFieldLengthsWithoutThrowing(
        int bankNameLen,
        int holderLen,
        int accountLen)
    {
        await using var db = TestDbContext.Create();
        var operatorUser = await PayoutTestFixture.SeedApprovedOperatorAsync(db, withBankAccount: false);

        var handler = new UpsertBeneficiaryBankAccountCommandHandler(
            db,
            PayoutTestHelpers.CurrentUser(operatorUser.Id),
            new PayoutTestHelpers.FixedClock(Now),
            new FakePiiProtector());

        var result = await handler.Handle(
            new UpsertBeneficiaryBankAccountCommand(
                new string('B', bankNameLen),
                new string('H', holderLen),
                new string('9', accountLen)),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(OperatorPayoutErrorCodes.ValidationRequiredField);
    }

    [Fact]
    public async Task B5_01_UpsertBeneficiaryBankAccount_TrimsInputsBeforeMaskingAndSaving()
    {
        await using var db = TestDbContext.Create();
        var operatorUser = await PayoutTestFixture.SeedApprovedOperatorAsync(db, withBankAccount: false);

        var handler = new UpsertBeneficiaryBankAccountCommandHandler(
            db,
            PayoutTestHelpers.CurrentUser(operatorUser.Id),
            new PayoutTestHelpers.FixedClock(Now),
            new FakePiiProtector());

        var result = await handler.Handle(
            new UpsertBeneficiaryBankAccountCommand("  Vietcombank  ", "  Nguyen Van A  ", "  1029384756  "),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.BankName.Should().Be("Vietcombank");
        result.Value.AccountHolderName.Should().Be("Nguyen Van A");
        result.Value.MaskedAccountNumber.Should().Be("******4756");
    }

    [Theory]
    [InlineData(AccountStatus.Locked)]
    [InlineData(AccountStatus.Inactive)]
    public async Task B5_02_RegisterPushDevice_RejectsNonActiveTraveler(AccountStatus status)
    {
        await using var db = TestDbContext.Create();
        db.Users.Add(new User
        {
            Id = 501,
            Email = "locked-traveler@example.com",
            FullName = "Locked Traveler",
            Role = UserRole.Traveler,
            Status = status,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        });
        await db.SaveChangesAsync();

        var handler = new RegisterPushDeviceCommandHandler(
            db,
            new StubPushTokenProtector(),
            new FakeDateTimeProvider { UtcNow = Now });

        var result = await handler.Handle(
            new RegisterPushDeviceCommand(501, Guid.NewGuid(), "device-token"),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(TripAlertErrorCodes.AccessDenied);
        (await db.PushDeviceTokens.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public void B5_03_ListTravelerTripsValidator_RejectsOverflowingPageWindow()
    {
        var validator = new ListTravelerTripsQueryValidator();
        var query = new ListTravelerTripsQuery(
            TravelerUserId: 1,
            Tab: ListTravelerTripsQuery.TabUpcoming,
            TripType: null,
            FromDate: null,
            ToDate: null,
            Page: int.MaxValue,
            PageSize: 20);

        var result = validator.Validate(query);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.ErrorCode == TripHistoryErrorCodes.InvalidPaging);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-42)]
    public async Task B5_04_ModerateUserAccount_RejectsNonPositiveUserIdBeforeAcquiringLock(long targetUserId)
    {
        await using var db = TestDbContext.Create();
        db.Users.Add(new User
        {
            Id = 1,
            Email = "admin@example.com",
            FullName = "Admin User",
            Role = UserRole.Administrator,
            Status = AccountStatus.Active,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        });
        await db.SaveChangesAsync();

        var lockSpy = new SpyUserUnlockLock();
        var auditSpy = new SpyAuditFailureRecorder();
        var handler = new ModerateUserAccountCommandHandler(
            db,
            new FakeCurrentUserService { UserId = 1, Role = nameof(UserRole.Administrator) },
            new FakeDateTimeProvider { UtcNow = Now },
            auditSpy,
            lockSpy);

        var result = await handler.Handle(
            new ModerateUserAccountCommand(targetUserId, Lock: true, Reason: "Policy violation"),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(UserAccountErrors.InvalidRequest);
        lockSpy.AcquireTargetUserCallCount.Should().Be(0);
    }

    [Fact]
    public void B5_05_UpdateTravelerPreferencesValidator_CapsRawListsAndCascadesStopOnInterests()
    {
        var validator = new UpdateTravelerPreferencesCommandValidator();

        var floodedInterests = Enumerable.Repeat("Beach", 51).ToArray();
        var interestsFloodResult = validator.Validate(
            new UpdateTravelerPreferencesCommand(1, floodedInterests, null, null, null, null));
        interestsFloodResult.IsValid.Should().BeFalse();
        interestsFloodResult.Errors.Should().ContainSingle(e => e.ErrorCode == TravelerPreferenceErrors.TooManyInterests);

        var floodedFood = Enumerable.Repeat("Vegan", 51).ToArray();
        var foodFloodResult = validator.Validate(
            new UpdateTravelerPreferencesCommand(1, null, null, null, null, floodedFood));
        foodFloodResult.IsValid.Should().BeFalse();
        foodFloodResult.Errors.Should().ContainSingle(e => e.ErrorCode == TravelerPreferenceErrors.InvalidOption);

        var blankAndTooMany = Enumerable.Range(1, 11).Select(i => $"Interest {i}").Prepend("   ").ToArray();
        var cascadeResult = validator.Validate(
            new UpdateTravelerPreferencesCommand(1, blankAndTooMany, null, null, null, null));
        cascadeResult.IsValid.Should().BeFalse();
        cascadeResult.Errors.Should().ContainSingle(e => e.ErrorCode == TravelerPreferenceErrors.InvalidOption);
    }

    private sealed class StubPushTokenProtector : IPushTokenProtector
    {
        public string Protect(string plaintext) => $"protected:{plaintext}";
        public string Unprotect(string protectedValue) => protectedValue;
    }

    private sealed class SpyUserUnlockLock : IUserUnlockLock
    {
        public int AcquireTargetUserCallCount { get; private set; }

        public Task AcquireAsync(long administratorUserId, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task AcquireTargetUserAsync(long targetUserId, CancellationToken cancellationToken)
        {
            AcquireTargetUserCallCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class SpyAuditFailureRecorder : IAuditFailureRecorder
    {
        public List<AuditFailureEvent> Events { get; } = [];

        public Task RecordAsync(AuditFailureEvent auditEvent)
        {
            Events.Add(auditEvent);
            return Task.CompletedTask;
        }
    }
}
