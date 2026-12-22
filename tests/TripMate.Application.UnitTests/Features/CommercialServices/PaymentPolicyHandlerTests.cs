using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.CommercialServices.PaymentPolicy;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

/// <summary>TM-231 plan B5 (spec P1-P3, §7, §12.2 B2, B9).</summary>
public sealed class PaymentPolicyHandlerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-08T08:00:00Z");

    [Fact]
    public async Task Owner_reads_the_default_policy_and_that_online_payment_is_unavailable_without_a_channel()
    {
        await using var fixture = await Fixture.Create();

        var result = await fixture.Handler().Handle(new GetServicePaymentPolicy(fixture.ServiceId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new ServicePaymentPolicyDto(fixture.ServiceId, CommercialService.PaymentPolicyPayAtVenue,
            null, OperatorPaymentChannel.StatusNotConnected, false));
    }

    [Fact]
    public async Task A_restaurant_is_paid_at_the_venue_only_even_with_a_ready_channel()
    {
        await using var fixture = await Fixture.Create(OperatorPaymentChannel.StatusReady, CommercialService.CategoryRestaurant);

        var full = await fixture.Handler().Handle(
            new UpdateServicePaymentPolicy(fixture.ServiceId, CommercialService.PaymentPolicyFull, null), default);
        var atVenue = await fixture.Handler().Handle(
            new UpdateServicePaymentPolicy(fixture.ServiceId, CommercialService.PaymentPolicyPayAtVenue, null), default);

        full.ErrorCode.Should().Be(ProviderRequestErrors.InvalidInput);
        full.ErrorMessage.Should().Be("Nhà hàng chỉ nhận thanh toán tại nhà hàng.");
        atVenue.IsSuccess.Should().BeTrue();
        (await fixture.StoredPolicyAsync()).Should().Be((CommercialService.PaymentPolicyPayAtVenue, (int?)null));
    }

    [Fact]
    public async Task Pay_at_venue_is_always_allowed()
    {
        await using var fixture = await Fixture.Create();

        var result = await fixture.Handler().Handle(
            new UpdateServicePaymentPolicy(fixture.ServiceId, CommercialService.PaymentPolicyPayAtVenue, null), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyPayAtVenue);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(OperatorPaymentChannel.StatusPendingVerification)]
    [InlineData(OperatorPaymentChannel.StatusDisabled)]
    public async Task Online_policy_needs_a_ready_channel(string? channelStatus)
    {
        await using var fixture = await Fixture.Create(channelStatus);

        var full = await fixture.Handler().Handle(
            new UpdateServicePaymentPolicy(fixture.ServiceId, CommercialService.PaymentPolicyFull, null), default);

        full.ErrorCode.Should().Be(CommercialServiceErrorCodes.ChannelNotReady);
        (await fixture.StoredPolicyAsync()).Should().Be((CommercialService.PaymentPolicyPayAtVenue, (int?)null));
    }

    [Fact]
    public async Task Ready_channel_allows_the_full_policy_and_the_read_reflects_it()
    {
        await using var fixture = await Fixture.Create(OperatorPaymentChannel.StatusReady);

        var update = await fixture.Handler().Handle(
            new UpdateServicePaymentPolicy(fixture.ServiceId, CommercialService.PaymentPolicyFull, null), default);
        var read = await fixture.Handler().Handle(new GetServicePaymentPolicy(fixture.ServiceId), default);

        update.IsSuccess.Should().BeTrue();
        read.Value.Should().Be(new ServicePaymentPolicyDto(fixture.ServiceId, CommercialService.PaymentPolicyFull,
            null, OperatorPaymentChannel.StatusReady, true));
        (await fixture.StoredPolicyAsync()).Should().Be((CommercialService.PaymentPolicyFull, (int?)null));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(90)]
    public async Task The_percentage_deposit_can_no_longer_be_chosen_even_with_a_ready_channel(int percent)
    {
        await using var fixture = await Fixture.Create(OperatorPaymentChannel.StatusReady);

        var result = await fixture.Handler().Handle(
            new UpdateServicePaymentPolicy(fixture.ServiceId, CommercialService.PaymentPolicyDeposit, percent), default);

        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidInput);
        (await fixture.StoredPolicyAsync()).Should().Be((CommercialService.PaymentPolicyPayAtVenue, (int?)null));
    }

    [Theory]
    [InlineData(CommercialService.PaymentPolicyDeposit, null)]
    [InlineData(CommercialService.PaymentPolicyDeposit, 9)]
    [InlineData(CommercialService.PaymentPolicyDeposit, 91)]
    [InlineData(CommercialService.PaymentPolicyFull, 50)]
    [InlineData(CommercialService.PaymentPolicyPayAtVenue, 10)]
    [InlineData("Later", null)]
    [InlineData("", null)]
    public async Task Invalid_policy_or_percent_is_rejected_before_anything_changes(string policy, int? percent)
    {
        await using var fixture = await Fixture.Create(OperatorPaymentChannel.StatusReady);

        var result = await fixture.Handler().Handle(new UpdateServicePaymentPolicy(fixture.ServiceId, policy, percent), default);

        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidInput);
        (await fixture.StoredPolicyAsync()).Should().Be((CommercialService.PaymentPolicyPayAtVenue, (int?)null));
    }

    [Fact]
    public async Task Another_providers_service_is_not_found()
    {
        await using var fixture = await Fixture.Create(OperatorPaymentChannel.StatusReady);
        var otherServiceId = await fixture.AddOtherProviderServiceAsync();

        var read = await fixture.Handler().Handle(new GetServicePaymentPolicy(otherServiceId), default);
        var update = await fixture.Handler().Handle(
            new UpdateServicePaymentPolicy(otherServiceId, CommercialService.PaymentPolicyPayAtVenue, null), default);

        read.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
        update.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
    }

    [Theory]
    [InlineData(nameof(UserRole.Traveler), AccountStatus.Active, false)]
    [InlineData(nameof(UserRole.ServiceProvider), AccountStatus.Locked, false)]
    [InlineData(nameof(UserRole.ServiceProvider), AccountStatus.Active, true)]
    public async Task Only_an_active_service_provider_account_may_read_or_change_the_policy(
        string role, AccountStatus status, bool mustChangePassword)
    {
        await using var fixture = await Fixture.Create(OperatorPaymentChannel.StatusReady);
        await fixture.SetActorAsync(role, status, mustChangePassword);

        var read = await fixture.Handler().Handle(new GetServicePaymentPolicy(fixture.ServiceId), default);
        var update = await fixture.Handler().Handle(
            new UpdateServicePaymentPolicy(fixture.ServiceId, CommercialService.PaymentPolicyPayAtVenue, null), default);

        read.ErrorCode.Should().Be(ProviderRequestErrors.Forbidden);
        update.ErrorCode.Should().Be(ProviderRequestErrors.Forbidden);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture() { }

        public ApplicationDbContext Database { get; } = new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options);
        public Mock<ICurrentUserService> Current { get; } = new();
        public Mock<IDateTimeProvider> Clock { get; } = new();
        public long ServiceId { get; private set; }
        private User Actor { get; set; } = null!;

        public static async Task<Fixture> Create(string? channelStatus = null,
            string category = CommercialService.CategoryHotel)
        {
            var fixture = new Fixture();
            var db = fixture.Database;
            fixture.Actor = NewProviderUser(30, "partner@example.test");
            db.Users.Add(fixture.Actor);
            var provider = ServiceProvider.Create("Da Nang Stay", category, ServiceProvider.StatusActive);
            provider.AssignAccount(fixture.Actor);
            db.ServiceProviders.Add(provider);
            var poiCategory = PoiCategory.Create(category, null);
            var poi = PointOfInterest.Create(poiCategory, "Da Nang Hotel", 16.05m, 108.2m, 1, Now);
            db.PointsOfInterest.Add(poi);
            await db.SaveChangesAsync();
            db.ProviderPoiLinks.Add(ProviderPoiLink.Create(provider, poi));
            var service = CommercialService.Create(provider, category, "Deluxe Room", 900000m,
                category == CommercialService.CategoryRestaurant ? CommercialService.PriceUnitPerPerson : CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true,
                null, null, null, Now, poiId: poi.Id);
            db.CommercialServices.Add(service);
            if (channelStatus is not null) db.OperatorPaymentChannels.Add(Channel(fixture.Actor.Id, channelStatus));
            await db.SaveChangesAsync();
            fixture.ServiceId = service.Id;
            fixture.Current.SetupGet(current => current.UserId).Returns(fixture.Actor.Id);
            fixture.Current.SetupGet(current => current.Role).Returns(nameof(UserRole.ServiceProvider));
            fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(Now);
            return fixture;
        }

        public ServicePaymentPolicyHandler Handler()
        {
            Database.ChangeTracker.Clear();
            return new ServicePaymentPolicyHandler(Database, Current.Object, Clock.Object);
        }

        public async Task<(string Policy, int? Percent)> StoredPolicyAsync()
        {
            var service = await Database.CommercialServices.AsNoTracking().SingleAsync(item => item.Id == ServiceId);
            return (service.PaymentPolicy, service.DepositPercent);
        }

        public async Task<long> AddOtherProviderServiceAsync()
        {
            var otherUser = NewProviderUser(31, "other@example.test");
            Database.Users.Add(otherUser);
            var other = ServiceProvider.Create("Other Stay", CommercialService.CategoryVehicle, ServiceProvider.StatusActive);
            other.AssignAccount(otherUser);
            Database.ServiceProviders.Add(other);
            var service = CommercialService.Create(other, CommercialService.CategoryVehicle, "Scooter", 150000m,
                CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Now);
            Database.CommercialServices.Add(service);
            await Database.SaveChangesAsync();
            return service.Id;
        }

        public async Task SetActorAsync(string role, AccountStatus status, bool mustChangePassword)
        {
            var user = await Database.Users.SingleAsync(item => item.Id == Actor.Id);
            user.Status = status;
            user.MustChangePassword = mustChangePassword;
            await Database.SaveChangesAsync();
            Current.SetupGet(current => current.Role).Returns(role);
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();

        private static User NewProviderUser(long id, string email) => new()
        {
            Id = id,
            FullName = "Partner",
            Email = email,
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
            MustChangePassword = false,
        };

        private static OperatorPaymentChannel Channel(long ownerUserId, string status)
        {
            var channel = OperatorPaymentChannel.Create(ownerUserId, Now);
            if (status == OperatorPaymentChannel.StatusNotConnected) return channel;
            channel.SetCredentialRefs("client-ref", "api-ref", "checksum-ref", "0123456789", "PARTNER", "970436", Now);
            if (status == OperatorPaymentChannel.StatusReady)
                channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", Now);
            if (status == OperatorPaymentChannel.StatusDisabled) channel.Disable(Now);
            return channel;
        }
    }
}