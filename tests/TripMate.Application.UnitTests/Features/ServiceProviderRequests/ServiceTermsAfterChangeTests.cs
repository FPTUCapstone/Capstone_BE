using System.Text.Json;
using System.Text.Json.Nodes;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

/// <summary>
/// TM-253 (specs/TM-253-change-terms-and-extension-units-spec.md): a change is priced with the unit the traveler agreed
/// to (TM253-A), and a change to another service freezes that service's terms on the booking (TM253-B).
/// </summary>
public sealed class ServiceTermsAfterChangeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 1, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Booked = Now.AddHours(-3);
    private static readonly DateTimeOffset Pickup = Now.AddDays(1);
    private static readonly DateTimeOffset InUse = Pickup.AddHours(2);
    private static readonly DateTimeOffset CheckIn = ServiceBooking.VietnamDateAt(new DateOnly(2026, 12, 25), ServiceBooking.HotelCheckInTime);
    private static readonly DateTimeOffset CheckOut = ServiceBooking.VietnamDateAt(new DateOnly(2026, 12, 27), ServiceBooking.HotelCheckOutTime);

    private sealed record Seed(TestDbContext Db, ServiceProvider Provider, User ProviderUser, User Traveler, User Stranger,
        IServiceProviderRequestLock Locks, long? PoiId);

    private static async Task<Seed> SeedAsync(string category)
    {
        var db = TestDbContext.Create();
        var providerUser = new User { FullName = "Đối tác", Email = "partner@example.test", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
        var traveler = new User { FullName = "Khách", Email = "guest@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active };
        var stranger = new User { FullName = "Người khác", Email = "other@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active };
        db.Users.AddRange(providerUser, traveler, stranger);
        await db.SaveChangesAsync();
        var provider = ServiceProvider.Create("Biển Xanh", category, ServiceProvider.StatusActive, "partner@example.test", "0905111222");
        provider.AssignAccount(providerUser);
        db.ServiceProviders.Add(provider);
        long? poiId = null;
        if (category == CommercialService.CategoryHotel)
        {
            var poi = PointOfInterest.Create(PoiCategory.Create("Hotel", null), "Biển Xanh Resort", 16.05m, 108.24m,
                providerUser.Id, Now, address: "12 Võ Nguyên Giáp, Sơn Trà");
            db.PointsOfInterest.Add(poi);
            await db.SaveChangesAsync();
            poiId = poi.Id;
        }
        await db.SaveChangesAsync();
        var locks = new Mock<IServiceProviderRequestLock>();
        locks.Setup(l => l.AcquireAvailabilityAsync(It.IsAny<long>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        locks.Setup(l => l.AcquireBookingAsync(It.IsAny<long>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        locks.Setup(l => l.AcquireOperationAsync(It.IsAny<long>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        return new(db, provider, providerUser, traveler, stranger, locks.Object, poiId);
    }

    private static async Task<CommercialService> VehicleAsync(Seed s, string name, decimal price, string unit, decimal deposit,
        string attributes, string label, string instructions, string note)
    {
        var service = CommercialService.Create(s.Provider, CommercialService.CategoryVehicle, name, price, unit,
            CommercialService.AvailabilityAvailable, "VND", true, deposit, null, attributes, Now.AddDays(-10),
            fulfilmentLocationLabel: label, pickupOrArrivalInstructions: instructions, cancellationPolicySummary: note);
        s.Db.CommercialServices.Add(service);
        await s.Db.SaveChangesAsync();
        for (var day = 0; day < 4; day++) s.Db.ServiceAvailability.Add(new ServiceAvailability(service.Id, Pickup.AddDays(day), 2));
        await s.Db.SaveChangesAsync();
        return service;
    }

    private static Task<CommercialService> WaveAsync(Seed s, string unit = CommercialService.PriceUnitPerDay) =>
        VehicleAsync(s, "Xe số Wave", 200_000m, unit, 1_000_000m, """{"lateFeePerHour":50000}""",
            "Bãi xe A - 10 Lê Lợi", "Mang GPLX, nhận xe ở bãi A.", "Lưu ý A: đổ xăng trước khi trả.");

    private static Task<CommercialService> VisionAsync(Seed s) =>
        VehicleAsync(s, "Xe tay ga Vision", 300_000m, CommercialService.PriceUnitPerDay, 2_000_000m,
            """{"lateFeePerHour":80000,"lateGraceMinutes":15}""", "Bãi xe B - 22 Trần Phú",
            "Nhận xe ở bãi B, kiểm tra xăng.", "Lưu ý B: không chở quá 2 người.");

    private static async Task<(CommercialService A, CommercialService B)> RoomsAsync(Seed s)
    {
        var a = CommercialService.Create(s.Provider, CommercialService.CategoryHotel, "Phòng A Standard", 1_000_000m,
            CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null,
            Now.AddDays(-10), poiId: s.PoiId, capacity: 3, fulfilmentLocationLabel: "Tòa A",
            pickupOrArrivalInstructions: "Nhận phòng ở quầy tòa A.", cancellationPolicySummary: "Lưu ý A: không hút thuốc.");
        var b = CommercialService.Create(s.Provider, CommercialService.CategoryHotel, "Phòng B Deluxe", 1_500_000m,
            CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, 500_000m, null,
            """{"hotelSecurityEnabled":true,"lateFeePerHour":100000,"lateGraceMinutes":30}""", Now.AddDays(-10),
            poiId: s.PoiId, capacity: 2, fulfilmentLocationLabel: "Tòa B",
            pickupOrArrivalInstructions: "Nhận phòng ở sảnh tòa B, mang CCCD.", cancellationPolicySummary: "Lưu ý B: hồ bơi đóng lúc 22:00.");
        s.Db.CommercialServices.AddRange(a, b);
        await s.Db.SaveChangesAsync();
        return (a, b);
    }

    private static async Task<ServiceBooking> BookAsync(Seed s, CommercialService service, DateTimeOffset start, DateTimeOffset end,
        int quantity, decimal total, string policy = CommercialService.PaymentPolicyPayAtVenue, bool withTerms = true, bool started = false)
    {
        var booking = ServiceBooking.CreatePendingRequest(s.Traveler.Id, service.Id, start, end, quantity, total, Booked,
            serviceOption: service.Name, paymentPolicy: policy);
        booking.SetSubmission(Guid.NewGuid(), new string('t', 64), "Khách", "0905123456", "guest@example.test");
        booking.PlanUse(service, terms: withTerms
            ? await ServiceTermsCapture.CaptureAsync(s.Db, service, booking.PaymentPolicy, Booked, CancellationToken.None)
            : null);
        booking.TryAccept(s.ProviderUser.Id, Booked.AddMinutes(30)).Should().BeTrue();
        if (policy == CommercialService.PaymentPolicyFull)
            booking.ApplyVerifiedPayment(total, Booked.AddMinutes(40), true, Booked.AddMinutes(40)).Should().Be(ServicePaymentOutcome.Confirmed);
        if (started)
        {
            var use = booking.ReadUse()!;
            booking.ApplyUse("provider", s.ProviderUser.Id, Pickup, "start", "Biên bản giao xe", use.Balance + use.Security).Should().BeTrue();
            booking.ApplyUse("traveler", s.Traveler.Id, Pickup, "receive", null, 0).Should().BeTrue();
        }
        s.Db.ServiceBookings.Add(booking);
        await s.Db.SaveChangesAsync();
        s.Db.ClearTrackedEntities();
        return booking;
    }

    /// <summary>The provider edits a service from its catalogue, as the provider screen does.</summary>
    private static async Task EditAsync(Seed s, long serviceId, Action<CommercialService> edit)
    {
        var stored = await s.Db.CommercialServices.SingleAsync(item => item.Id == serviceId);
        edit(stored);
        await s.Db.SaveChangesAsync();
        s.Db.ClearTrackedEntities();
    }

    private static Task SetUnitAsync(Seed s, CommercialService service, string unit) => EditAsync(s, service.Id, stored =>
        stored.Update(stored.Name, stored.PriceAmount, unit, stored.AvailabilityStatus, stored.PriceIncludesTax,
            stored.RefundableDepositAmount, stored.CoverImageUrl, stored.AttributesJson, Now, stored.Description, stored.PoiId,
            stored.Capacity, stored.FulfilmentLocationLabel, stored.PickupOrArrivalInstructions, stored.CancellationPolicySummary));

    private static ServiceChangesHandler Changes(Seed s, string role, DateTimeOffset now, long? userId = null) => new(s.Db,
        new FakeCurrentUserService
        {
            UserId = userId ?? (role == "traveler" ? s.Traveler.Id : s.ProviderUser.Id),
            Role = role == "traveler" ? nameof(UserRole.Traveler) : nameof(UserRole.ServiceProvider),
        },
        new FakeDateTimeProvider { UtcNow = now }, s.Locks);

    private static async Task<Result<ChangesView>> ProposeAsync(Seed s, string role, long id, DateTimeOffset now,
        DateTimeOffset start, DateTimeOffset end, int quantity, long? serviceId = null, decimal? amount = null)
    {
        var handler = Changes(s, role, now);
        var view = (await handler.Handle(new ServiceChanges(role, id), CancellationToken.None)).Value;
        var option = serviceId is long other ? view.Options.Single(item => item.Id == other) : null;
        return await handler.Handle(new ServiceChanges(role, id, new ChangeProposal(view.Version, start, end, quantity,
            serviceId, amount, "Đề xuất", null, option?.Terms?.Code, option?.PriceAmount, option?.PriceUnit)), CancellationToken.None);
    }

    private static async Task<Result<ChangesView>> DecideAsync(Seed s, string role, long id, int changeId, string decision,
        DateTimeOffset now, long? userId = null)
    {
        var version = Convert.ToBase64String((await s.Db.ServiceBookings.AsNoTracking().SingleAsync(b => b.Id == id)).RowVersion);
        return await Changes(s, role, now, userId).Handle(new ServiceChanges(role, id, null, changeId,
            new ChangeDecision(version, decision)), CancellationToken.None);
    }

    private static async Task<TravelerServiceBooking> SlipAsync(Seed s, long id, DateTimeOffset now)
    {
        s.Db.ClearTrackedEntities();
        var result = await new CommercialServiceBookingHandler(s.Db,
                new FakeCurrentUserService { UserId = s.Traveler.Id, Role = nameof(UserRole.Traveler) },
                new FakeDateTimeProvider { UtcNow = now }, s.Locks)
            .Handle(new GetTravelerServiceBooking(id), CancellationToken.None);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        return result.Value;
    }

    private static Task<ServiceBooking> StoredAsync(Seed s, long id) =>
        s.Db.ServiceBookings.AsNoTracking().SingleAsync(b => b.Id == id);

    // ---------------------------------------------------------------- TM253-A: agreed unit

    [Theory]
    [InlineData(CommercialService.PaymentPolicyPayAtVenue)]
    [InlineData(CommercialService.PaymentPolicyFull)]
    public async Task Extension_after_the_provider_switches_PerDay_to_PerItem_is_billed_by_the_agreed_day(string policy)
    {
        var s = await SeedAsync(CommercialService.CategoryVehicle);
        var wave = await WaveAsync(s);
        var booking = await BookAsync(s, wave, Pickup, Pickup.AddHours(24), 1, 200_000m, policy, started: true);
        var paid = booking.AmountPaid;
        await SetUnitAsync(s, wave, CommercialService.PriceUnitPerItem);

        var proposed = await ProposeAsync(s, "traveler", booking.Id, InUse, Pickup, Pickup.AddHours(48), 1);
        proposed.IsSuccess.Should().BeTrue(proposed.ErrorMessage);
        proposed.Value.Changes.Single().Change.Amount.Should().Be(400_000m, "the traveler agreed to 200.000 đ per day");
        var accepted = await DecideAsync(s, "provider", booking.Id, 1, "accept", InUse.AddMinutes(5));
        accepted.IsSuccess.Should().BeTrue(accepted.ErrorMessage);

        var stored = await StoredAsync(s, booking.Id);
        stored.TotalPrice.Should().Be(400_000m);
        stored.ReadUse()!.Added.Should().Be(200_000m, "only the extra day is collected at the end");
        stored.ChangesAt(InUse).Single().Due.Should().Be(200_000m);
        stored.AmountPaid.Should().Be(paid, "nothing is charged again online");
        stored.RefundAmount.Should().Be(0m);

        var again = await DecideAsync(s, "provider", booking.Id, 1, "accept", InUse.AddMinutes(6));
        again.IsFailure.Should().BeTrue();
        var resent = await ProposeAsync(s, "traveler", booking.Id, InUse.AddMinutes(7), Pickup, Pickup.AddHours(48), 1);
        resent.IsFailure.Should().BeTrue("the same end again is not a change");
        (await StoredAsync(s, booking.Id)).ReadUse()!.Added.Should().Be(200_000m, "a retry never adds the fee twice");
        (await SlipAsync(s, booking.Id, InUse)).PriceUnit.Should().Be(CommercialService.PriceUnitPerDay);
    }

    [Fact]
    public async Task A_new_booking_after_the_unit_switch_uses_the_new_unit()
    {
        var s = await SeedAsync(CommercialService.CategoryVehicle);
        var wave = await WaveAsync(s);
        await SetUnitAsync(s, wave, CommercialService.PriceUnitPerItem);
        var handler = new CommercialServiceBookingHandler(s.Db,
            new FakeCurrentUserService { UserId = s.Traveler.Id, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Now }, s.Locks);

        var submitted = await handler.Handle(new SubmitCommercialServiceBooking(new SubmitServiceBookingBody(wave.Id,
            Pickup.AddDays(2), 1, "Khách", "0905123456", "guest@example.test", EndsAt: Pickup.AddDays(3),
            ExpectedTerms: LateFeePolicy.For(wave).Code, ExpectedPriceAmount: 200_000m,
            ExpectedPriceUnit: CommercialService.PriceUnitPerItem), Guid.NewGuid()), CancellationToken.None);

        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);
        var slip = await SlipAsync(s, submitted.Value.Id, Now);
        slip.PriceUnit.Should().Be(CommercialService.PriceUnitPerItem);
        slip.EstimatedAmount.Should().Be(200_000m);
    }

    [Fact]
    public async Task Extension_after_the_provider_switches_PerItem_to_PerDay_keeps_the_agreed_flat_price()
    {
        var s = await SeedAsync(CommercialService.CategoryVehicle);
        var wave = await WaveAsync(s, CommercialService.PriceUnitPerItem);
        var booking = await BookAsync(s, wave, Pickup, Pickup.AddHours(24), 1, 200_000m, started: true);
        await SetUnitAsync(s, wave, CommercialService.PriceUnitPerDay);

        var proposed = await ProposeAsync(s, "traveler", booking.Id, InUse, Pickup, Pickup.AddHours(48), 1);
        proposed.IsSuccess.Should().BeTrue(proposed.ErrorMessage);
        proposed.Value.Changes.Single().Change.Amount.Should().Be(200_000m, "the agreed price is per rental");
        (await DecideAsync(s, "provider", booking.Id, 1, "accept", InUse.AddMinutes(5))).IsSuccess.Should().BeTrue();

        var stored = await StoredAsync(s, booking.Id);
        stored.TotalPrice.Should().Be(200_000m);
        stored.EndAtUtc.Should().Be(Pickup.AddHours(48));
        stored.ReadUse()!.Added.Should().Be(0m);
    }

    [Theory]
    [InlineData(CommercialService.PaymentPolicyPayAtVenue, 400_000, 0)]
    [InlineData(CommercialService.PaymentPolicyFull, 200_000, 0)]
    public async Task Reschedule_before_pickup_uses_the_agreed_unit(string policy, int balance, int refund)
    {
        var s = await SeedAsync(CommercialService.CategoryVehicle);
        var wave = await WaveAsync(s);
        var booking = await BookAsync(s, wave, Pickup, Pickup.AddHours(24), 1, 200_000m, policy);
        await SetUnitAsync(s, wave, CommercialService.PriceUnitPerItem);

        var proposed = await ProposeAsync(s, "traveler", booking.Id, Now, Pickup, Pickup.AddHours(48), 1);
        proposed.IsSuccess.Should().BeTrue(proposed.ErrorMessage);
        (await DecideAsync(s, "provider", booking.Id, 1, "accept", Now.AddMinutes(5))).IsSuccess.Should().BeTrue();

        var stored = await StoredAsync(s, booking.Id);
        stored.TotalPrice.Should().Be(400_000m);
        stored.ReadUse()!.Balance.Should().Be(balance, "the venue collects what the prepayment does not cover");
        stored.RefundAmount.Should().Be(refund);
    }

    [Theory]
    [InlineData(25, 400_000)]
    [InlineData(48, 400_000)]
    [InlineData(49, 600_000)]
    public async Task Agreed_daily_unit_rounds_each_started_24_hours_up(int hours, int expected)
    {
        var s = await SeedAsync(CommercialService.CategoryVehicle);
        var wave = await WaveAsync(s);
        var booking = await BookAsync(s, wave, Pickup, Pickup.AddHours(24), 1, 200_000m, started: true);
        await SetUnitAsync(s, wave, CommercialService.PriceUnitPerItem);

        var proposed = await ProposeAsync(s, "traveler", booking.Id, InUse, Pickup, Pickup.AddHours(hours), 1);

        proposed.IsSuccess.Should().BeTrue(proposed.ErrorMessage);
        proposed.Value.Changes.Single().Change.Amount.Should().Be(expected);
    }

    [Fact]
    public async Task A_second_extension_keeps_billing_by_the_agreed_day()
    {
        var s = await SeedAsync(CommercialService.CategoryVehicle);
        var wave = await WaveAsync(s);
        var booking = await BookAsync(s, wave, Pickup, Pickup.AddHours(24), 1, 200_000m, started: true);
        await SetUnitAsync(s, wave, CommercialService.PriceUnitPerItem);
        (await ProposeAsync(s, "traveler", booking.Id, InUse, Pickup, Pickup.AddHours(48), 1)).IsSuccess.Should().BeTrue();
        (await DecideAsync(s, "provider", booking.Id, 1, "accept", InUse.AddMinutes(5))).IsSuccess.Should().BeTrue();

        var second = await ProposeAsync(s, "traveler", booking.Id, InUse.AddHours(1), Pickup, Pickup.AddHours(72), 1);
        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        (await DecideAsync(s, "provider", booking.Id, 2, "accept", InUse.AddHours(1).AddMinutes(5))).IsSuccess.Should().BeTrue();

        var stored = await StoredAsync(s, booking.Id);
        stored.TotalPrice.Should().Be(600_000m);
        stored.ReadUse()!.Added.Should().Be(400_000m);
    }

    [Fact]
    public async Task No_vehicle_for_the_extra_day_keeps_the_booking_and_its_amounts()
    {
        var s = await SeedAsync(CommercialService.CategoryVehicle);
        var wave = await WaveAsync(s);
        var booking = await BookAsync(s, wave, Pickup, Pickup.AddHours(24), 1, 200_000m, started: true);
        await BookAsync(s, wave, Pickup.AddDays(1), Pickup.AddDays(2), 2, 400_000m);
        await SetUnitAsync(s, wave, CommercialService.PriceUnitPerItem);

        var refused = await ProposeAsync(s, "traveler", booking.Id, InUse, Pickup, Pickup.AddHours(48), 1);

        refused.ErrorCode.Should().Be(ServiceChangesHandler.NoCapacity);
        var stored = await StoredAsync(s, booking.Id);
        stored.TotalPrice.Should().Be(200_000m);
        stored.EndAtUtc.Should().Be(Pickup.AddHours(24));
        stored.ReadUse()!.Changes.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task A_booking_made_before_terms_were_saved_keeps_the_live_unit()
    {
        // Spec §2.1 and §4: a booking made before D3 has no record of its unit, so the live service decides. This is the
        // documented compatibility rule (and residual risk), not the agreed-unit rule.
        var s = await SeedAsync(CommercialService.CategoryVehicle);
        var wave = await WaveAsync(s);
        var booking = await BookAsync(s, wave, Pickup, Pickup.AddHours(24), 1, 200_000m, withTerms: false, started: true);
        await SetUnitAsync(s, wave, CommercialService.PriceUnitPerItem);

        var proposed = await ProposeAsync(s, "traveler", booking.Id, InUse, Pickup, Pickup.AddHours(48), 1);

        proposed.IsSuccess.Should().BeTrue(proposed.ErrorMessage);
        proposed.Value.Changes.Single().Change.Amount.Should().Be(200_000m, "one rental under the live PerItem unit");
        (await SlipAsync(s, booking.Id, InUse)).TermsSavedAtUtc.Should().BeNull();
    }

    // ---------------------------------------------------------------- TM253-B: terms after a change of service

    [Theory]
    [InlineData("traveler")]
    [InlineData("provider")]
    public async Task Accepted_room_change_freezes_the_new_room_terms_on_the_slip(string proposer)
    {
        var s = await SeedAsync(CommercialService.CategoryHotel);
        var (a, b) = await RoomsAsync(s);
        var booking = await BookAsync(s, a, CheckIn, CheckOut, 1, 2_000_000m);
        var accepter = proposer == "traveler" ? "provider" : "traveler";

        var proposed = await ProposeAsync(s, proposer, booking.Id, Now, CheckIn, CheckOut, 1, b.Id);
        proposed.IsSuccess.Should().BeTrue(proposed.ErrorMessage);
        proposed.Value.Changes.Single().Change.Amount.Should().Be(3_000_000m);

        var pending = await SlipAsync(s, booking.Id, Now);
        pending.ServiceName.Should().Be("Phòng A Standard", "nothing changes before the other party agrees");
        pending.PickupOrArrivalInstructions.Should().Be("Nhận phòng ở quầy tòa A.");
        pending.EstimatedAmount.Should().Be(2_000_000m);

        var accepted = await DecideAsync(s, accepter, booking.Id, 1, "accept", Now.AddMinutes(10));
        accepted.IsSuccess.Should().BeTrue(accepted.ErrorMessage);

        var slip = await SlipAsync(s, booking.Id, Now.AddMinutes(10));
        slip.ServiceName.Should().Be("Phòng B Deluxe");
        slip.EstimatedAmount.Should().Be(3_000_000m);
        slip.PriceUnit.Should().Be(CommercialService.PriceUnitPerNight);
        slip.FulfilmentLocationLabel.Should().Be("Tòa B");
        slip.PickupOrArrivalInstructions.Should().Be("Nhận phòng ở sảnh tòa B, mang CCCD.");
        slip.CancellationPolicySummary.Should().Be("Lưu ý B: hồ bơi đóng lúc 22:00.");
        slip.RefundableDepositAmount.Should().Be(500_000m);
        slip.StaySecurity.Should().Be(500_000m);
        slip.LatePolicy.Should().Be(new LateFeePolicy(100_000, 30, null));
        slip.LocationAddress.Should().Be("12 Võ Nguyên Giáp, Sơn Trà");
        slip.LocationLatitude.Should().Be(16.05m);
        slip.TermsSavedAtUtc.Should().Be(Now, "the terms were captured with the proposal");
        slip.CancellationRule.Should().Be(ServiceTerms.RuleFreeBeforeStart);
        slip.ProviderContactPhone.Should().Be("0905111222");

        var stored = await StoredAsync(s, booking.Id);
        stored.ServiceId.Should().Be(b.Id);
        var history = stored.ChangesAt(Now.AddMinutes(10)).Single();
        (history.OldServiceId, history.ServiceId, history.Status).Should().Be((a.Id, b.Id, ServiceBooking.ChangeAccepted));
    }

    [Fact]
    public async Task Edits_of_the_new_room_while_pending_or_after_acceptance_do_not_change_the_slip_but_the_hotline_does()
    {
        var s = await SeedAsync(CommercialService.CategoryHotel);
        var (a, b) = await RoomsAsync(s);
        var booking = await BookAsync(s, a, CheckIn, CheckOut, 1, 2_000_000m);
        (await ProposeAsync(s, "traveler", booking.Id, Now, CheckIn, CheckOut, 1, b.Id)).IsSuccess.Should().BeTrue();

        await EditAsync(s, b.Id, room => room.Update("Phòng B Deluxe (mới)", 1_900_000m, CommercialService.PriceUnitPerNight,
            room.AvailabilityStatus, true, 900_000m, null, room.AttributesJson, Now.AddMinutes(5), poiId: room.PoiId, capacity: room.Capacity,
            fulfilmentLocationLabel: "Tòa C", pickupOrArrivalInstructions: "Đã đổi chỗ nhận phòng.", cancellationPolicySummary: "Lưu ý mới."));
        (await DecideAsync(s, "provider", booking.Id, 1, "accept", Now.AddMinutes(10))).IsSuccess.Should().BeTrue();
        var slip = await SlipAsync(s, booking.Id, Now.AddMinutes(10));
        slip.ServiceName.Should().Be("Phòng B Deluxe", "the traveler agreed to the room as proposed");
        slip.EstimatedAmount.Should().Be(3_000_000m);
        slip.FulfilmentLocationLabel.Should().Be("Tòa B");
        slip.PickupOrArrivalInstructions.Should().Be("Nhận phòng ở sảnh tòa B, mang CCCD.");
        slip.RefundableDepositAmount.Should().Be(500_000m);

        await EditAsync(s, b.Id, room => room.Update("Phòng B lần 3", 2_100_000m, CommercialService.PriceUnitPerNight,
            room.AvailabilityStatus, true, 950_000m, null, room.AttributesJson, Now.AddMinutes(20), poiId: room.PoiId, capacity: room.Capacity,
            fulfilmentLocationLabel: "Tòa D", pickupOrArrivalInstructions: "Lần sửa thứ ba.", cancellationPolicySummary: "Lưu ý 3."));
        var provider = await s.Db.ServiceProviders.SingleAsync(item => item.Id == s.Provider.Id);
        s.Db.Entry(provider).Property(item => item.ContactPhone).CurrentValue = "0905999888";
        await s.Db.SaveChangesAsync();
        var later = await SlipAsync(s, booking.Id, Now.AddMinutes(30));
        later.ServiceName.Should().Be("Phòng B Deluxe");
        later.PickupOrArrivalInstructions.Should().Be("Nhận phòng ở sảnh tòa B, mang CCCD.");
        later.ProviderContactPhone.Should().Be("0905999888", "the hotline stays live");
    }

    [Theory]
    [InlineData("reject")]
    [InlineData("withdraw")]
    [InlineData("expired")]
    [InlineData("full")]
    [InlineData("stranger")]
    [InlineData("legacy")]
    public async Task A_change_that_is_not_applied_keeps_the_room_terms_and_money(string path)
    {
        var s = await SeedAsync(CommercialService.CategoryHotel);
        var (a, b) = await RoomsAsync(s);
        var booking = await BookAsync(s, a, CheckIn, CheckOut, 1, 2_000_000m, CommercialService.PaymentPolicyFull);
        if (path == "legacy")
        {
            // A switch proposed before this release has no captured target terms.
            var tracked = await s.Db.ServiceBookings.SingleAsync(item => item.Id == booking.Id);
            tracked.ProposeChange("provider", Now, CheckIn, CheckOut, 1, b.Id, b.Name, 3_000_000m, "Đề xuất cũ",
                terms: LateFeePolicy.For(b)).Should().BeNull();
            await s.Db.SaveChangesAsync();
            s.Db.ClearTrackedEntities();
        }
        else
        {
            (await ProposeAsync(s, "provider", booking.Id, Now, CheckIn, CheckOut, 1, b.Id)).IsSuccess.Should().BeTrue();
        }
        if (path == "full")
        {
            await BookAsync(s, b, CheckIn, CheckOut, 2, 6_000_000m);
        }

        var result = path switch
        {
            "reject" => await DecideAsync(s, "traveler", booking.Id, 1, "reject", Now.AddMinutes(10)),
            "withdraw" => await DecideAsync(s, "provider", booking.Id, 1, "withdraw", Now.AddMinutes(10)),
            "expired" => await DecideAsync(s, "traveler", booking.Id, 1, "accept", Now.Add(ServiceBooking.ChangeValidity)),
            "stranger" => await DecideAsync(s, "traveler", booking.Id, 1, "accept", Now.AddMinutes(10), s.Stranger.Id),
            _ => await DecideAsync(s, "traveler", booking.Id, 1, "accept", Now.AddMinutes(10)),
        };

        if (path is "reject" or "withdraw") result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        else result.IsFailure.Should().BeTrue();
        if (path == "full") result.ErrorCode.Should().Be(ServiceChangesHandler.NoCapacity);
        if (path == "legacy") result.ErrorCode.Should().Be(ProviderRequestErrors.VersionConflict);
        var stored = await StoredAsync(s, booking.Id);
        stored.ServiceId.Should().Be(a.Id);
        stored.TotalPrice.Should().Be(2_000_000m);
        stored.RefundAmount.Should().Be(0m);
        stored.ReadUse()!.Balance.Should().Be(0m);
        stored.ReadUse()!.Entries.Should().NotContain(entry => entry.Action == "change");
        var slip = await SlipAsync(s, booking.Id, Now.AddMinutes(10));
        slip.ServiceName.Should().Be("Phòng A Standard");
        slip.PickupOrArrivalInstructions.Should().Be("Nhận phòng ở quầy tòa A.");
        slip.RefundableDepositAmount.Should().BeNull();
    }

    [Fact]
    public async Task A_second_accept_of_a_room_change_is_refused_and_applies_nothing_more()
    {
        var s = await SeedAsync(CommercialService.CategoryHotel);
        var (a, b) = await RoomsAsync(s);
        var booking = await BookAsync(s, a, CheckIn, CheckOut, 1, 3_400_000m, CommercialService.PaymentPolicyFull);
        (await ProposeAsync(s, "traveler", booking.Id, Now, CheckIn, CheckOut, 1, b.Id)).IsSuccess.Should().BeTrue();
        (await DecideAsync(s, "provider", booking.Id, 1, "accept", Now.AddMinutes(10))).IsSuccess.Should().BeTrue();
        var first = await StoredAsync(s, booking.Id);

        var again = await DecideAsync(s, "provider", booking.Id, 1, "accept", Now.AddMinutes(11));

        again.IsFailure.Should().BeTrue();
        var stored = await StoredAsync(s, booking.Id);
        stored.ServiceId.Should().Be(b.Id);
        stored.RefundAmount.Should().Be(first.RefundAmount).And.Be(400_000m, "3.400.000 prepaid, 3.000.000 new price");
        stored.ReadUse()!.Entries.Count(entry => entry.Action == "change").Should().Be(1);
    }

    [Fact]
    public async Task Vehicle_change_then_extension_uses_the_new_vehicle_terms_and_its_agreed_unit()
    {
        var s = await SeedAsync(CommercialService.CategoryVehicle);
        var wave = await WaveAsync(s);
        var vision = await VisionAsync(s);
        var booking = await BookAsync(s, wave, Pickup, Pickup.AddHours(24), 1, 200_000m, CommercialService.PaymentPolicyFull);

        (await ProposeAsync(s, "traveler", booking.Id, Now, Pickup, Pickup.AddHours(24), 1, vision.Id)).IsSuccess.Should().BeTrue();
        (await DecideAsync(s, "provider", booking.Id, 1, "accept", Now.AddMinutes(10))).IsSuccess.Should().BeTrue();
        var slip = await SlipAsync(s, booking.Id, Now.AddMinutes(10));
        slip.ServiceName.Should().Be("Xe tay ga Vision");
        slip.FulfilmentLocationLabel.Should().Be("Bãi xe B - 22 Trần Phú");
        slip.PickupOrArrivalInstructions.Should().Be("Nhận xe ở bãi B, kiểm tra xăng.");
        slip.CancellationPolicySummary.Should().Be("Lưu ý B: không chở quá 2 người.");
        slip.RefundableDepositAmount.Should().Be(2_000_000m);
        slip.LatePolicy.Should().Be(new LateFeePolicy(80_000, 15, null));
        slip.EstimatedAmount.Should().Be(300_000m);
        slip.AmountPaid.Should().Be(200_000m, "the prepayment is kept");
        var changed = await StoredAsync(s, booking.Id);
        changed.ReadUse()!.Balance.Should().Be(100_000m, "the difference is paid at pickup");

        var tracked = await s.Db.ServiceBookings.SingleAsync(item => item.Id == booking.Id);
        var use = tracked.ReadUse()!;
        tracked.ApplyUse("provider", s.ProviderUser.Id, Pickup, "start", "Giao xe Vision", use.Balance + use.Security).Should().BeTrue();
        tracked.ApplyUse("traveler", s.Traveler.Id, Pickup, "receive", null, 0).Should().BeTrue();
        await s.Db.SaveChangesAsync();
        s.Db.ClearTrackedEntities();
        await SetUnitAsync(s, vision, CommercialService.PriceUnitPerItem);

        var extension = await ProposeAsync(s, "traveler", booking.Id, InUse, Pickup, Pickup.AddHours(48), 1);
        extension.IsSuccess.Should().BeTrue(extension.ErrorMessage);
        extension.Value.Changes.Last().Change.Amount.Should().Be(600_000m, "Vision was agreed at 300.000 đ per day");
        (await DecideAsync(s, "provider", booking.Id, 2, "accept", InUse.AddMinutes(5))).IsSuccess.Should().BeTrue();
        var stored = await StoredAsync(s, booking.Id);
        stored.TotalPrice.Should().Be(600_000m);
        stored.ReadUse()!.Added.Should().Be(300_000m);
        (await SlipAsync(s, booking.Id, InUse)).ServiceName.Should().Be("Xe tay ga Vision");
    }

    [Fact]
    public async Task Same_service_changes_keep_the_agreed_terms()
    {
        var s = await SeedAsync(CommercialService.CategoryHotel);
        var (a, _) = await RoomsAsync(s);
        var booking = await BookAsync(s, a, CheckIn, CheckOut, 1, 2_000_000m);
        await EditAsync(s, a.Id, room => room.Update("Phòng A đã đổi tên", 1_200_000m, CommercialService.PriceUnitPerNight,
            room.AvailabilityStatus, true, null, null, null, Now, poiId: room.PoiId, capacity: room.Capacity,
            fulfilmentLocationLabel: "Tòa A mới", pickupOrArrivalInstructions: "Chỉ dẫn mới.", cancellationPolicySummary: "Lưu ý mới."));

        var guests = await Changes(s, "traveler", Now).Handle(new ServiceChanges("traveler", booking.Id,
            new ChangeProposal(Convert.ToBase64String((await StoredAsync(s, booking.Id)).RowVersion), CheckIn, CheckOut, 1,
                Guests: 2)), CancellationToken.None);
        guests.IsSuccess.Should().BeTrue(guests.ErrorMessage);
        (await DecideAsync(s, "provider", booking.Id, 1, "accept", Now.AddMinutes(5))).IsSuccess.Should().BeTrue();
        (await ProposeAsync(s, "traveler", booking.Id, Now.AddMinutes(6), CheckIn, CheckOut.AddDays(1), 1)).IsSuccess.Should().BeTrue();
        (await DecideAsync(s, "provider", booking.Id, 2, "accept", Now.AddMinutes(7))).IsSuccess.Should().BeTrue();

        var slip = await SlipAsync(s, booking.Id, Now.AddMinutes(7));
        slip.ServiceName.Should().Be("Phòng A Standard");
        slip.PickupOrArrivalInstructions.Should().Be("Nhận phòng ở quầy tòa A.");
        slip.TermsSavedAtUtc.Should().Be(Booked);
        slip.EstimatedAmount.Should().Be(3_000_000m, "the booking's own 1.000.000 đ per night, not the new list price");
        slip.Guests.Should().Be(2);
    }

    [Fact]
    public async Task A_booking_that_switched_room_before_this_release_shows_the_live_room_with_the_legacy_note()
    {
        var s = await SeedAsync(CommercialService.CategoryHotel);
        var (a, b) = await RoomsAsync(s);
        var booking = await BookAsync(s, a, CheckIn, CheckOut, 1, 2_000_000m);
        // fulfilment_json as written by develop b98dbe05: A's terms (no service id) and an accepted switch to B.
        var tracked = await s.Db.ServiceBookings.SingleAsync(item => item.Id == booking.Id);
        var json = JsonNode.Parse(tracked.FulfilmentJson!)!.AsObject();
        json["Terms"]!.AsObject().Remove("ServiceId");
        json["Changes"] = JsonSerializer.SerializeToNode(new[]
        {
            new ServiceChange(1, "traveler", Now, Now.AddHours(24), ServiceBooking.ChangeAccepted, CheckIn, CheckOut, 1, b.Id,
                b.Name, 3_000_000m, CheckIn, CheckOut, 1, a.Id, 2_000_000m, "", DecidedAt: Now.AddMinutes(5)),
        });
        s.Db.Entry(tracked).Property(item => item.FulfilmentJson).CurrentValue = json.ToJsonString();
        s.Db.Entry(tracked).Property(item => item.ServiceId).CurrentValue = b.Id;
        s.Db.Entry(tracked).Property(item => item.TotalPrice).CurrentValue = 3_000_000m;
        await s.Db.SaveChangesAsync();

        var slip = await SlipAsync(s, booking.Id, Now.AddMinutes(10));

        slip.ServiceName.Should().Be("Phòng B Deluxe", "A's terms must not be shown as B's");
        slip.PickupOrArrivalInstructions.Should().Be("Nhận phòng ở sảnh tòa B, mang CCCD.");
        slip.TermsSavedAtUtc.Should().BeNull("the slip shows the note for bookings without frozen terms");
        (await StoredAsync(s, booking.Id)).ReadUse()!.Terms!.ServiceName.Should().Be("Phòng A Standard", "nothing is rewritten");
    }
}