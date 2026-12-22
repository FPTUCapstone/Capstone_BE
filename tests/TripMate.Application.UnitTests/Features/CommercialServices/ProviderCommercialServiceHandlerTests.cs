using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Media;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Explore;
using TripMate.Application.Features.CommercialServices.Management;
using TripMate.Application.Features.CommercialServices.Stays;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

public sealed class ProviderCommercialServiceHandlerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-07T08:00:00Z");

    [Fact]
    public async Task Vehicle_provider_creates_service_uploads_cover_and_immediately_exposes_to_explore_and_availability()
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryVehicle);
        var handler = fixture.CreateHandler();

        var profile = await handler.Handle(new GetProviderWorkspaceProfileQuery(), default);
        profile.IsSuccess.Should().BeTrue();
        profile.Value!.Category.Should().Be(CommercialService.CategoryVehicle);
        profile.Value.LinkedPois.Should().ContainSingle(p => p.PoiId == fixture.Poi.Id);

        var created = await handler.Handle(new CreateProviderCommercialServiceCommand(
            new SaveProviderCommercialServiceInput(
                PoiId: fixture.Poi.Id,
                Name: "Honda AirBlade 160",
                Description: "Xe tay ga đời mới kèm 2 mũ bảo hiểm",
                PriceAmount: 150_000m,
                PriceUnit: CommercialService.PriceUnitPerDay,
                Capacity: 5,
                AvailabilityStatus: CommercialService.AvailabilityAvailable,
                PriceIncludesTax: true,
                RefundableDepositAmount: 500_000m,
                CoverImageUrl: null,
                FulfilmentLocationLabel: "123 Võ Nguyên Giáp, Đà Nẵng",
                PickupOrArrivalInstructions: "Mang CCCD và GPLX bản gốc",
                CancellationPolicySummary: "Hủy miễn phí trước 12 giờ",
                Attributes: new Dictionary<string, object?>
                {
                    ["transmission"] = "Tự động",
                    ["seats"] = 2,
                    ["licenseRequired"] = true,
                    ["ignoredField"] = "secret",
                })), default);

        created.IsSuccess.Should().BeTrue();
        created.Value!.Name.Should().Be("Honda AirBlade 160");
        created.Value.Attributes.Should().ContainKey("transmission");
        created.Value.Attributes.Should().NotContainKey("ignoredField");

        using var photoStream = new MemoryStream([1, 2, 3, 4]);
        var uploaded = await handler.Handle(
            new UploadProviderCommercialServiceCoverCommand(
                created.Value.Id,
                new ProviderImageFile(photoStream, photoStream.Length, "bike.jpg", "image/jpeg")),
            default);

        uploaded.IsSuccess.Should().BeTrue();
        uploaded.Value!.CoverImageUrl.Should().Be("https://res.cloudinary.com/demo/image/upload/service-cover.jpg");

        var explore = await new ExploreCommercialServicesQueryHandler(fixture.Database)
            .Handle(new ExploreCommercialServicesQuery(CommercialService.CategoryVehicle, null, 1, 10), default);
        explore.IsSuccess.Should().BeTrue();
        explore.Value!.Items.Should().ContainSingle(item =>
            item.Id == created.Value.Id
            && item.CoverImageUrl == "https://res.cloudinary.com/demo/image/upload/service-cover.jpg");

        var bookingHandler = new CommercialServiceBookingHandler(
            fixture.Database,
            fixture.Current.Object,
            fixture.Clock.Object,
            fixture.Lock.Object);
        var providerOptions = await bookingHandler.Handle(new ListBookableServiceOptions(ForProvider: true), default);
        providerOptions.IsSuccess.Should().BeTrue();
        providerOptions.Value!.Should().ContainSingle(item => item.Id == created.Value.Id);
    }

    [Fact]
    public async Task Provider_updates_service_and_cannot_modify_other_providers_service()
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryRestaurant);
        var handler = fixture.CreateHandler();

        var created = await handler.Handle(new CreateProviderCommercialServiceCommand(
            new SaveProviderCommercialServiceInput(
                PoiId: fixture.Poi.Id,
                Name: "Bàn gia đình 4 người",
                Description: "Khu vực view sông",
                PriceAmount: 0m,
                PriceUnit: CommercialService.PriceUnitPerPerson,
                Capacity: 6,
                AvailabilityStatus: CommercialService.AvailabilityAvailable,
                PriceIncludesTax: false,
                RefundableDepositAmount: null,
                CoverImageUrl: "https://example.com/table.jpg",
                FulfilmentLocationLabel: "Tầng 2",
                PickupOrArrivalInstructions: "Giữ bàn 15 phút",
                CancellationPolicySummary: "Hủy trước 2 giờ",
                Attributes: new Dictionary<string, object?> { ["cuisine"] = "Hải sản" })), default);
        created.IsSuccess.Should().BeTrue();

        var updated = await handler.Handle(new UpdateProviderCommercialServiceCommand(
            created.Value!.Id,
            new SaveProviderCommercialServiceInput(
                PoiId: fixture.Poi.Id,
                Name: "Bàn VIP view sông",
                Description: "Có máy lạnh",
                PriceAmount: 200_000m,
                PriceUnit: CommercialService.PriceUnitPerItem,
                Capacity: 4,
                AvailabilityStatus: CommercialService.AvailabilityUnavailable,
                PriceIncludesTax: true,
                RefundableDepositAmount: 100_000m,
                CoverImageUrl: "https://example.com/vip.jpg",
                FulfilmentLocationLabel: "Phòng VIP",
                PickupOrArrivalInstructions: "Đến trước 10 phút",
                CancellationPolicySummary: "Hủy trước 4 giờ",
                Attributes: new Dictionary<string, object?> { ["cuisine"] = "Đặc sản miền Trung" })), default);

        updated.IsSuccess.Should().BeTrue();
        updated.Value!.Name.Should().Be("Bàn VIP view sông");
        updated.Value.AvailabilityStatus.Should().Be(CommercialService.AvailabilityUnavailable);
        updated.Value.CoverImageUrl.Should().Be("https://example.com/vip.jpg");

        fixture.Current.SetupGet(current => current.UserId).Returns(999L);
        var forbidden = await handler.Handle(new ListProviderManagedServicesQuery(), default);
        forbidden.ErrorCode.Should().Be(ProviderServiceErrors.Forbidden);
    }

    [Fact]
    public async Task Hotel_provider_lists_only_owned_pois_eligible_for_stays()
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryHotel);
        var db = fixture.Database;
        var provider = await db.ServiceProviders.SingleAsync();
        var foodCategory = PoiCategory.Create("Ẩm thực", null);
        var legacyCategory = PoiCategory.Create("Tham quan", null);
        var restaurant = PointOfInterest.Create(foodCategory, "Riverside Restaurant", 16, 108, 1, Now);
        var hotelWithRoomService = PointOfInterest.Create(legacyCategory, "Riverside Inn", 16, 108, 1, Now);
        var unlinkedHotel = PointOfInterest.Create(fixture.Poi.Category, "Other Hotel", 16, 108, 1, Now);
        db.PointsOfInterest.AddRange(restaurant, hotelWithRoomService, unlinkedHotel);
        await db.SaveChangesAsync();

        db.ProviderPoiLinks.AddRange(
            ProviderPoiLink.Create(provider, restaurant),
            ProviderPoiLink.Create(provider, hotelWithRoomService));
        db.CommercialServices.Add(CommercialService.Create(
            provider, CommercialService.CategoryHotel, "Standard Room", 500_000m,
            CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND",
            priceIncludesTax: false, refundableDepositAmount: null, coverImageUrl: null,
            attributesJson: null, lastUpdatedAtUtc: Now, poiId: hotelWithRoomService.Id));
        await db.SaveChangesAsync();

        var handler = new StayInquiryHandler(db, fixture.Current.Object, fixture.Clock.Object, fixture.Lock.Object);
        var listings = await handler.Handle(new ListStayFacilities(null, null, null, Provider: true), default);

        listings.IsSuccess.Should().BeTrue();
        listings.Value!.Select(listing => listing.PoiId).Should()
            .BeEquivalentTo(new[] { fixture.Poi.Id, hotelWithRoomService.Id });

        var rejected = await handler.Handle(new PublishStayFacility(restaurant.Id, "Dining", false, false), default);
        rejected.ErrorCode.Should().Be("Stay.NotFound");
        var published = await handler.Handle(new PublishStayFacility(hotelWithRoomService.Id, "Stay by the river", true, true), default);
        published.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Hotel_provider_uploads_stay_cover_photo_and_list_returns_image_url()
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryHotel);
        fixture.Database.PoiPhotos.Add(PoiPhoto.Create(fixture.Poi, "https://example.com/old.jpg", sortOrder: 0));
        await fixture.Database.SaveChangesAsync();

        var stayHandler = new StayInquiryHandler(
            fixture.Database,
            fixture.Current.Object,
            fixture.Clock.Object,
            fixture.Lock.Object,
            fixture.Inspector.Object,
            fixture.Storage.Object);

        using var photoStream = new MemoryStream([9, 8, 7, 6]);
        var uploaded = await stayHandler.Handle(
            new UploadStayFacilityPhoto(
                fixture.Poi.Id,
                new ProviderImageFile(photoStream, photoStream.Length, "hotel.png", "image/png")),
            default);

        uploaded.IsSuccess.Should().BeTrue();
        uploaded.Value!.ImageUrl.Should().Be("https://res.cloudinary.com/demo/image/upload/service-cover.jpg");

        var listings = await stayHandler.Handle(new ListStayFacilities(null, null, null, Provider: true), default);
        listings.IsSuccess.Should().BeTrue();
        listings.Value!.Should().ContainSingle(item =>
            item.PoiId == fixture.Poi.Id
            && item.ImageUrl == "https://res.cloudinary.com/demo/image/upload/service-cover.jpg");

        var photos = await fixture.Database.PoiPhotos
            .Where(p => p.PointOfInterestId == fixture.Poi.Id)
            .OrderBy(p => p.SortOrder)
            .ToListAsync();
        photos.Should().HaveCount(2);
        photos[0].SortOrder.Should().Be(0);
        photos[0].Url.Should().Be("https://res.cloudinary.com/demo/image/upload/service-cover.jpg");
        photos[1].SortOrder.Should().Be(1);
    }

    [Fact]
    public async Task Update_rejects_lowering_capacity_below_existing_future_published_slot()
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryVehicle);
        var handler = fixture.CreateHandler();

        var created = await handler.Handle(new CreateProviderCommercialServiceCommand(
            new SaveProviderCommercialServiceInput(
                PoiId: fixture.Poi.Id,
                Name: "Honda Vision",
                Description: null,
                PriceAmount: 120_000m,
                PriceUnit: CommercialService.PriceUnitPerDay,
                Capacity: 10,
                AvailabilityStatus: CommercialService.AvailabilityAvailable,
                PriceIncludesTax: false,
                RefundableDepositAmount: null,
                CoverImageUrl: null,
                FulfilmentLocationLabel: null,
                PickupOrArrivalInstructions: null,
                CancellationPolicySummary: null,
                Attributes: null)), default);
        created.IsSuccess.Should().BeTrue();

        fixture.Database.ServiceAvailability.Add(new ServiceAvailability(created.Value!.Id, Now.AddDays(2), 6));
        await fixture.Database.SaveChangesAsync();

        var tooLow = await handler.Handle(new UpdateProviderCommercialServiceCommand(
            created.Value.Id,
            new SaveProviderCommercialServiceInput(
                PoiId: fixture.Poi.Id,
                Name: "Honda Vision",
                Description: null,
                PriceAmount: 120_000m,
                PriceUnit: CommercialService.PriceUnitPerDay,
                Capacity: 4,
                AvailabilityStatus: CommercialService.AvailabilityAvailable,
                PriceIncludesTax: false,
                RefundableDepositAmount: null,
                CoverImageUrl: null,
                FulfilmentLocationLabel: null,
                PickupOrArrivalInstructions: null,
                CancellationPolicySummary: null,
                Attributes: null)), default);
        tooLow.IsFailure.Should().BeTrue();
        tooLow.ErrorCode.Should().Be(ProviderServiceErrors.InvalidInput);

        var ok = await handler.Handle(new UpdateProviderCommercialServiceCommand(
            created.Value.Id,
            new SaveProviderCommercialServiceInput(
                PoiId: fixture.Poi.Id,
                Name: "Honda Vision",
                Description: null,
                PriceAmount: 120_000m,
                PriceUnit: CommercialService.PriceUnitPerDay,
                Capacity: 6,
                AvailabilityStatus: CommercialService.AvailabilityAvailable,
                PriceIncludesTax: false,
                RefundableDepositAmount: null,
                CoverImageUrl: null,
                FulfilmentLocationLabel: null,
                PickupOrArrivalInstructions: null,
                CancellationPolicySummary: null,
                Attributes: null)), default);
        ok.IsSuccess.Should().BeTrue();
        ok.Value!.Capacity.Should().Be(6);
    }

    [Fact]
    public async Task Create_validates_price_precision_category_unit_and_json_element_attributes()
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryVehicle);
        var handler = fixture.CreateHandler();

        var badPrecision = await handler.Handle(new CreateProviderCommercialServiceCommand(
            new SaveProviderCommercialServiceInput(
                PoiId: fixture.Poi.Id,
                Name: "Xe số",
                Description: null,
                PriceAmount: 100_000.123m,
                PriceUnit: CommercialService.PriceUnitPerDay,
                Capacity: 2,
                AvailabilityStatus: CommercialService.AvailabilityAvailable,
                PriceIncludesTax: false,
                RefundableDepositAmount: null,
                CoverImageUrl: null,
                FulfilmentLocationLabel: null,
                PickupOrArrivalInstructions: null,
                CancellationPolicySummary: null,
                Attributes: null)), default);
        badPrecision.ErrorCode.Should().Be(ProviderServiceErrors.InvalidInput);

        var wrongUnit = await handler.Handle(new CreateProviderCommercialServiceCommand(
            new SaveProviderCommercialServiceInput(
                PoiId: fixture.Poi.Id,
                Name: "Xe số",
                Description: null,
                PriceAmount: 100_000m,
                PriceUnit: CommercialService.PriceUnitPerNight,
                Capacity: 2,
                AvailabilityStatus: CommercialService.AvailabilityAvailable,
                PriceIncludesTax: false,
                RefundableDepositAmount: null,
                CoverImageUrl: null,
                FulfilmentLocationLabel: null,
                PickupOrArrivalInstructions: null,
                CancellationPolicySummary: null,
                Attributes: null)), default);
        wrongUnit.ErrorCode.Should().Be(ProviderServiceErrors.InvalidInput);

        using var doc = System.Text.Json.JsonDocument.Parse("""{"transmission":"Tự động","seats":2,"licenseRequired":true}""");
        var jsonElementAttrs = doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => (object?)p.Value.Clone());

        var valid = await handler.Handle(new CreateProviderCommercialServiceCommand(
            new SaveProviderCommercialServiceInput(
                PoiId: fixture.Poi.Id,
                Name: "Xe số Wave",
                Description: null,
                PriceAmount: 100_000m,
                PriceUnit: CommercialService.PriceUnitPerDay,
                Capacity: 2,
                AvailabilityStatus: CommercialService.AvailabilityAvailable,
                PriceIncludesTax: false,
                RefundableDepositAmount: null,
                CoverImageUrl: null,
                FulfilmentLocationLabel: null,
                PickupOrArrivalInstructions: null,
                CancellationPolicySummary: null,
                Attributes: jsonElementAttrs)), default);
        valid.IsSuccess.Should().BeTrue();
        valid.Value!.Attributes["transmission"].Should().Be("Tự động");
        valid.Value.Attributes["seats"].Should().Be(2);
        valid.Value.Attributes["licenseRequired"].Should().Be(true);
    }

    private static SaveProviderCommercialServiceInput Room(long poiId, string name = "Deluxe Room", string unit = CommercialService.PriceUnitPerNight,
        int? capacity = 4, decimal price = 1_200_000m, string availability = CommercialService.AvailabilityAvailable,
        Dictionary<string, object?>? attributes = null) =>
        new(PoiId: poiId, Name: name, Description: "Phòng hướng biển", PriceAmount: price, PriceUnit: unit, Capacity: capacity,
            AvailabilityStatus: availability, PriceIncludesTax: true, RefundableDepositAmount: null, CoverImageUrl: null,
            FulfilmentLocationLabel: null, PickupOrArrivalInstructions: null, CancellationPolicySummary: "Hủy miễn phí trước 48 giờ",
            Attributes: attributes);

    [Theory]
    [InlineData(CommercialService.CategoryHotel, CommercialService.PriceUnitPerNight)]
    [InlineData(CommercialService.CategoryVehicle, CommercialService.PriceUnitPerDay)]
    public async Task Provider_can_publish_and_disable_security_and_late_fee_terms(string category, string unit)
    {
        await using var fixture = await Fixture.Create(category);
        var handler = fixture.CreateHandler();
        var fields = new Dictionary<string, object?>
        {
            ["lateFeePerHour"] = 50_000,
            ["lateGraceMinutes"] = 15,
            ["lateFeeCap"] = 150_000,
        };
        if (category == CommercialService.CategoryHotel) fields["hotelSecurityEnabled"] = true;
        var input = Room(fixture.Poi.Id, unit: unit, attributes: fields) with { RefundableDepositAmount = 300_000m };
        var created = await handler.Handle(new CreateProviderCommercialServiceCommand(input), default);
        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
        created.Value!.Attributes.Should().BeEquivalentTo(fields);
        var listed = await handler.Handle(new ListProviderManagedServicesQuery(), default);
        listed.Value!.Single().Attributes.Should().BeEquivalentTo(fields);
        var cleared = await handler.Handle(new UpdateProviderCommercialServiceCommand(created.Value.Id,
            input with { Attributes = null, RefundableDepositAmount = null }), default);
        cleared.IsSuccess.Should().BeTrue(cleared.ErrorMessage);
        cleared.Value!.Attributes.Should().BeEmpty();
        cleared.Value.RefundableDepositAmount.Should().BeNull();
    }

    [Theory]
    [InlineData("lateFeePerHour", "-1")]
    [InlineData("lateFeePerHour", "0")]
    [InlineData("lateFeePerHour", "1000000000")]
    [InlineData("lateFeePerHour", "\"50000\"")]
    [InlineData("lateFeePerHour", "2.5")]
    [InlineData("lateFeePerHour", "1e100")]
    [InlineData("lateGraceMinutes", "-1")]
    [InlineData("lateGraceMinutes", "1441")]
    [InlineData("lateFeeCap", "0")]
    [InlineData("lateFeeCap", "true")]
    [InlineData("hotelSecurityEnabled", "true")]
    [InlineData("hotelSecurityEnabled", "\"true\"")]
    public async Task Malformed_fee_or_security_terms_are_not_published(string key, string jsonValue)
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryHotel);
        var fields = new Dictionary<string, object?> { ["lateFeePerHour"] = 50_000 };
        fields[key] = System.Text.Json.JsonSerializer.Deserialize<object>(jsonValue);
        var result = await fixture.CreateHandler().Handle(new CreateProviderCommercialServiceCommand(
            Room(fixture.Poi.Id, attributes: fields)), default);
        result.ErrorCode.Should().Be(ProviderServiceErrors.InvalidInput);
    }

    [Fact]
    public async Task Hotel_provider_creates_lists_and_updates_its_rooms()
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryHotel);
        var handler = fixture.CreateHandler();

        var created = await handler.Handle(new CreateProviderCommercialServiceCommand(Room(fixture.Poi.Id,
            attributes: new() { ["roomType"] = "Deluxe", ["beds"] = 2, ["ignored"] = "x" })), default);

        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
        created.Value!.Category.Should().Be(CommercialService.CategoryHotel);
        created.Value.PriceUnit.Should().Be(CommercialService.PriceUnitPerNight);
        created.Value.Capacity.Should().Be(4);
        created.Value.PoiId.Should().Be(fixture.Poi.Id);
        created.Value.Attributes.Should().ContainKey("roomType").And.NotContainKey("ignored");
        created.Value.FutureOpenSlotCount.Should().Be(0);
        // A new room keeps the default pay-at-venue policy until the provider chooses another.
        (await fixture.Database.CommercialServices.AsNoTracking().SingleAsync()).PaymentPolicy
            .Should().Be(CommercialService.PaymentPolicyPayAtVenue);

        var listed = await handler.Handle(new ListProviderManagedServicesQuery(), default);
        listed.Value.Should().ContainSingle(item => item.Id == created.Value.Id);
        listed.Value![0].PaymentPolicy.Should().Be(CommercialService.PaymentPolicyPayAtVenue);
        listed.Value[0].DepositPercent.Should().BeNull();
        listed.Value[0].PaymentChannelReady.Should().BeFalse();

        // Once the provider configures Full payment and has a Ready channel, the managed list exposes both.
        var roomEntity = await fixture.Database.CommercialServices.AsTracking().SingleAsync(item => item.Id == created.Value.Id);
        roomEntity.SetPaymentPolicy(CommercialService.PaymentPolicyFull, null, Now);
        var channel = OperatorPaymentChannel.Create(30L, Now);
        channel.SetCredentialRefs("client", "api", "checksum", "0123456789", "PARTNER", "970436", Now);
        channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", Now);
        fixture.Database.OperatorPaymentChannels.Add(channel);
        await fixture.Database.SaveChangesAsync();

        var refreshed = await handler.Handle(new ListProviderManagedServicesQuery(), default);
        refreshed.Value!.Should().ContainSingle(item =>
            item.Id == created.Value.Id
            && item.PaymentPolicy == CommercialService.PaymentPolicyFull
            && item.DepositPercent == null
            && item.PaymentChannelReady);

        var updated = await handler.Handle(new UpdateProviderCommercialServiceCommand(created.Value.Id,
            Room(fixture.Poi.Id, name: "Deluxe Ocean", capacity: 6, price: 1_500_000m, availability: CommercialService.AvailabilityUnavailable)), default);

        updated.IsSuccess.Should().BeTrue(updated.ErrorMessage);
        updated.Value!.Name.Should().Be("Deluxe Ocean");
        updated.Value.Capacity.Should().Be(6);
        updated.Value.PriceAmount.Should().Be(1_500_000m);
        updated.Value.AvailabilityStatus.Should().Be(CommercialService.AvailabilityUnavailable);
    }

    [Theory]
    [InlineData(CommercialService.PriceUnitPerDay)]
    [InlineData(CommercialService.PriceUnitPerPerson)]
    [InlineData(CommercialService.PriceUnitPerItem)]
    [InlineData("")]
    public async Task A_hotel_room_is_priced_per_night_only(string unit)
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryHotel);

        var result = await fixture.CreateHandler().Handle(
            new CreateProviderCommercialServiceCommand(Room(fixture.Poi.Id, unit: unit)), default);

        result.ErrorCode.Should().Be(ProviderServiceErrors.InvalidInput);
        fixture.Database.CommercialServices.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task A_hotel_room_needs_a_room_count(int? capacity)
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryHotel);

        var result = await fixture.CreateHandler().Handle(
            new CreateProviderCommercialServiceCommand(Room(fixture.Poi.Id, capacity: capacity)), default);

        result.ErrorCode.Should().Be(ProviderServiceErrors.InvalidInput);
    }

    [Fact]
    public async Task A_hotel_room_must_belong_to_a_poi_linked_to_the_provider()
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryHotel);
        var other = PointOfInterest.Create(fixture.Poi.Category, "Someone Else's Hotel", 16, 108, 1, Now);
        fixture.Database.PointsOfInterest.Add(other);
        await fixture.Database.SaveChangesAsync();

        var result = await fixture.CreateHandler().Handle(
            new CreateProviderCommercialServiceCommand(Room(other.Id)), default);

        result.ErrorCode.Should().Be(ProviderServiceErrors.InvalidInput);
        fixture.Database.CommercialServices.Should().BeEmpty();
    }

    [Fact]
    public async Task A_hotel_provider_cannot_change_or_see_the_room_of_another_hotel()
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryHotel);
        var db = fixture.Database;
        var otherUser = new User
        {
            Id = 31,
            FullName = "Other Hotel",
            Email = "other-hotel@example.com",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
        };
        var otherProvider = ServiceProvider.Create("Other Hotel", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
        otherProvider.AssignAccount(otherUser);
        var otherPoi = PointOfInterest.Create(fixture.Poi.Category, "Other Hotel POI", 16, 108, 1, Now);
        db.Users.Add(otherUser);
        db.ServiceProviders.Add(otherProvider);
        db.PointsOfInterest.Add(otherPoi);
        await db.SaveChangesAsync();
        db.ProviderPoiLinks.Add(ProviderPoiLink.Create(otherProvider, otherPoi));
        var foreign = CommercialService.Create(otherProvider, CommercialService.CategoryHotel, "Foreign Room", 900_000m,
            CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Now,
            poiId: otherPoi.Id, capacity: 2);
        db.CommercialServices.Add(foreign);
        await db.SaveChangesAsync();
        var handler = fixture.CreateHandler();

        var update = await handler.Handle(new UpdateProviderCommercialServiceCommand(foreign.Id, Room(fixture.Poi.Id)), default);
        var listed = await handler.Handle(new ListProviderManagedServicesQuery(), default);

        update.ErrorCode.Should().Be(ProviderServiceErrors.NotFound);
        listed.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task A_hotel_room_cover_is_still_managed_with_the_stay_listing_not_here()
    {
        await using var fixture = await Fixture.Create(CommercialService.CategoryHotel);
        var handler = fixture.CreateHandler();
        var created = await handler.Handle(new CreateProviderCommercialServiceCommand(Room(fixture.Poi.Id)), default);
        using var stream = new MemoryStream([1, 2, 3, 4]);

        var result = await handler.Handle(new UploadProviderCommercialServiceCoverCommand(created.Value!.Id,
            new ProviderImageFile(stream, stream.Length, "room.jpg", "image/jpeg")), default);

        result.ErrorCode.Should().Be(ProviderServiceErrors.CategoryNotSupported);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public ApplicationDbContext Database { get; } = new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options);
        public Mock<ICurrentUserService> Current { get; } = new();
        public Mock<IDateTimeProvider> Clock { get; } = new();
        public Mock<IServiceProviderRequestLock> Lock { get; } = new();
        public Mock<ITourMediaImageInspector> Inspector { get; } = new();
        public Mock<IPoiPhotoStorage> Storage { get; } = new();
        public PointOfInterest Poi { get; private set; } = null!;

        public static async Task<Fixture> Create(string category)
        {
            var fixture = new Fixture();
            var db = fixture.Database;

            var user = new User
            {
                Id = 30,
                FullName = "Partner Demo",
                Email = "partner@example.com",
                PhoneNumber = "0901234567",
                Role = UserRole.ServiceProvider,
                Status = AccountStatus.Active,
                MustChangePassword = false,
            };
            db.Users.Add(user);

            var provider = ServiceProvider.Create("Da Nang Partner", category, ServiceProvider.StatusActive, "partner@example.com", "0901234567");
            provider.AssignAccount(user);
            db.ServiceProviders.Add(provider);

            var poiCategory = PoiCategory.Create(category, null);
            db.PoiCategories.Add(poiCategory);
            var poi = PointOfInterest.Create(poiCategory, "Da Nang Hub", 16.0544m, 108.2022m, 1, Now, "123 Bạch Đằng");
            db.PointsOfInterest.Add(poi);
            await db.SaveChangesAsync();

            db.ProviderPoiLinks.Add(ProviderPoiLink.Create(provider, poi));
            await db.SaveChangesAsync();

            fixture.Poi = poi;
            fixture.Current.SetupGet(current => current.UserId).Returns(user.Id);
            fixture.Current.SetupGet(current => current.Role).Returns(nameof(UserRole.ServiceProvider));
            fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(Now);
            fixture.Inspector
                .Setup(inspector => inspector.InspectAsync(It.IsAny<TourMediaImageSource>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(TourMediaImageInspectionResult.Accepted(
                    new InspectedTourMediaImage([1, 2, 3], "image/jpeg", "jpg", 800, 600, new string('a', 64))));
            fixture.Storage
                .Setup(storage => storage.UploadAsync(It.IsAny<string>(), It.IsAny<InspectedTourMediaImage>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Uri("https://res.cloudinary.com/demo/image/upload/service-cover.jpg"));

            return fixture;
        }

        public ProviderCommercialServiceHandler CreateHandler() =>
            new(Database, Current.Object, Clock.Object, Inspector.Object, Storage.Object);

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}