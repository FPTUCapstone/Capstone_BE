using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Geo;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Media;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Management;
using TripMate.Application.Features.CommercialServices.Nearby;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.CommercialServices.Stays;

public sealed record StayFacility(long PoiId, string Name, string? Address, decimal Latitude, decimal Longitude,
    string? Description, bool Published, bool AcceptingRequests, string? ImageUrl = null, decimal? DistanceKm = null);

/// <summary>
/// The traveler's position for "stays near me" on the public catalog. Same contract as
/// <see cref="GetNearbyCommercialServicesQuery"/>: rounded before use, never stored or echoed.
/// </summary>
public sealed record StayNearbyOrigin(decimal? Latitude, decimal? Longitude, decimal? RadiusKm)
{
    public const decimal DefaultRadiusKm = GetNearbyCommercialServicesQuery.DefaultRadiusKm;
    public const decimal MaxRadiusKm = GetNearbyCommercialServicesQuery.MaxRadiusKm;
    public const int CoordinateDecimals = GetNearbyCommercialServicesQuery.CoordinateDecimals;
    public const int DistanceDecimals = 2;
}
public sealed record StayInquiryView(long Id, long PoiId, string FacilityName, long? ItineraryId, DateOnly Arrival,
    DateOnly Departure, int Guests, string ContactName, string Contact, string? Note, string Status, string? Reply,
    bool CanUseStartPoint = false, ServiceOfferView? Offer = null,
    string? FacilityAddress = null, decimal? FacilityLatitude = null, decimal? FacilityLongitude = null);
public sealed record StayInquiryBody(long PoiId, DateOnly Arrival, DateOnly Departure, int Guests,
    string? ContactName, string? Contact, string? Note, long? ItineraryId);
public sealed record ListStayFacilities(long? ItineraryId, string? Query, long? BeforeId, bool Provider, long? PoiId = null,
    StayNearbyOrigin? Near = null, bool? AcceptingRequests = null)
    : IRequest<Result<IReadOnlyList<StayFacility>>>;
public sealed record PublishStayFacility(long PoiId, string? Description, bool Published, bool AcceptingRequests)
    : IRequest<Result<StayFacility>>;
public sealed record UploadStayFacilityPhoto(long PoiId, ProviderImageFile Photo)
    : IRequest<Result<StayFacility>>;
public sealed record SubmitStayInquiry(StayInquiryBody Body, Guid Key) : IRequest<Result<StayInquiryView>>;
public sealed record ListStayInquiries(bool Provider, long? ItineraryId, long? BeforeId, string? Status = null)
    : IRequest<Result<IReadOnlyList<StayInquiryView>>>;
public sealed record GetStayInquiry(long Id, bool Provider) : IRequest<Result<StayInquiryView>>;
public sealed record ReplyToStayInquiry(long Id, bool Declined, string? Reply) : IRequest<Result<StayInquiryView>>;

public sealed partial class StayInquiryHandler(IApplicationDbContext db, ICurrentUserService currentUser,
    IDateTimeProvider clock, IServiceProviderRequestLock requestLock,
    ITourMediaImageInspector? imageInspector = null,
    IPoiPhotoStorage? photoStorage = null,
    ILogger<StayInquiryHandler>? logger = null)
    : IRequestHandler<ListStayFacilities, Result<IReadOnlyList<StayFacility>>>,
      IRequestHandler<PublishStayFacility, Result<StayFacility>>,
      IRequestHandler<UploadStayFacilityPhoto, Result<StayFacility>>,
      IRequestHandler<SubmitStayInquiry, Result<StayInquiryView>>,
      IRequestHandler<ListStayInquiries, Result<IReadOnlyList<StayInquiryView>>>,
      IRequestHandler<GetStayInquiry, Result<StayInquiryView>>,
      IRequestHandler<ReplyToStayInquiry, Result<StayInquiryView>>
{
    public const string FacilityClosedCode = "Stay.FacilityClosed";
    public const string InvalidContactCode = "Stay.InvalidContact";
    public const string InvalidPhotoCode = "Stay.InvalidPhoto";
    public const string PhotoStorageUnavailableCode = "Stay.PhotoStorageUnavailable";
    public const long MaxPhotoBytes = 5 * 1024 * 1024;

    // TM-77 finding P2-TM77-3: Guests and the stay length only had a lower bound (> 0),
    // so an unbounded upper value passed validation and reached the provider as-is.
    private const int MaxGuests = 50;
    private const int MaxStayNights = 30;

    private const string InquiryEntity = "StayInquiry";
    private const int PageSize = 30;

    private IQueryable<ProviderPoiLink> HotelOperators => db.ProviderPoiLinks.Where(link =>
        link.Provider.ServiceCategory == CommercialService.CategoryHotel
        && link.Provider.Status == ServiceProvider.StatusActive
        && link.Provider.User != null && link.Provider.User.Role == UserRole.ServiceProvider
        && link.Provider.User.Status == AccountStatus.Active && !link.Provider.User.MustChangePassword
        && link.Poi.Status == PointOfInterestStatus.Active);

    private IQueryable<long> OwnedPoiIds(long actorId) =>
        HotelOperators.Where(link => link.Provider.UserId == actorId).Select(link => link.PointOfInterestId);

    private IQueryable<PointOfInterest> OwnedStayPois(long actorId)
    {
        var ownedPoiIds = OwnedPoiIds(actorId);
        var accommodationPoiIds = PlanningPoiEligibility.AccommodationPoiIds(db);
        return db.PointsOfInterest.AsNoTracking()
            .Where(poi => ownedPoiIds.Contains(poi.Id) && accommodationPoiIds.Contains(poi.Id));
    }

    // TM-77 finding P2-TM77-3: the write path (SubmitStayInquiry) already re-checks the actor's
    // current account state; these read paths only checked "is authenticated" and must apply the
    // same Active/MustChangePassword gate a locked or not-yet-onboarded account should not pass.
    private Task<bool> IsActiveActorAsync(long actorId, CancellationToken token) =>
        db.Users.AnyAsync(user => user.Id == actorId
            && user.Status == AccountStatus.Active && !user.MustChangePassword, token);

    private IQueryable<PointOfInterest> PublicStayPois()
    {
        var accommodations = PlanningPoiEligibility.AccommodationPoiIds(db);
        return db.PointsOfInterest.AsNoTracking().Where(poi => poi.Status == PointOfInterestStatus.Active
            && accommodations.Contains(poi.Id)
            && (db.StayListings.Any(listing => listing.PoiId == poi.Id && listing.Published)
                || !db.StayListings.Any(listing => listing.PoiId == poi.Id)));
    }

    public async Task<Result<IReadOnlyList<StayFacility>>> Handle(ListStayFacilities request, CancellationToken token)
    {
        IQueryable<PointOfInterest> facilities;
        if (request.Provider)
        {
            if (currentUser.UserId is not long actorId || !await IsActiveActorAsync(actorId, token))
                return Forbidden<IReadOnlyList<StayFacility>>();
            facilities = OwnedStayPois(actorId);
        }
        else
        {
            facilities = PublicStayPois();
        }

        if (request.PoiId is long poiId) facilities = facilities.Where(poi => poi.Id == poiId);
        if (request.BeforeId is long beforeId) facilities = facilities.Where(poi => poi.Id < beforeId);
        if (!string.IsNullOrWhiteSpace(request.Query))
        {
            var term = request.Query.Trim();
            if (term.Length > 150) return Invalid<IReadOnlyList<StayFacility>>("Từ khóa quá dài.");
            facilities = facilities.Where(poi => poi.Name.Contains(term) || (poi.Address != null && poi.Address.Contains(term)));
        }

        NearbyWindow? near = null;
        if (request.Near is { } origin)
        {
            // Nearest-first has no stable id cursor, and the other modes order their own way.
            if (request.BeforeId is not null || request.Provider || request.ItineraryId is not null || request.PoiId is not null)
                return Invalid<IReadOnlyList<StayFacility>>("Không thể kết hợp vị trí với phân trang hoặc bộ lọc khác.");
            if (NearbyWindow.From(origin) is not { } window)
                return Invalid<IReadOnlyList<StayFacility>>(
                    $"Cần đủ vĩ độ, kinh độ hợp lệ và bán kính trong khoảng 0–{StayNearbyOrigin.MaxRadiusKm} km.");
            near = window;
            facilities = facilities.Where(poi => poi.Latitude >= window.MinLatitude && poi.Latitude <= window.MaxLatitude);
            if (window.FilterLongitude)
                facilities = facilities.Where(poi => poi.Longitude >= window.MinLongitude && poi.Longitude <= window.MaxLongitude);
        }

        var query = from poi in facilities
                    join listing in db.StayListings.AsNoTracking() on poi.Id equals listing.PoiId into matches
                    from listing in matches.DefaultIfEmpty()
                    select new
                    {
                        PoiId = poi.Id,
                        poi.Name,
                        poi.Address,
                        poi.Latitude,
                        poi.Longitude,
                        Description = listing != null ? listing.Description ?? poi.Description : poi.Description,
                        Published = listing != null && listing.Published,
                        AcceptingRequests = listing != null && listing.AcceptingRequests
                            && HotelOperators.Any(link => link.PointOfInterestId == poi.Id),
                        ImageUrl = db.PoiPhotos
                            .Where(photo => photo.PointOfInterestId == poi.Id)
                            .OrderBy(photo => photo.SortOrder)
                            .ThenBy(photo => photo.Id)
                            .Select(photo => photo.Url)
                            .FirstOrDefault(),
                    };

        if (request.AcceptingRequests is bool accepting)
            query = query.Where(item => item.AcceptingRequests == accepting);

        if (request.ItineraryId is long itineraryId)
        {
            if (currentUser.UserId is not long travelerId) return Forbidden<IReadOnlyList<StayFacility>>();
            var itinerary = await db.Itineraries.AsNoTracking().Where(item => item.Id == itineraryId && item.TravelerUserId == travelerId)
                .Select(item => new
                {
                    Latitude = item.SchedulingRequest == null ? (decimal?)null : item.SchedulingRequest.ExplorationLatitude,
                    Longitude = item.SchedulingRequest == null ? (decimal?)null : item.SchedulingRequest.ExplorationLongitude,
                }).SingleOrDefaultAsync(token);
            if (itinerary is null) return NotFound<IReadOnlyList<StayFacility>>();
            if (itinerary.Latitude is not decimal latitude || itinerary.Longitude is not decimal longitude)
                return Result.Success<IReadOnlyList<StayFacility>>([]);
            const decimal searchDegrees = 0.18m;
            query = query.Where(item => item.Latitude >= latitude - searchDegrees && item.Latitude <= latitude + searchDegrees
                && item.Longitude >= longitude - searchDegrees && item.Longitude <= longitude + searchDegrees);
            query = query
                .OrderByDescending(item => item.AcceptingRequests)
                .ThenBy(item => (item.Latitude - latitude) * (item.Latitude - latitude)
                    + (item.Longitude - longitude) * (item.Longitude - longitude))
                .ThenBy(item => item.PoiId).Take(8);
        }
        else if (near is { } window)
        {
            // Same equirectangular distance as GET /commercial-services/nearby, squared inside the database.
            var latitude = window.Latitude;
            var longitude = window.Longitude;
            var kmPerLatitudeDegree = GeoDistance.LatitudeKilometersPerDegree;
            var kmPerLongitudeDegree = window.KmPerLongitudeDegree;
            var radiusSquared = window.RadiusKm * window.RadiusKm;
            var rows = await query
                .Select(item => new
                {
                    Item = item,
                    DistanceSquared =
                        (item.Latitude - latitude) * kmPerLatitudeDegree * ((item.Latitude - latitude) * kmPerLatitudeDegree)
                        + (item.Longitude - longitude) * kmPerLongitudeDegree * ((item.Longitude - longitude) * kmPerLongitudeDegree),
                })
                .Where(row => row.DistanceSquared <= radiusSquared)
                .OrderBy(row => row.DistanceSquared)
                .ThenBy(row => row.Item.PoiId)
                .Take(PageSize)
                .ToListAsync(token);
            return Result.Success<IReadOnlyList<StayFacility>>(rows.Select(row => new StayFacility(row.Item.PoiId,
                row.Item.Name, row.Item.Address, row.Item.Latitude, row.Item.Longitude, row.Item.Description,
                row.Item.Published, row.Item.AcceptingRequests, row.Item.ImageUrl,
                decimal.Round((decimal)Math.Sqrt((double)row.DistanceSquared), StayNearbyOrigin.DistanceDecimals,
                    MidpointRounding.AwayFromZero))).ToList());
        }
        else query = query.OrderByDescending(item => item.PoiId).Take(PageSize);

        return Result.Success<IReadOnlyList<StayFacility>>(await query.Select(item => new StayFacility(item.PoiId, item.Name,
            item.Address, item.Latitude, item.Longitude, item.Description, item.Published, item.AcceptingRequests, item.ImageUrl)).ToListAsync(token));
    }

    public async Task<Result<StayFacility>> Handle(PublishStayFacility request, CancellationToken token)
    {
        if (currentUser.UserId is not long actorId) return Forbidden<StayFacility>();
        if (request.Description?.Trim().Length > 2000) return Invalid<StayFacility>("Mô tả vượt quá 2.000 ký tự.");
        return await db.ExecuteInTransactionAsync(async ct =>
        {
            db.ClearTrackedEntities();
            await requestLock.AcquireBookingAsync(request.PoiId, ct);
            var poi = await OwnedStayPois(actorId).SingleOrDefaultAsync(item => item.Id == request.PoiId, ct);
            if (poi is null) return NotFound<StayFacility>();
            var listing = await db.StayListings.SingleOrDefaultAsync(item => item.PoiId == request.PoiId, ct);
            if (listing is null)
            {
                listing = new StayListing(request.PoiId);
                db.StayListings.Add(listing);
            }

            listing.Update(request.Description, request.Published, request.AcceptingRequests);
            await db.SaveChangesAsync(ct);
            var imageUrl = await db.PoiPhotos.AsNoTracking()
                .Where(photo => photo.PointOfInterestId == poi.Id)
                .OrderBy(photo => photo.SortOrder)
                .ThenBy(photo => photo.Id)
                .Select(photo => photo.Url)
                .FirstOrDefaultAsync(ct);
            return Result.Success(new StayFacility(poi.Id, poi.Name, poi.Address, poi.Latitude, poi.Longitude,
                listing.Description ?? poi.Description, listing.Published, listing.AcceptingRequests, imageUrl));
        }, token);
    }

    public async Task<Result<StayFacility>> Handle(UploadStayFacilityPhoto request, CancellationToken token)
    {
        if (currentUser.UserId is not long actorId || !await IsActiveActorAsync(actorId, token))
            return Forbidden<StayFacility>();
        if (request.PoiId <= 0) return NotFound<StayFacility>();
        if (request.Photo.Length is <= 0 or > MaxPhotoBytes)
            return Result.Failure<StayFacility>(InvalidPhotoCode, "Vui lòng tải ảnh JPG, PNG hoặc WebP dung lượng tối đa 5 MB.");

        var ownsFacility = await OwnedStayPois(actorId).AnyAsync(item => item.Id == request.PoiId, token);
        if (!ownsFacility) return NotFound<StayFacility>();

        if (imageInspector is null || photoStorage is null)
            return Result.Failure<StayFacility>(PhotoStorageUnavailableCode, "Dịch vụ lưu trữ ảnh hiện đang tạm gián đoạn.");

        var inspection = await imageInspector.InspectAsync(
            new TourMediaImageSource(request.Photo.Content, request.Photo.Length, request.Photo.FileName, request.Photo.ContentType),
            token);
        if (inspection.Image is null)
            return Result.Failure<StayFacility>(InvalidPhotoCode, "Vui lòng tải ảnh JPG, PNG hoặc WebP dung lượng tối đa 5 MB.");

        var publicId = $"stay-photos/{request.PoiId}/{Guid.NewGuid():N}";
        var uploadedUri = await photoStorage.UploadAsync(publicId, inspection.Image, token);
        if (uploadedUri is null)
            return Result.Failure<StayFacility>(PhotoStorageUnavailableCode, "Không thể tải ảnh lên lúc này. Vui lòng thử lại.");

        var committed = false;
        try
        {
            var result = await db.ExecuteInTransactionAsync(async ct =>
            {
                db.ClearTrackedEntities();
                await requestLock.AcquireBookingAsync(request.PoiId, ct);
                var poi = await OwnedStayPois(actorId).SingleOrDefaultAsync(item => item.Id == request.PoiId, ct);
                if (poi is null) return NotFound<StayFacility>();

                var existingPhotos = await db.PoiPhotos.AsTracking()
                    .Where(photo => photo.PointOfInterestId == poi.Id)
                    .OrderBy(photo => photo.SortOrder)
                    .ThenBy(photo => photo.Id)
                    .ToListAsync(ct);

                for (var index = 0; index < existingPhotos.Count; index++)
                {
                    existingPhotos[index].SetSortOrder(index + 1);
                }

                db.PoiPhotos.Add(PoiPhoto.CreateForPoiId(poi.Id, uploadedUri.AbsoluteUri, "Ảnh cơ sở lưu trú", sortOrder: 0));
                await db.SaveChangesAsync(ct);

                var listing = await db.StayListings.AsNoTracking()
                    .SingleOrDefaultAsync(item => item.PoiId == poi.Id, ct);
                return Result.Success(new StayFacility(
                    poi.Id,
                    poi.Name,
                    poi.Address,
                    poi.Latitude,
                    poi.Longitude,
                    listing != null ? listing.Description ?? poi.Description : poi.Description,
                    listing != null && listing.Published,
                    listing != null && listing.AcceptingRequests,
                    uploadedUri.AbsoluteUri));
            }, token);

            committed = result.IsSuccess;
            return result;
        }
        finally
        {
            if (!committed)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    await photoStorage.DeleteAsync(publicId, timeout.Token);
                }
                catch (Exception exception)
                {
                    logger?.LogWarning(exception, "Could not remove uncommitted stay cover photo {PublicId}", publicId);
                }
            }
        }
    }

    public async Task<Result<StayInquiryView>> Handle(SubmitStayInquiry request, CancellationToken token)
    {
        if (currentUser.UserId is not long travelerId) return Forbidden<StayInquiryView>();
        var body = request.Body with
        {
            Contact = request.Body.Contact?.Trim(),
            ContactName = request.Body.ContactName?.Trim(),
            Note = string.IsNullOrWhiteSpace(request.Body.Note) ? null : request.Body.Note.Trim(),
        };
        if (body.PoiId <= 0 || body.ItineraryId <= 0 || body.Guests is <= 0 or > MaxGuests
            || body.Departure <= body.Arrival || body.Departure.DayNumber - body.Arrival.DayNumber > MaxStayNights
            || body.ContactName is not { Length: > 0 and <= 150 } || body.Contact is not { Length: > 0 and <= 254 }
            || body.Note?.Length > 1000 || request.Key == Guid.Empty)
            return Invalid<StayInquiryView>("Kiểm tra ngày lưu trú, số khách và thông tin liên hệ.");

        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body)));
        return await db.ExecuteInTransactionAsync(async ct =>
        {
            db.ClearTrackedEntities();
            await requestLock.AcquireOperationAsync(travelerId, request.Key, ct);
            if (!await db.Users.AnyAsync(user => user.Id == travelerId && user.Role == UserRole.Traveler
                && user.Status == AccountStatus.Active && !user.MustChangePassword, ct))
                return Forbidden<StayInquiryView>();

            var existing = await db.StayInquiries.AsNoTracking().SingleOrDefaultAsync(item =>
                item.TravelerId == travelerId && item.SubmitKey == request.Key, ct);
            if (existing is not null)
                return existing.SubmitHash == hash
                    ? Result.Success(await FindView(existing.Id, ct))
                    : Conflict<StayInquiryView>("Khóa gửi lại đã dùng cho yêu cầu khác.");

            if (!IsValidContact(body.Contact!))
                return Result.Failure<StayInquiryView>(InvalidContactCode, "Vui lòng nhập email hoặc số điện thoại hợp lệ.");

            var now = clock.UtcNow;
            if (body.Arrival < DateOnly.FromDateTime(now.ToOffset(ServiceBooking.VietnamOffset).DateTime))
                return Invalid<StayInquiryView>("Ngày nhận phòng phải từ hôm nay.");
            if (body.ItineraryId is long itineraryId && !await db.Itineraries.AnyAsync(item =>
                item.Id == itineraryId && item.TravelerUserId == travelerId, ct))
                return NotFound<StayInquiryView>();

            await requestLock.AcquireBookingAsync(body.PoiId, ct);
            var providerId = await HotelOperators.Where(link => link.PointOfInterestId == body.PoiId)
                .Select(link => link.Provider.UserId).SingleOrDefaultAsync(ct);
            var accommodations = PlanningPoiEligibility.AccommodationPoiIds(db);
            var isEligible = await db.PointsOfInterest.AsNoTracking().AnyAsync(poi => poi.Id == body.PoiId
                && poi.Status == PointOfInterestStatus.Active && accommodations.Contains(poi.Id), ct);
            if (providerId is null || !isEligible || !await db.StayListings.AnyAsync(item =>
                item.PoiId == body.PoiId && item.Published && item.AcceptingRequests, ct))
                return Result.Failure<StayInquiryView>(FacilityClosedCode, "Cơ sở hiện chưa nhận yêu cầu.");

            var inquiry = new StayInquiry(body.PoiId, travelerId, body.ItineraryId, body.Arrival, body.Departure,
                body.Guests, body.ContactName!, body.Contact!, body.Note, request.Key, hash, now);
            db.StayInquiries.Add(inquiry);
            await db.SaveChangesAsync(ct);
            AddNotice(providerId.Value, inquiry.Id, "StayInquirySent", "Yêu cầu lưu trú mới",
                "Mở yêu cầu để xem thông tin và phản hồi.", now);
            await db.SaveChangesAsync(ct);
            return Result.Success(await FindView(inquiry.Id, ct));
        }, token);
    }

    public async Task<Result<IReadOnlyList<StayInquiryView>>> Handle(ListStayInquiries request, CancellationToken token)
    {
        if (currentUser.UserId is not long actorId || !await IsActiveActorAsync(actorId, token))
            return Forbidden<IReadOnlyList<StayInquiryView>>();
        if (request.Status is not (null or StayInquiry.Sent or StayInquiry.Replied or StayInquiry.Declined))
            return Invalid<IReadOnlyList<StayInquiryView>>("Trạng thái yêu cầu lưu trú không hợp lệ.");

        var inquiries = db.StayInquiries.AsNoTracking();
        inquiries = request.Provider ? inquiries.Where(item => OwnedPoiIds(actorId).Contains(item.PoiId))
            : inquiries.Where(item => item.TravelerId == actorId);
        if (request.ItineraryId is long itineraryId)
        {
            var ownedItineraries = db.Itineraries.AsNoTracking().Where(item => item.TravelerUserId == actorId);
            var itinerary = await ownedItineraries.Where(item => item.Id == itineraryId)
                .Select(item => new { item.SchedulingRequestId })
                .SingleOrDefaultAsync(token);
            if (itinerary is null) return NotFound<IReadOnlyList<StayInquiryView>>();

            if (itinerary.SchedulingRequestId is long schedulingRequestId)
            {
                var versions = ownedItineraries.Where(item => item.SchedulingRequestId == schedulingRequestId)
                    .Select(item => (long?)item.Id);
                inquiries = inquiries.Where(item => versions.Contains(item.ItineraryId));
            }
            else
            {
                inquiries = inquiries.Where(item => item.ItineraryId == itineraryId);
            }
        }

        if (request.Status is string status) inquiries = inquiries.Where(item => item.Status == status);
        if (request.BeforeId is long beforeId) inquiries = inquiries.Where(item => item.Id < beforeId);
        return Result.Success<IReadOnlyList<StayInquiryView>>(await AttachOffersAsync(
            await Views(inquiries.OrderByDescending(item => item.Id).Take(PageSize)).ToListAsync(token), token));
    }

    public async Task<Result<StayInquiryView>> Handle(ReplyToStayInquiry request, CancellationToken token)
    {
        if (currentUser.UserId is not long actorId) return Forbidden<StayInquiryView>();
        if (request.Reply?.Trim() is not { Length: > 0 and <= 1000 } reply)
            return Invalid<StayInquiryView>("Vui lòng nhập phản hồi tối đa 1.000 ký tự.");
        return await db.ExecuteInTransactionAsync(async ct =>
        {
            db.ClearTrackedEntities();
            await requestLock.AcquireBookingAsync(request.Id, ct);
            var inquiry = await db.StayInquiries.AsTracking().SingleOrDefaultAsync(item =>
                item.Id == request.Id && OwnedPoiIds(actorId).Contains(item.PoiId), ct);
            if (inquiry is null) return NotFound<StayInquiryView>();
            if (request.Declined)
            {
                if (inquiry.Status == StayInquiry.Declined)
                    return inquiry.Reply == reply
                        ? Result.Success(await FindView(inquiry.Id, ct))
                        : Conflict<StayInquiryView>("Yêu cầu đã được xử lý.");
                if (await db.ServiceOffers.AnyAsync(
                        item => item.StayInquiryId == inquiry.Id && item.Status == ServiceOffer.Accepted, ct))
                    return Conflict<StayInquiryView>("Khách đã chấp nhận báo giá nên không thể từ chối yêu cầu này.");

                var now = clock.UtcNow;
                var openOffer = await db.ServiceOffers.AsTracking().SingleOrDefaultAsync(
                    item => item.StayInquiryId == inquiry.Id && item.Status == ServiceOffer.Open, ct);
                if (openOffer is not null)
                {
                    if (openOffer.TryWithdraw(now))
                    {
                        AddAudit(actorId, OfferWithdrawnAction, openOffer, now, null);
                    }
                    else
                    {
                        openOffer.TryExpire(now);
                    }
                }

                inquiry.TryDecline(reply);
                AddNotice(inquiry.TravelerId, inquiry.Id, "StayInquiryResponded", "Phản hồi yêu cầu lưu trú",
                    "Cơ sở đã cập nhật yêu cầu của bạn.", now);
                await db.SaveChangesAsync(ct);
                return Result.Success(await FindView(inquiry.Id, ct));
            }
            if (!inquiry.TryReply(false, reply))
                return inquiry.Reply == reply && inquiry.Status == StayInquiry.Replied
                    ? Result.Success(await FindView(inquiry.Id, ct))
                    : Conflict<StayInquiryView>("Yêu cầu đã được xử lý.");
            AddNotice(inquiry.TravelerId, inquiry.Id, "StayInquiryResponded", "Phản hồi yêu cầu lưu trú",
                "Cơ sở đã cập nhật yêu cầu của bạn.", clock.UtcNow);
            await db.SaveChangesAsync(ct);
            return Result.Success(await FindView(inquiry.Id, ct));
        }, token);
    }

    public async Task<Result<StayInquiryView>> Handle(GetStayInquiry request, CancellationToken token)
    {
        if (currentUser.UserId is not long actorId || !await IsActiveActorAsync(actorId, token))
            return Forbidden<StayInquiryView>();
        var inquiries = db.StayInquiries.AsNoTracking().Where(item => item.Id == request.Id);
        inquiries = request.Provider ? inquiries.Where(item => OwnedPoiIds(actorId).Contains(item.PoiId))
            : inquiries.Where(item => item.TravelerId == actorId);
        var result = await Views(inquiries).SingleOrDefaultAsync(token);
        return result is null
            ? NotFound<StayInquiryView>()
            : Result.Success((await AttachOffersAsync([result], token))[0]);
    }

    private IQueryable<StayInquiryView> Views(IQueryable<StayInquiry> inquiries)
    {
        var publicPoiIds = PublicStayPois().Select(poi => poi.Id);
        return from inquiry in inquiries
               join poi in db.PointsOfInterest.AsNoTracking() on inquiry.PoiId equals poi.Id
               select new StayInquiryView(inquiry.Id, inquiry.PoiId, poi.Name, inquiry.ItineraryId, inquiry.Arrival, inquiry.Departure,
                   inquiry.Guests, inquiry.ContactName, inquiry.Contact, inquiry.Note, inquiry.Status, inquiry.Reply,
                   poi.Latitude >= -90m && poi.Latitude <= 90m && poi.Longitude >= -180m && poi.Longitude <= 180m
                       && (poi.Latitude != 0m || poi.Longitude != 0m) && publicPoiIds.Contains(poi.Id),
                   null,
                   poi.Address,
                   poi.Latitude >= -90m && poi.Latitude <= 90m && poi.Longitude >= -180m && poi.Longitude <= 180m
                       && (poi.Latitude != 0m || poi.Longitude != 0m) ? poi.Latitude : null,
                   poi.Latitude >= -90m && poi.Latitude <= 90m && poi.Longitude >= -180m && poi.Longitude <= 180m
                       && (poi.Latitude != 0m || poi.Longitude != 0m) ? poi.Longitude : null);
    }

    private async Task<StayInquiryView> FindView(long id, CancellationToken ct) =>
        (await AttachOffersAsync(
            [await Views(db.StayInquiries.AsNoTracking().Where(item => item.Id == id)).SingleAsync(ct)], ct))[0];

    private static bool IsValidContact(string contact) =>
        EmailContactPattern().IsMatch(contact) ||
        (PhoneContactPattern().IsMatch(contact) && contact.Count(char.IsAsciiDigit) is >= 7 and <= 15);

    [GeneratedRegex(@"\A[^\s@]+@[^\s@]+\.[^\s@]+\z")]
    private static partial Regex EmailContactPattern();

    [GeneratedRegex(@"\A\+?[0-9() .-]+\z")]
    private static partial Regex PhoneContactPattern();

    private void AddNotice(long userId, long id, string type, string title, string body, DateTimeOffset now) =>
        db.Notifications.Add(new Notification
        {
            UserId = userId,
            Channel = NotificationChannel.InApp,
            Type = type,
            RelatedEntityType = InquiryEntity,
            RelatedEntityId = id,
            Title = title,
            Body = body,
            CreatedAtUtc = now
        });

    private static Result<T> Invalid<T>(string text) => Result.Failure<T>("Stay.InvalidInput", text);

    /// <summary>The rounded origin and the bounding box that pre-filters candidates by index-friendly ranges.</summary>
    private sealed record NearbyWindow(decimal Latitude, decimal Longitude, decimal RadiusKm, decimal KmPerLongitudeDegree,
        decimal MinLatitude, decimal MaxLatitude, decimal MinLongitude, decimal MaxLongitude, bool FilterLongitude)
    {
        // Near the poles a degree of longitude shrinks to nothing; skip that range there instead of dividing by ~0.
        private const decimal MinKmPerLongitudeDegree = 0.001m;

        public static NearbyWindow? From(StayNearbyOrigin origin)
        {
            if (origin.Latitude is not (>= -90m and <= 90m) || origin.Longitude is not (>= -180m and <= 180m))
                return null;
            var radiusKm = origin.RadiusKm ?? StayNearbyOrigin.DefaultRadiusKm;
            if (radiusKm is <= 0m or > StayNearbyOrigin.MaxRadiusKm) return null;

            var latitude = decimal.Round(origin.Latitude.Value, StayNearbyOrigin.CoordinateDecimals, MidpointRounding.AwayFromZero);
            var longitude = decimal.Round(origin.Longitude.Value, StayNearbyOrigin.CoordinateDecimals, MidpointRounding.AwayFromZero);
            var latitudeDelta = radiusKm / GeoDistance.LatitudeKilometersPerDegree;
            var kmPerLongitudeDegree = GeoDistance.LongitudeKilometersPerDegree(latitude);
            var filterLongitude = kmPerLongitudeDegree >= MinKmPerLongitudeDegree;
            // A box crossing ±180 simply misses the far side; stays near the antimeridian are out of scope.
            var longitudeDelta = filterLongitude ? radiusKm / kmPerLongitudeDegree : 0m;
            return new NearbyWindow(latitude, longitude, radiusKm, kmPerLongitudeDegree,
                latitude - latitudeDelta, latitude + latitudeDelta,
                longitude - longitudeDelta, longitude + longitudeDelta, filterLongitude);
        }
    }
    private static Result<T> Conflict<T>(string text) => Result.Failure<T>("Stay.Conflict", text);
    private static Result<T> Forbidden<T>() => Result.Failure<T>("Stay.Forbidden", "Tài khoản không có quyền thực hiện thao tác.");
    private static Result<T> NotFound<T>() => Result.Failure<T>("Stay.NotFound", "Không tìm thấy dữ liệu.");
}