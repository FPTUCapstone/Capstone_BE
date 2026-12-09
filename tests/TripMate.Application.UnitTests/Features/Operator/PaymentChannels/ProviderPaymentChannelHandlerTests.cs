using FluentAssertions;

using Microsoft.Extensions.Configuration;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Admin.OperatorPaymentChannels.Approve;
using TripMate.Application.Features.Operator.PaymentChannels.Common;
using TripMate.Application.Features.Operator.PaymentChannels.GetChannel;
using TripMate.Application.Features.Operator.PaymentChannels.Submit;
using TripMate.Application.Features.Operator.PaymentChannels.Verify;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.TestUtilities.OperatorRevenueTestFixtures;

namespace TripMate.Application.UnitTests.Features.Operator.PaymentChannels;

/// <summary>
/// TM-231 plan C2 (spec P2): a Service Provider connects its own payOS channel through the same handlers as a Tour
/// Operator. The Tour Operator paths are covered, unchanged, by <see cref="OperatorPaymentChannelHandlerTests"/>.
/// </summary>
public sealed class ProviderPaymentChannelHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 3, 0, 0, TimeSpan.Zero);
    private const string ProviderRole = nameof(UserRole.ServiceProvider);

    [Fact]
    public async Task Submit_ActiveServiceProvider_CreatesItsOwnPendingChannel()
    {
        await using var db = TestDbContext.Create();
        var providerUserId = await SeedProviderAsync(db);

        var result = await SubmitHandler(db, providerUserId).Handle(ValidSubmitCommand(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(OperatorPaymentChannel.StatusPendingVerification);
        db.OperatorPaymentChannels.Single().TourOperatorUserId.Should().Be(providerUserId);
    }

    [Theory]
    [InlineData(ProviderGap.InactiveProvider)]
    [InlineData(ProviderGap.NoProviderRecord)]
    [InlineData(ProviderGap.LockedAccount)]
    [InlineData(ProviderGap.MustChangePassword)]
    public async Task Submit_IneligibleServiceProvider_IsForbidden_AndCreatesNothing(ProviderGap gap)
    {
        await using var db = TestDbContext.Create();
        var providerUserId = await SeedProviderAsync(db, gap);

        var result = await SubmitHandler(db, providerUserId).Handle(ValidSubmitCommand(), default);

        result.ErrorCode.Should().Be(PaymentChannelErrorCodes.Forbidden);
        db.OperatorPaymentChannels.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_ServiceProviderRoleWithATourOperatorProfileOnly_IsForbidden()
    {
        // The role decides which eligibility rule applies; an operator profile never qualifies a provider login.
        await using var db = TestDbContext.Create();
        await SeedApprovedOperatorAsync(db, 7);

        var result = await SubmitHandler(db, 7).Handle(ValidSubmitCommand(), default);

        result.ErrorCode.Should().Be(PaymentChannelErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Submit_ServiceProviderCannotTakeAMerchantHeldByATourOperator()
    {
        await using var db = TestDbContext.Create();
        await SeedApprovedOperatorAsync(db, 7);
        var providerUserId = await SeedProviderAsync(db);
        (await SubmitHandler(db, 7, nameof(UserRole.TourOperator)).Handle(ValidSubmitCommand(), default))
            .IsSuccess.Should().BeTrue();

        var result = await SubmitHandler(db, providerUserId).Handle(ValidSubmitCommand(), default);

        result.ErrorCode.Should().Be(PaymentChannelErrorCodes.MerchantInUse);
    }

    [Fact]
    public async Task Get_ServiceProvider_SeesItsOwnChannel()
    {
        await using var db = TestDbContext.Create();
        var providerUserId = await SeedProviderAsync(db);
        (await SubmitHandler(db, providerUserId).Handle(ValidSubmitCommand(), default)).IsSuccess.Should().BeTrue();

        var result = await GetHandler(db, providerUserId).Handle(new GetOperatorPaymentChannelQuery(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(OperatorPaymentChannel.StatusPendingVerification);
        result.Value.ChannelId.Should().Be(db.OperatorPaymentChannels.Single().Id);
    }

    [Fact]
    public async Task Get_ServiceProvider_NeverSeesATourOperatorsChannel()
    {
        await using var db = TestDbContext.Create();
        await SeedApprovedOperatorAsync(db, 7);
        var providerUserId = await SeedProviderAsync(db);
        (await SubmitHandler(db, 7, nameof(UserRole.TourOperator)).Handle(ValidSubmitCommand(), default))
            .IsSuccess.Should().BeTrue();

        var result = await GetHandler(db, providerUserId).Handle(new GetOperatorPaymentChannelQuery(), default);

        result.Value!.Status.Should().Be(OperatorPaymentChannel.StatusNotConnected);
        result.Value.ChannelId.Should().BeNull();
    }

    [Fact]
    public async Task Get_IneligibleServiceProvider_IsForbidden()
    {
        await using var db = TestDbContext.Create();
        var providerUserId = await SeedProviderAsync(db, ProviderGap.InactiveProvider);

        var result = await GetHandler(db, providerUserId).Handle(new GetOperatorPaymentChannelQuery(), default);

        result.ErrorCode.Should().Be(PaymentChannelErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Verify_ServiceProvider_RegistersTheWebhookAndWaitsForStaff()
    {
        await using var db = TestDbContext.Create();
        var providerUserId = await SeedProviderAsync(db);
        (await SubmitHandler(db, providerUserId).Handle(ValidSubmitCommand(), default)).IsSuccess.Should().BeTrue();
        var verifier = new FakePaymentChannelVerifier { OutcomeToReturn = ChannelVerificationOutcome.PendingAdminApproval };

        var result = await VerifyHandler(db, providerUserId, verifier).Handle(new VerifyPaymentChannelCommand(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(OperatorPaymentChannel.StatusPendingVerification);
        var channel = db.OperatorPaymentChannels.Single();
        channel.WebhookUrl.Should().Be($"https://webhook.example.com/api/v1/payments/payos/channel/{channel.Id}/webhook");
    }

    [Fact]
    public async Task Verify_IneligibleServiceProvider_IsForbidden()
    {
        await using var db = TestDbContext.Create();
        var providerUserId = await SeedProviderAsync(db, ProviderGap.LockedAccount);

        var result = await VerifyHandler(db, providerUserId, new FakePaymentChannelVerifier())
            .Handle(new VerifyPaymentChannelCommand(), default);

        result.ErrorCode.Should().Be(PaymentChannelErrorCodes.Forbidden);
    }

    [Fact]
    public async Task StaffApproval_MakesAServiceProviderChannelReady_WithTheExistingFlow()
    {
        await using var db = TestDbContext.Create();
        var providerUserId = await SeedProviderAsync(db);
        (await SubmitHandler(db, providerUserId).Handle(ValidSubmitCommand(), default)).IsSuccess.Should().BeTrue();
        var verifier = new FakePaymentChannelVerifier { OutcomeToReturn = ChannelVerificationOutcome.PendingAdminApproval };
        (await VerifyHandler(db, providerUserId, verifier).Handle(new VerifyPaymentChannelCommand(), default))
            .IsSuccess.Should().BeTrue();
        var channel = db.OperatorPaymentChannels.Single();

        var approved = await new ApproveOperatorPaymentChannelCommandHandler(db,
                new FakeCurrentUserService { UserId = 99, Role = nameof(UserRole.Administrator) },
                new FakeDateTimeProvider { UtcNow = Now })
            .Handle(new ApproveOperatorPaymentChannelCommand(channel.Id, Guid.NewGuid(), channel.ChannelVersion,
                "Ownership checked"), default);

        approved.IsSuccess.Should().BeTrue();
        db.OperatorPaymentChannels.Single().Status.Should().Be(OperatorPaymentChannel.StatusReady);
    }

    public enum ProviderGap
    {
        None,
        InactiveProvider,
        NoProviderRecord,
        LockedAccount,
        MustChangePassword,
    }

    private static async Task<long> SeedProviderAsync(TestDbContext db, ProviderGap gap = ProviderGap.None)
    {
        var user = new User
        {
            FullName = "Khach san Song Han",
            Email = $"{Guid.NewGuid():N}@example.test",
            Role = UserRole.ServiceProvider,
            Status = gap == ProviderGap.LockedAccount ? AccountStatus.Locked : AccountStatus.Active,
            MustChangePassword = gap == ProviderGap.MustChangePassword,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        if (gap != ProviderGap.NoProviderRecord)
        {
            var provider = ServiceProvider.Create("Song Han Co", CommercialService.CategoryHotel,
                gap == ProviderGap.InactiveProvider ? ServiceProvider.StatusInactive : ServiceProvider.StatusActive);
            provider.AssignAccount(user);
            db.ServiceProviders.Add(provider);
            await db.SaveChangesAsync();
        }

        return user.Id;
    }

    private static GetOperatorPaymentChannelQueryHandler GetHandler(TestDbContext db, long userId) =>
        new(db, new FakeCurrentUserService { UserId = userId, Role = ProviderRole });

    private static SubmitPaymentChannelCredentialsCommandHandler SubmitHandler(TestDbContext db, long userId,
        string role = ProviderRole) =>
        new(db, new FakeCurrentUserService { UserId = userId, Role = role },
            new FakeDateTimeProvider { UtcNow = Now }, new FakePaymentCredentialProtector());

    private static VerifyPaymentChannelCommandHandler VerifyHandler(TestDbContext db, long userId,
        FakePaymentChannelVerifier verifier)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection([new("PayOs:WebhookBaseUrl", "https://webhook.example.com")])
            .Build();
        return new(db, new FakeCurrentUserService { UserId = userId, Role = ProviderRole },
            new FakeDateTimeProvider { UtcNow = Now }, new FakePaymentCredentialProtector(), verifier, config);
    }

    private static SubmitPaymentChannelCredentialsCommand ValidSubmitCommand() =>
        new("client-id", "api-key", "checksum-key", "1234567890", "Nguyen Van A", "VCB");
}