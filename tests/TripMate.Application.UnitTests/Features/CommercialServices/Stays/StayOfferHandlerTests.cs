using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.CommercialServices.Stays;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Stays;

/// <summary>TM-231 plan E2–E4 (spec SB-12, SB-13, §12.5 E1–E5): offers answering a hotel inquiry.</summary>
public sealed class StayOfferHandlerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-09T03:00:00Z");
    private static readonly DateOnly Arrival = new(2026, 12, 20);
    private static readonly DateOnly Departure = new(2026, 12, 22);
    // 14:00 and 12:00 in Vietnam.
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-20T07:00:00Z");
    private static readonly DateTimeOffset End = DateTimeOffset.Parse("2026-12-22T05:00:00Z");

    // ---------------------------------------------------------------- create (E1, E2)

    [Fact]
    public async Task Create_opens_an_offer_for_the_inquiry_dates_and_answers_the_inquiry()
    {
        await using var world = await World.CreateAsync();

        var result = await world.CreateOfferAsync(note: "  Có bữa sáng  ");

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var offer = result.Value;
        offer.Status.Should().Be(ServiceOffer.Open);
        offer.StartsAtUtc.Should().Be(Start);
        offer.EndsAtUtc.Should().Be(End);
        offer.ExpiresAtUtc.Should().Be(Now.AddHours(24));
        offer.TotalPrice.Should().Be(2_400_000m);
        offer.Note.Should().Be("Có bữa sáng");
        offer.ServiceName.Should().Be("Deluxe");
        (await world.Db.StayInquiries.AsNoTracking().SingleAsync()).Status.Should().Be(StayInquiry.Replied);
        var notice = await world.Db.Notifications.AsNoTracking().SingleAsync(item => item.Type == "StayOfferSent");
        notice.UserId.Should().Be(world.TravelerId);
        notice.Body.Should().Contain("2.400.000 VND");
        (await world.Db.AuditLogs.AsNoTracking().SingleAsync()).ActionType.Should().Be(StayInquiryHandler.OfferCreatedAction);
    }

    [Fact]
    public async Task Create_by_a_provider_who_does_not_own_the_poi_is_not_found()
    {
        await using var world = await World.CreateAsync();

        var result = await world.CreateOfferAsync(actorId: world.OtherProviderId);

        result.ErrorCode.Should().Be("Stay.NotFound");
        world.Db.ServiceOffers.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_on_a_declined_inquiry_is_a_conflict()
    {
        await using var world = await World.CreateAsync();
        await world.DeclineInquiryAsync();

        var result = await world.CreateOfferAsync();

        result.ErrorCode.Should().Be("Stay.Conflict");
    }

    [Fact]
    public async Task Create_on_an_inquiry_with_an_accepted_offer_is_a_conflict()
    {
        await using var world = await World.CreateAsync();
        var first = (await world.CreateOfferAsync()).Value;
        (await world.AcceptAsync(first.Id)).IsSuccess.Should().BeTrue();

        var second = await world.CreateOfferAsync(price: 1_900_000m);

        second.ErrorCode.Should().Be("Stay.Conflict");
        (await world.Db.ServiceOffers.AsNoTracking().SingleAsync()).Status.Should().Be(ServiceOffer.Accepted);
    }

    [Fact]
    public async Task Decline_after_reply_or_withdrawn_offer_succeeds_and_closes_an_open_offer()
    {
        await using var world = await World.CreateAsync();
        var offer = (await world.CreateOfferAsync()).Value;

        var declined = await world.Handler(world.ProviderId, UserRole.ServiceProvider)
            .Handle(new ReplyToStayInquiry(world.InquiryId, Declined: true, Reply: "Đã hết phòng."), default);

        declined.IsSuccess.Should().BeTrue(declined.ErrorMessage);
        declined.Value.Status.Should().Be(StayInquiry.Declined);
        declined.Value.Reply.Should().Be("Đã hết phòng.");
        (await world.Db.ServiceOffers.AsNoTracking().SingleAsync(item => item.Id == offer.Id)).Status
            .Should().Be(ServiceOffer.Withdrawn);
        world.Db.Notifications.Count(item => item.UserId == world.TravelerId && item.Type == "StayInquiryResponded")
            .Should().Be(1);
    }

    [Fact]
    public async Task Decline_after_an_offer_is_accepted_is_refused()
    {
        await using var world = await World.CreateAsync();
        var offer = (await world.CreateOfferAsync()).Value;
        (await world.AcceptAsync(offer.Id)).IsSuccess.Should().BeTrue();

        var declined = await world.Handler(world.ProviderId, UserRole.ServiceProvider)
            .Handle(new ReplyToStayInquiry(world.InquiryId, Declined: true, Reply: "Hết phòng."), default);

        declined.ErrorCode.Should().Be("Stay.Conflict");
        (await world.Db.StayInquiries.AsNoTracking().SingleAsync()).Status.Should().Be(StayInquiry.Replied);
    }

    [Fact]
    public async Task Decline_after_a_text_reply_succeeds_but_a_second_non_decline_reply_is_still_refused()
    {
        await using var world = await World.CreateAsync();
        var firstReply = await world.Handler(world.ProviderId, UserRole.ServiceProvider)
            .Handle(new ReplyToStayInquiry(world.InquiryId, Declined: false, Reply: "Cơ sở đang kiểm tra phòng."), default);
        firstReply.IsSuccess.Should().BeTrue(firstReply.ErrorMessage);

        var secondReply = await world.Handler(world.ProviderId, UserRole.ServiceProvider)
            .Handle(new ReplyToStayInquiry(world.InquiryId, Declined: false, Reply: "Nội dung khác."), default);
        secondReply.ErrorCode.Should().Be("Stay.Conflict");

        var declined = await world.Handler(world.ProviderId, UserRole.ServiceProvider)
            .Handle(new ReplyToStayInquiry(world.InquiryId, Declined: true, Reply: "Rất tiếc đã hết phòng."), default);
        declined.IsSuccess.Should().BeTrue(declined.ErrorMessage);
        declined.Value.Status.Should().Be(StayInquiry.Declined);
        declined.Value.Reply.Should().Be("Rất tiếc đã hết phòng.");
    }

    [Fact]
    public async Task Create_needs_an_available_hotel_service_of_the_inquiry_poi()
    {
        await using var world = await World.CreateAsync();

        (await world.CreateOfferAsync(serviceId: world.RestaurantId)).ErrorCode
            .Should().Be(CommercialServiceErrorCodes.OfferServiceMismatch);
        (await world.CreateOfferAsync(serviceId: world.ElsewhereHotelId)).ErrorCode
            .Should().Be(CommercialServiceErrorCodes.OfferServiceMismatch);
        (await world.CreateOfferAsync(serviceId: 9_999)).ErrorCode
            .Should().Be(CommercialServiceErrorCodes.OfferServiceMismatch);
        await world.MakeServiceUnavailableAsync();
        (await world.CreateOfferAsync()).ErrorCode.Should().Be(CommercialServiceErrorCodes.OfferServiceMismatch);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(500.5)]
    [InlineData(10_000_000_000)]
    public async Task Create_rejects_a_price_that_is_not_a_positive_whole_amount_within_the_limit(double price)
    {
        await using var world = await World.CreateAsync();

        var result = await world.CreateOfferAsync(price: (decimal)price);

        result.ErrorCode.Should().Be("Stay.InvalidInput");
    }

    [Fact]
    public async Task Create_checks_the_room_count_against_the_service_capacity()
    {
        await using var world = await World.CreateAsync(capacity: 3);

        (await world.CreateOfferAsync(quantity: 0)).ErrorCode.Should().Be("Stay.InvalidInput");
        (await world.CreateOfferAsync(quantity: 4)).ErrorCode.Should().Be("Stay.InvalidInput");
        (await world.CreateOfferAsync(quantity: 3)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Create_after_the_arrival_instant_is_a_conflict()
    {
        await using var world = await World.CreateAsync();
        world.Clock.UtcNow = Start;

        var result = await world.CreateOfferAsync();

        result.ErrorCode.Should().Be("Stay.Conflict");
    }

    [Fact]
    public async Task Create_for_an_online_policy_needs_a_ready_channel_and_a_payable_amount()
    {
        await using var world = await World.CreateAsync(policy: CommercialService.PaymentPolicyFull, channelReady: false);

        (await world.CreateOfferAsync()).ErrorCode.Should().Be(CommercialServiceErrorCodes.ChannelNotReady);
        await world.AddReadyChannelAsync();
        (await world.CreateOfferAsync()).IsSuccess.Should().BeTrue();
        (await world.CreateOfferAsync(price: 1_999)).ErrorCode.Should().Be(CommercialServiceErrorCodes.AmountTooSmall);
        (await world.CreateOfferAsync(price: 2_000)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task A_new_offer_withdraws_the_open_one_and_only_one_stays_open()
    {
        await using var world = await World.CreateAsync();
        var first = (await world.CreateOfferAsync(price: 2_000_000m)).Value;

        var second = (await world.CreateOfferAsync(price: 1_800_000m)).Value;

        (await world.Db.ServiceOffers.AsNoTracking().SingleAsync(item => item.Id == first.Id)).Status
            .Should().Be(ServiceOffer.Withdrawn);
        (await world.Db.ServiceOffers.AsNoTracking().SingleAsync(item => item.Id == second.Id)).Status
            .Should().Be(ServiceOffer.Open);
        world.Db.ServiceOffers.Count(item => item.Status == ServiceOffer.Open).Should().Be(1);
    }

    [Fact]
    public async Task A_new_offer_expires_an_overdue_open_one_instead_of_withdrawing_it()
    {
        await using var world = await World.CreateAsync();
        var first = (await world.CreateOfferAsync()).Value;
        world.Clock.UtcNow = Now.AddHours(25);

        var second = await world.CreateOfferAsync();

        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        (await world.Db.ServiceOffers.AsNoTracking().SingleAsync(item => item.Id == first.Id)).Status
            .Should().Be(ServiceOffer.Expired);
    }

    [Fact]
    public async Task Only_active_service_providers_can_create_offers()
    {
        await using var world = await World.CreateAsync();

        var traveler = await world.CreateOfferAsync(actorId: world.TravelerId, role: UserRole.Traveler);
        var locked = await world.LockProviderAsync();
        var lockedResult = await world.CreateOfferAsync();

        traveler.ErrorCode.Should().Be("Stay.Forbidden");
        locked.Should().BeTrue();
        lockedResult.ErrorCode.Should().Be("Stay.Forbidden");
    }

    // ---------------------------------------------------------------- withdraw (E2)

    [Fact]
    public async Task Withdraw_closes_the_offer_tells_the_traveler_and_repeats_quietly()
    {
        await using var world = await World.CreateAsync();
        var offer = (await world.CreateOfferAsync()).Value;

        var first = await world.WithdrawAsync(offer.Id);
        var repeat = await world.WithdrawAsync(offer.Id);

        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        first.Value.Status.Should().Be(ServiceOffer.Withdrawn);
        repeat.IsSuccess.Should().BeTrue(repeat.ErrorMessage);
        world.Db.Notifications.Count(item => item.Type == "StayOfferWithdrawn").Should().Be(1);
        world.Db.AuditLogs.Count(item => item.ActionType == StayInquiryHandler.OfferWithdrawnAction).Should().Be(1);
    }

    [Fact]
    public async Task Withdraw_by_another_provider_is_not_found()
    {
        await using var world = await World.CreateAsync();
        var offer = (await world.CreateOfferAsync()).Value;

        var result = await world.WithdrawAsync(offer.Id, actorId: world.OtherProviderId);

        result.ErrorCode.Should().Be("Stay.NotFound");
    }

    [Fact]
    public async Task Withdraw_of_an_accepted_or_overdue_offer_is_refused()
    {
        await using var acceptedWorld = await World.CreateAsync();
        var offer = (await acceptedWorld.CreateOfferAsync()).Value;
        (await acceptedWorld.AcceptAsync(offer.Id)).IsSuccess.Should().BeTrue();
        (await acceptedWorld.WithdrawAsync(offer.Id)).ErrorCode.Should().Be(CommercialServiceErrorCodes.OfferNotOpen);

        await using var overdueWorld = await World.CreateAsync();
        var overdue = (await overdueWorld.CreateOfferAsync()).Value;
        overdueWorld.Clock.UtcNow = Now.AddHours(25);
        var late = await overdueWorld.WithdrawAsync(overdue.Id);
        late.ErrorCode.Should().Be(CommercialServiceErrorCodes.OfferExpired);
        (await overdueWorld.Db.ServiceOffers.AsNoTracking().SingleAsync(item => item.Id == overdue.Id)).Status
            .Should().Be(ServiceOffer.Expired);
    }

    // ---------------------------------------------------------------- accept (E3, E4)

    [Fact]
    public async Task Accept_of_a_prepaid_offer_creates_a_booking_awaiting_payment_at_the_offer_price()
    {
        await using var world = await World.CreateAsync(policy: CommercialService.PaymentPolicyDeposit, percent: 30,
            channelReady: true, contact: "Nguyen@Example.TEST");
        var offer = (await world.CreateOfferAsync(note: "Giá đặc biệt")).Value;

        var accepted = await world.AcceptAsync(offer.Id);

        accepted.IsSuccess.Should().BeTrue(accepted.ErrorMessage);
        accepted.Value.Status.Should().Be(ServiceBooking.AwaitingPayment);
        var booking = await world.Db.ServiceBookings.AsNoTracking().SingleAsync();
        booking.Id.Should().Be(accepted.Value.Id);
        booking.OfferId.Should().Be(offer.Id);
        booking.TotalPrice.Should().Be(2_400_000m);
        booking.AmountDueOnline.Should().Be(720_000m);
        booking.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyDeposit);
        booking.DepositPercent.Should().Be(30);
        booking.PaymentDeadlineUtc.Should().Be(Now.AddHours(24));
        booking.RespondedByUserId.Should().Be(world.ProviderId);
        booking.TravelerUserId.Should().Be(world.TravelerId);
        booking.StartAtUtc.Should().Be(Start);
        booking.EndAtUtc.Should().Be(End);
        booking.ContactEmail.Should().Be("nguyen@example.test");
        booking.ContactPhone.Should().BeNull();
        // TM-253 (D3): the terms are frozen; an offer only has a total, so no unit price is recorded.
        var terms = booking.ReadUse()!.Terms!;
        terms.SavedAt.Should().Be(Now);
        terms.PriceAmount.Should().BeNull();
        terms.CancellationRule.Should().Be(ServiceTerms.RuleTiered);
        booking.ContactName.Should().Be("Nguyễn Văn A");
        booking.SpecialRequest.Should().Be("Tầng cao");
        var stored = await world.Db.ServiceOffers.AsNoTracking().SingleAsync();
        stored.Status.Should().Be(ServiceOffer.Accepted);
        stored.ServiceBookingId.Should().Be(booking.Id);
        world.Db.Notifications.Count(item => item.UserId == world.ProviderId && item.Type == "StayOfferAccepted").Should().Be(1);
        world.Db.AuditLogs.Count(item => item.ActionType == StayInquiryHandler.OfferAcceptedAction).Should().Be(1);
    }

    [Fact]
    public async Task Accept_of_a_pay_at_venue_offer_confirms_the_booking_at_once_and_maps_a_phone_contact()
    {
        await using var world = await World.CreateAsync(contact: "+84 (905) 123-456");
        var offer = (await world.CreateOfferAsync()).Value;

        var accepted = await world.AcceptAsync(offer.Id);

        accepted.Value.Status.Should().Be(ServiceBooking.Confirmed);
        var booking = await world.Db.ServiceBookings.AsNoTracking().SingleAsync();
        booking.ContactPhone.Should().Be("+84905123456");
        booking.ContactEmail.Should().BeNull();
        booking.PaymentDeadlineUtc.Should().BeNull();
    }

    [Fact]
    public async Task Accepting_twice_returns_the_same_booking_without_a_second_one()
    {
        await using var world = await World.CreateAsync();
        var offer = (await world.CreateOfferAsync()).Value;

        var first = await world.AcceptAsync(offer.Id);
        world.Clock.UtcNow = Now.AddHours(30);
        var repeat = await world.AcceptAsync(offer.Id);

        repeat.IsSuccess.Should().BeTrue(repeat.ErrorMessage);
        repeat.Value.Id.Should().Be(first.Value.Id);
        world.Db.ServiceBookings.Should().HaveCount(1);
    }

    [Fact]
    public async Task Accept_of_a_withdrawn_offer_is_refused()
    {
        await using var world = await World.CreateAsync();
        var offer = (await world.CreateOfferAsync()).Value;
        await world.WithdrawAsync(offer.Id);

        var result = await world.AcceptAsync(offer.Id);

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.OfferNotOpen);
        world.Db.ServiceBookings.Should().BeEmpty();
    }

    [Fact]
    public async Task Accept_is_possible_until_the_exact_expiry_instant_and_then_expires_the_offer()
    {
        await using var acceptedWorld = await World.CreateAsync();
        var justInTime = (await acceptedWorld.CreateOfferAsync()).Value;
        acceptedWorld.Clock.UtcNow = Now.AddHours(24).AddTicks(-1);
        (await acceptedWorld.AcceptAsync(justInTime.Id)).IsSuccess.Should().BeTrue();

        await using var lateWorld = await World.CreateAsync();
        lateWorld.Clock.UtcNow = Now;
        var late = (await lateWorld.CreateOfferAsync()).Value;
        lateWorld.Clock.UtcNow = Now.AddHours(24);
        var result = await lateWorld.AcceptAsync(late.Id);

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.OfferExpired);
        (await lateWorld.Db.ServiceOffers.AsNoTracking().SingleAsync(item => item.Id == late.Id)).Status
            .Should().Be(ServiceOffer.Expired);
    }

    [Fact]
    public async Task Accept_by_another_traveler_is_not_found()
    {
        await using var world = await World.CreateAsync();
        var offer = (await world.CreateOfferAsync()).Value;

        var result = await world.AcceptAsync(offer.Id, actorId: world.OtherTravelerId);

        result.ErrorCode.Should().Be("Stay.NotFound");
        world.Db.ServiceBookings.Should().BeEmpty();
    }

    [Fact]
    public async Task Accept_when_the_service_is_no_longer_available_keeps_the_offer_open()
    {
        await using var world = await World.CreateAsync();
        var offer = (await world.CreateOfferAsync()).Value;
        await world.MakeServiceUnavailableAsync();

        var result = await world.AcceptAsync(offer.Id);

        result.ErrorCode.Should().Be("MSG75");
        (await world.Db.ServiceOffers.AsNoTracking().SingleAsync()).Status.Should().Be(ServiceOffer.Open);
    }

    [Fact]
    public async Task Accept_expires_an_offer_whose_payment_window_would_be_under_30_minutes()
    {
        await using var world = await World.CreateAsync(policy: CommercialService.PaymentPolicyFull, channelReady: true);
        var offer = (await world.CreateOfferAsync()).Value;
        // 29 minutes before check-in: less than the 30 minutes a traveler needs to pay.
        world.Clock.UtcNow = Start.AddMinutes(-29);
        await world.ExtendOfferAsync(offer.Id);

        var result = await world.AcceptAsync(offer.Id);

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.OfferExpired);
        (await world.Db.ServiceOffers.AsNoTracking().SingleAsync()).Status.Should().Be(ServiceOffer.Expired);
        world.Db.ServiceBookings.Should().BeEmpty();
    }

    [Fact]
    public async Task Accept_of_a_pay_at_venue_offer_needs_the_arrival_in_the_future()
    {
        await using var world = await World.CreateAsync();
        var offer = (await world.CreateOfferAsync()).Value;
        world.Clock.UtcNow = Start;
        await world.ExtendOfferAsync(offer.Id);

        var result = await world.AcceptAsync(offer.Id);

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.OfferExpired);
    }

    [Fact]
    public async Task Accept_rechecks_the_provider_channel_for_an_online_policy()
    {
        await using var world = await World.CreateAsync(policy: CommercialService.PaymentPolicyFull, channelReady: true);
        var offer = (await world.CreateOfferAsync()).Value;
        await world.DisableChannelAsync();

        var result = await world.AcceptAsync(offer.Id);

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.ChannelNotReady);
        (await world.Db.ServiceOffers.AsNoTracking().SingleAsync()).Status.Should().Be(ServiceOffer.Open);
    }

    // ---------------------------------------------------------------- inquiry detail (E4)

    [Fact]
    public async Task The_inquiry_detail_shows_the_latest_offer_to_both_parties_with_an_effective_status()
    {
        await using var world = await World.CreateAsync();
        var offer = (await world.CreateOfferAsync()).Value;

        var traveler = await world.InquiryAsync(world.TravelerId, provider: false);
        var provider = await world.InquiryAsync(world.ProviderId, provider: true);

        traveler.Value.Offer!.Id.Should().Be(offer.Id);
        traveler.Value.Offer.Status.Should().Be(ServiceOffer.Open);
        traveler.Value.Offer.FulfilmentLocationLabel.Should().Be("Quầy lễ tân tầng 1");
        traveler.Value.Offer.PickupOrArrivalInstructions.Should().Be("Nhận phòng từ 14:00, mang CCCD.");
        traveler.Value.FacilityAddress.Should().Be("123 Võ Nguyên Giáp, Đà Nẵng");
        traveler.Value.FacilityLatitude.Should().Be(16m);
        traveler.Value.FacilityLongitude.Should().Be(108m);
        provider.Value.Offer!.Id.Should().Be(offer.Id);
        provider.Value.FacilityAddress.Should().Be("123 Võ Nguyên Giáp, Đà Nẵng");
        world.Clock.UtcNow = Now.AddHours(24);
        (await world.InquiryAsync(world.TravelerId, provider: false)).Value.Offer!.Status
            .Should().Be(ServiceOffer.Expired, "an overdue open offer reads as expired before the job runs");
    }

    [Fact]
    public async Task The_inquiry_list_carries_the_offer_and_an_inquiry_without_one_has_none()
    {
        await using var world = await World.CreateAsync();
        (await world.InquiryAsync(world.TravelerId, provider: false)).Value.Offer.Should().BeNull();
        await world.CreateOfferAsync();

        var list = await world.Handler(world.TravelerId, UserRole.Traveler)
            .Handle(new ListStayInquiries(false, null, null), default);

        list.Value.Should().ContainSingle().Which.Offer.Should().NotBeNull();
    }

    // ---------------------------------------------------------------- expiry job (E4, E5)

    [Fact]
    public async Task The_job_expires_overdue_open_offers_once_and_tells_the_traveler()
    {
        await using var world = await World.CreateAsync();
        var overdue = (await world.CreateOfferAsync()).Value;
        world.Clock.UtcNow = Now.AddHours(24);
        var job = new ServiceRequestLifecycleProcessor(world.Db, Mock.Of<IServiceProviderRequestLock>(), world.Clock);

        var first = await job.ProcessAsync(default);
        var second = await job.ProcessAsync(default);

        first.Should().Be(1);
        second.Should().Be(0, "a rerun finds nothing to do");
        (await world.Db.ServiceOffers.AsNoTracking().SingleAsync(item => item.Id == overdue.Id)).Status
            .Should().Be(ServiceOffer.Expired);
        world.Db.Notifications.Count(item => item.Type == "StayOfferExpired" && item.UserId == world.TravelerId).Should().Be(1);
    }

    [Fact]
    public async Task The_job_leaves_offers_that_are_still_valid_alone()
    {
        await using var world = await World.CreateAsync();
        await world.CreateOfferAsync();
        world.Clock.UtcNow = Now.AddHours(24).AddTicks(-1);
        var job = new ServiceRequestLifecycleProcessor(world.Db, Mock.Of<IServiceProviderRequestLock>(), world.Clock);

        (await job.ProcessAsync(default)).Should().Be(0);

        (await world.Db.ServiceOffers.AsNoTracking().SingleAsync()).Status.Should().Be(ServiceOffer.Open);
    }

    // ---------------------------------------------------------------- world

    private sealed class World : IAsyncDisposable
    {
        public TestDbContext Db { get; } = TestDbContext.Create();
        public FakeDateTimeProvider Clock { get; } = new() { UtcNow = Now };
        public long ProviderId { get; private set; }
        public long OtherProviderId { get; private set; }
        public long TravelerId { get; private set; }
        public long OtherTravelerId { get; private set; }
        public long InquiryId { get; private set; }
        public long HotelId { get; private set; }
        public long RestaurantId { get; private set; }
        public long ElsewhereHotelId { get; private set; }

        public static async Task<World> CreateAsync(string policy = CommercialService.PaymentPolicyPayAtVenue,
            int? percent = null, bool channelReady = false, int? capacity = null,
            string contact = "traveler@example.test")
        {
            var world = new World();
            var db = world.Db;
            var provider = NewUser("provider@example.test", UserRole.ServiceProvider);
            var other = NewUser("other-provider@example.test", UserRole.ServiceProvider);
            var traveler = NewUser("traveler@example.test", UserRole.Traveler);
            var otherTraveler = NewUser("other-traveler@example.test", UserRole.Traveler);
            db.Users.AddRange(provider, other, traveler, otherTraveler);
            await db.SaveChangesAsync();
            world.ProviderId = provider.Id;
            world.OtherProviderId = other.Id;
            world.TravelerId = traveler.Id;
            world.OtherTravelerId = otherTraveler.Id;

            var hotelProvider = ServiceProvider.Create("Bien Xanh", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
            hotelProvider.AssignAccount(provider);
            var otherHotelProvider = ServiceProvider.Create("Khac", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
            otherHotelProvider.AssignAccount(other);
            db.ServiceProviders.AddRange(hotelProvider, otherHotelProvider);
            var hotelCategory = PoiCategory.Create("Hotel", null);
            var poi = PointOfInterest.Create(hotelCategory, "Bien Xanh Resort", 16, 108, provider.Id, Now, "123 Võ Nguyên Giáp, Đà Nẵng");
            var elsewhere = PointOfInterest.Create(hotelCategory, "Khach San Khac", 16.1m, 108.1m, other.Id, Now);
            db.PointsOfInterest.AddRange(poi, elsewhere);
            await db.SaveChangesAsync();
            db.Set<ProviderPoiLink>().AddRange(ProviderPoiLink.Create(hotelProvider, poi),
                ProviderPoiLink.Create(otherHotelProvider, elsewhere));

            var hotel = CommercialService.Create(hotelProvider, CommercialService.CategoryHotel, "Deluxe", 1_200_000m,
                CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null,
                Now, poiId: poi.Id, capacity: capacity,
                fulfilmentLocationLabel: "Quầy lễ tân tầng 1",
                pickupOrArrivalInstructions: "Nhận phòng từ 14:00, mang CCCD.");
            hotel.SetPaymentPolicy(policy, percent, Now);
            var restaurantProvider = ServiceProvider.Create("Nha hang Bien", CommercialService.CategoryRestaurant, ServiceProvider.StatusActive);
            restaurantProvider.AssignAccount(other);
            db.ServiceProviders.Add(restaurantProvider);
            var restaurant = CommercialService.Create(restaurantProvider, CommercialService.CategoryRestaurant, "Nha hang", 200_000m,
                CommercialService.PriceUnitPerPerson, CommercialService.AvailabilityAvailable, "VND", true, null, null, null,
                Now, poiId: poi.Id);
            var elsewhereHotel = CommercialService.Create(otherHotelProvider, CommercialService.CategoryHotel, "Phong khac",
                900_000m, CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null,
                null, null, Now, poiId: elsewhere.Id);
            db.CommercialServices.AddRange(hotel, restaurant, elsewhereHotel);

            var inquiry = new StayInquiry(poi.Id, traveler.Id, null, Arrival, Departure, 2, "Nguyễn Văn A", contact,
                "Tầng cao", Guid.NewGuid(), new string('A', 64), Now.AddHours(-1));
            db.StayInquiries.Add(inquiry);
            await db.SaveChangesAsync();
            world.InquiryId = inquiry.Id;
            world.HotelId = hotel.Id;
            world.RestaurantId = restaurant.Id;
            world.ElsewhereHotelId = elsewhereHotel.Id;
            if (channelReady) await world.AddReadyChannelAsync();
            return world;
        }

        public StayInquiryHandler Handler(long userId, UserRole role) =>
            new(Db, new FakeCurrentUserService { UserId = userId, Role = role.ToString() }, Clock,
                Mock.Of<IServiceProviderRequestLock>());

        public Task<TripMate.Application.Common.Models.Result<ServiceOfferView>> CreateOfferAsync(long? actorId = null,
            UserRole role = UserRole.ServiceProvider, long? serviceId = null, int quantity = 2, decimal price = 2_400_000m,
            string? note = null)
        {
            Db.ChangeTracker.Clear();
            return Handler(actorId ?? ProviderId, role)
                .Handle(new CreateServiceOffer(InquiryId, serviceId ?? HotelId, quantity, price, note), default);
        }

        public Task<TripMate.Application.Common.Models.Result<ServiceOfferView>> WithdrawAsync(long offerId, long? actorId = null)
        {
            Db.ChangeTracker.Clear();
            return Handler(actorId ?? ProviderId, UserRole.ServiceProvider).Handle(new WithdrawServiceOffer(offerId), default);
        }

        public Task<TripMate.Application.Common.Models.Result<TripMate.Application.Features.CommercialServices.Booking.CommercialServiceSubmission>>
            AcceptAsync(long offerId, long? actorId = null)
        {
            Db.ChangeTracker.Clear();
            return Handler(actorId ?? TravelerId, UserRole.Traveler).Handle(new AcceptServiceOffer(offerId), default);
        }

        public Task<TripMate.Application.Common.Models.Result<StayInquiryView>> InquiryAsync(long userId, bool provider)
        {
            Db.ChangeTracker.Clear();
            return Handler(userId, provider ? UserRole.ServiceProvider : UserRole.Traveler)
                .Handle(new GetStayInquiry(InquiryId, provider), default);
        }

        public async Task DeclineInquiryAsync()
        {
            var inquiry = await Db.StayInquiries.SingleAsync();
            inquiry.TryReply(true, "Hết phòng.");
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        public async Task MakeServiceUnavailableAsync()
        {
            var service = await Db.CommercialServices.SingleAsync(item => item.Id == HotelId);
            typeof(CommercialService).GetProperty(nameof(CommercialService.AvailabilityStatus))!
                .SetValue(service, CommercialService.AvailabilityUnavailable);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        public async Task<bool> LockProviderAsync()
        {
            var user = await Db.Users.SingleAsync(item => item.Id == ProviderId);
            user.Status = AccountStatus.Locked;
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
            return true;
        }

        public async Task AddReadyChannelAsync()
        {
            var channel = OperatorPaymentChannel.Create(ProviderId, Now);
            channel.SetCredentialRefs("client-ref", "api-ref", "checksum-ref", "0123456789", "PARTNER", "970436", Now);
            channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", Now);
            Db.OperatorPaymentChannels.Add(channel);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        public async Task DisableChannelAsync()
        {
            var channel = await Db.OperatorPaymentChannels.SingleAsync();
            channel.Disable(Now);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        /// <summary>Keeps an offer open while the clock jumps close to the stay (the 24 hours are not what is tested).</summary>
        public async Task ExtendOfferAsync(long offerId)
        {
            var offer = await Db.ServiceOffers.SingleAsync(item => item.Id == offerId);
            typeof(ServiceOffer).GetProperty(nameof(ServiceOffer.ExpiresAtUtc))!.SetValue(offer, Start.AddDays(1));
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        private static User NewUser(string email, UserRole role) => new()
        {
            FullName = email,
            Email = email,
            Role = role,
            Status = AccountStatus.Active,
        };

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }
}