using System.Globalization;
using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.CommercialServices.Stays;

/// <summary>
/// TM-231 plan E2/E3 (spec SB-12, SB-13, §12.5): offers answering a hotel inquiry. They share the inquiry's ownership
/// rules and its lock (<c>AcquireBookingAsync(inquiryId)</c>), which serializes create, withdraw, accept and expiry.
/// </summary>
public sealed partial class StayInquiryHandler
    : IRequestHandler<CreateServiceOffer, Result<ServiceOfferView>>,
      IRequestHandler<WithdrawServiceOffer, Result<ServiceOfferView>>,
      IRequestHandler<AcceptServiceOffer, Result<CommercialServiceSubmission>>
{
    public const string OfferCreatedAction = "ServiceOfferCreated";
    public const string OfferWithdrawnAction = "ServiceOfferWithdrawn";
    public const string OfferAcceptedAction = "ServiceOfferAccepted";
    private const string OfferEntity = "ServiceOffer";

    public async Task<Result<ServiceOfferView>> Handle(CreateServiceOffer request, CancellationToken token)
    {
        if (currentUser.UserId is not long actorId || currentUser.Role != nameof(UserRole.ServiceProvider))
            return Forbidden<ServiceOfferView>();
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (request.InquiryId <= 0 || request.ServiceId <= 0 || request.Quantity <= 0 || request.TotalPrice <= 0
            || request.TotalPrice > ServiceBooking.MaximumAmount || decimal.Truncate(request.TotalPrice) != request.TotalPrice
            || note?.Length > ServiceOffer.NoteMaxLength)
            return Invalid<ServiceOfferView>("Nhập giá nguyên (VND), số phòng và ghi chú tối đa 1.000 ký tự.");

        try
        {
            return await db.ExecuteInTransactionAsync(async ct =>
            {
                db.ClearTrackedEntities();
                await requestLock.AcquireBookingAsync(request.InquiryId, ct);
                if (!await IsActiveRoleAsync(actorId, UserRole.ServiceProvider, ct)) return Forbidden<ServiceOfferView>();
                var inquiry = await db.StayInquiries.AsTracking().SingleOrDefaultAsync(item =>
                    item.Id == request.InquiryId && OwnedPoiIds(actorId).Contains(item.PoiId), ct);
                if (inquiry is null) return NotFound<ServiceOfferView>();
                if (inquiry.Status == StayInquiry.Declined)
                    return Conflict<ServiceOfferView>("Yêu cầu đã bị từ chối nên không thể gửi báo giá.");
                if (await db.ServiceOffers.AnyAsync(
                        item => item.StayInquiryId == inquiry.Id && item.Status == ServiceOffer.Accepted, ct))
                    return Conflict<ServiceOfferView>("Khách đã chấp nhận báo giá nên không thể gửi báo giá mới.");

                var service = await db.CommercialServices.AsNoTracking().SingleOrDefaultAsync(item => item.Id == request.ServiceId, ct);
                if (service is null || service.ServiceCategory != CommercialService.CategoryHotel
                    || service.PoiId != inquiry.PoiId || service.AvailabilityStatus != CommercialService.AvailabilityAvailable)
                    return Result.Failure<ServiceOfferView>(CommercialServiceErrorCodes.OfferServiceMismatch,
                        "Dịch vụ phải là phòng đang mở bán của đúng cơ sở trong yêu cầu.");
                if (service.Capacity is int rooms && request.Quantity > rooms)
                    return Invalid<ServiceOfferView>("Số phòng vượt quá số phòng dịch vụ cung cấp.");

                var now = clock.UtcNow;
                var start = ServiceBooking.VietnamDateAt(inquiry.Arrival, ServiceBooking.HotelCheckInTime);
                if (start <= now) return Conflict<ServiceOfferView>("Ngày nhận phòng của yêu cầu đã qua.");
                var end = ServiceBooking.VietnamDateAt(inquiry.Departure, ServiceBooking.HotelCheckOutTime);

                // B2/B4: the online policy needs a Ready channel, and the amount due online must be payable.
                if (ServiceBooking.IsBelowOnlineMinimum(ServiceBooking.AmountDueOnlineFor(
                        service.PaymentPolicy, service.DepositPercent, request.TotalPrice)))
                    return Result.Failure<ServiceOfferView>(CommercialServiceErrorCodes.AmountTooSmall,
                        $"Số tiền thanh toán trực tuyến tối thiểu là {ServiceBooking.MinimumOnlineAmountVnd:0} VND.");
                if (service.RequiresOnlinePayment && !await CommercialServiceBookingHandler.HasReadyChannelAsync(db, service, ct))
                    return Result.Failure<ServiceOfferView>(CommercialServiceErrorCodes.ChannelNotReady,
                        "Hãy kết nối kênh thanh toán trước khi gửi báo giá thanh toán trực tuyến.");

                // E2: a new offer replaces the open one. Saved first so the one-open-offer index is free for the insert.
                var previous = await db.ServiceOffers.SingleOrDefaultAsync(
                    item => item.StayInquiryId == inquiry.Id && item.Status == ServiceOffer.Open, ct);
                if (previous is not null)
                {
                    if (!previous.TryWithdraw(now)) previous.TryExpire(now);
                    await db.SaveChangesAsync(ct);
                }

                var offer = ServiceOffer.Create(inquiry.Id, service.Id, actorId, start, end, request.Quantity,
                    request.TotalPrice, note, now);
                db.ServiceOffers.Add(offer);
                inquiry.TryMarkOffered();
                AddNotice(inquiry.TravelerId, inquiry.Id, "StayOfferSent", "Báo giá lưu trú mới",
                    $"Cơ sở đã gửi báo giá {Vnd(offer.TotalPrice)} VND cho yêu cầu của bạn. Báo giá có hiệu lực 24 giờ.", now);
                await db.SaveChangesAsync(ct);
                AddAudit(actorId, OfferCreatedAction, offer, now, previous?.Id);
                await db.SaveChangesAsync(ct);
                return Result.Success(ServiceOfferView.From(offer, service, now));
            }, token);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ClearTrackedEntities();
            return Conflict<ServiceOfferView>("Yêu cầu đã thay đổi. Vui lòng tải lại.");
        }
    }

    public async Task<Result<ServiceOfferView>> Handle(WithdrawServiceOffer request, CancellationToken token)
    {
        if (currentUser.UserId is not long actorId || currentUser.Role != nameof(UserRole.ServiceProvider))
            return Forbidden<ServiceOfferView>();
        if (request.OfferId <= 0) return Invalid<ServiceOfferView>("Mã báo giá không hợp lệ.");

        var inquiryId = await db.ServiceOffers.AsNoTracking()
            .Where(item => item.Id == request.OfferId
                && db.StayInquiries.Any(inquiry => inquiry.Id == item.StayInquiryId && OwnedPoiIds(actorId).Contains(inquiry.PoiId)))
            .Select(item => (long?)item.StayInquiryId).SingleOrDefaultAsync(token);
        if (inquiryId is not long lockId) return NotFound<ServiceOfferView>();

        try
        {
            return await db.ExecuteInTransactionAsync(async ct =>
            {
                db.ClearTrackedEntities();
                await requestLock.AcquireBookingAsync(lockId, ct);
                if (!await IsActiveRoleAsync(actorId, UserRole.ServiceProvider, ct)) return Forbidden<ServiceOfferView>();
                var offer = await db.ServiceOffers.AsTracking().SingleOrDefaultAsync(item => item.Id == request.OfferId, ct);
                if (offer is null) return NotFound<ServiceOfferView>();
                var service = await db.CommercialServices.AsNoTracking().SingleAsync(item => item.Id == offer.ServiceId, ct);

                var now = clock.UtcNow;
                if (offer.TryWithdraw(now))
                {
                    var inquiry = await db.StayInquiries.AsNoTracking().SingleAsync(item => item.Id == offer.StayInquiryId, ct);
                    AddNotice(inquiry.TravelerId, inquiry.Id, "StayOfferWithdrawn", "Báo giá đã được rút",
                        "Cơ sở đã rút báo giá cho yêu cầu của bạn. Bạn có thể liên hệ lại để nhận báo giá mới.", now);
                    AddAudit(actorId, OfferWithdrawnAction, offer, now, null);
                    await db.SaveChangesAsync(ct);
                    return Result.Success(ServiceOfferView.From(offer, service, now));
                }
                if (offer.Status == ServiceOffer.Withdrawn) return Result.Success(ServiceOfferView.From(offer, service, now));
                if (offer.TryExpire(now)) await db.SaveChangesAsync(ct);
                return OfferClosed<ServiceOfferView>(offer);
            }, token);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ClearTrackedEntities();
            return Conflict<ServiceOfferView>("Báo giá đã thay đổi. Vui lòng tải lại.");
        }
    }

    public async Task<Result<CommercialServiceSubmission>> Handle(AcceptServiceOffer request, CancellationToken token)
    {
        if (currentUser.UserId is not long travelerId || currentUser.Role != nameof(UserRole.Traveler))
            return Forbidden<CommercialServiceSubmission>();
        if (request.OfferId <= 0) return Invalid<CommercialServiceSubmission>("Mã báo giá không hợp lệ.");

        var inquiryId = await db.ServiceOffers.AsNoTracking()
            .Where(item => item.Id == request.OfferId
                && db.StayInquiries.Any(inquiry => inquiry.Id == item.StayInquiryId && inquiry.TravelerId == travelerId))
            .Select(item => (long?)item.StayInquiryId).SingleOrDefaultAsync(token);
        if (inquiryId is not long lockId) return NotFound<CommercialServiceSubmission>();

        try
        {
            return await db.ExecuteInTransactionAsync(async ct =>
            {
                db.ClearTrackedEntities();
                await requestLock.AcquireBookingAsync(lockId, ct);
                if (!await IsActiveRoleAsync(travelerId, UserRole.Traveler, ct)) return Forbidden<CommercialServiceSubmission>();
                var offer = await db.ServiceOffers.AsTracking().SingleOrDefaultAsync(item => item.Id == request.OfferId, ct);
                var inquiry = await db.StayInquiries.AsNoTracking().SingleOrDefaultAsync(
                    item => item.Id == lockId && item.TravelerId == travelerId, ct);
                if (offer is null || inquiry is null) return NotFound<CommercialServiceSubmission>();

                // SB-13: accepting is idempotent per offer; a repeat gets the booking it created.
                if (offer.Status == ServiceOffer.Accepted && offer.ServiceBookingId is long existingId)
                {
                    var existing = await db.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == existingId, ct);
                    return Result.Success(Receipt(existing));
                }

                var now = clock.UtcNow;
                if (offer.TryExpire(now))
                {
                    await db.SaveChangesAsync(ct);
                    return OfferClosed<CommercialServiceSubmission>(offer);
                }
                if (offer.Status != ServiceOffer.Open) return OfferClosed<CommercialServiceSubmission>(offer);

                var service = await db.CommercialServices.AsNoTracking().SingleOrDefaultAsync(item => item.Id == offer.ServiceId, ct);
                if (service is null || service.AvailabilityStatus != CommercialService.AvailabilityAvailable
                    || !await HotelOperators.AnyAsync(link => link.PointOfInterestId == service.PoiId, ct))
                    return Result.Failure<CommercialServiceSubmission>(CommercialServiceBookingHandler.ServiceUnavailable,
                        "Dịch vụ không còn mở để đặt.");

                var terms = LateFeePolicy.For(service);
                if (!terms.Matches(request.ExpectedTerms, hotel: true))
                    return Conflict<CommercialServiceSubmission>("Điều kiện bảo đảm hoặc trả trễ đã thay đổi. Vui lòng kiểm tra lại báo giá.");
                if (!terms.Fits(offer.Quantity, offer.TotalPrice))
                    return Invalid<CommercialServiceSubmission>("Tổng tiền và bảo đảm vượt giới hạn.");
                // E3: an offer that cannot be turned into a booking in time is closed for good.
                var needsPayment = ServiceBooking.AmountDueOnlineFor(service.PaymentPolicy, service.DepositPercent, offer.TotalPrice) > 0;
                if (offer.StartAtUtc <= now || (needsPayment && !ServiceBooking.PaymentWindowAvailable(offer.StartAtUtc, now)))
                {
                    offer.TryExpireNow();
                    await db.SaveChangesAsync(ct);
                    return OfferClosed<CommercialServiceSubmission>(offer);
                }
                if (ServiceBooking.IsBelowOnlineMinimum(ServiceBooking.AmountDueOnlineFor(
                        service.PaymentPolicy, service.DepositPercent, offer.TotalPrice)))
                    return Result.Failure<CommercialServiceSubmission>(CommercialServiceErrorCodes.AmountTooSmall,
                        $"Số tiền thanh toán trực tuyến tối thiểu là {ServiceBooking.MinimumOnlineAmountVnd:0} VND.");
                if (service.RequiresOnlinePayment && !await CommercialServiceBookingHandler.HasReadyChannelAsync(db, service, ct))
                    return Result.Failure<CommercialServiceSubmission>(CommercialServiceErrorCodes.ChannelNotReady,
                        "Cơ sở chưa sẵn sàng nhận thanh toán trực tuyến. Vui lòng liên hệ cơ sở.");

                // H06/H07: an accepted offer must still fit every night of the stay for its room count.
                if (await ServiceCapacity.CheckStayAsync(db, requestLock, service,
                        offer.StartAtUtc, offer.EndAtUtc, offer.Quantity, ct) != ServiceCapacityResult.Fits)
                    return Result.Failure<CommercialServiceSubmission>(CommercialServiceBookingHandler.QuantityUnavailable,
                        "Cơ sở không còn đủ phòng cho toàn bộ thời gian lưu trú. Vui lòng liên hệ cơ sở.");

                var (phone, email) = SplitContact(inquiry.Contact);
                var booking = ServiceBooking.CreateFromOffer(offer, travelerId, inquiry.ItineraryId, service.Name,
                    inquiry.Note, inquiry.ContactName, phone, email, service.PaymentPolicy, service.DepositPercent, now);
                booking.PlanUse(service, inquiry.Guests, await ServiceTermsCapture.CaptureAsync(db, service,
                    booking.PaymentPolicy, now, ct, priceFromOffer: true));
                db.ServiceBookings.Add(booking);
                await db.SaveChangesAsync(ct);

                offer.TryAccept(booking.Id, now);
                ProviderRequestEvents.Record(db, booking, travelerId, ServiceBooking.PendingConfirmation, now);
                AddNotice(offer.ProviderUserId, inquiry.Id, "StayOfferAccepted", "Khách đã chấp nhận báo giá",
                    booking.Status == ServiceBooking.AwaitingPayment
                        ? $"Khách đã chấp nhận báo giá. Đặt dịch vụ SR-{booking.Id} đang chờ khách thanh toán."
                        : $"Khách đã chấp nhận báo giá. Đặt dịch vụ SR-{booking.Id} đã được xác nhận.", now);
                AddAudit(travelerId, OfferAcceptedAction, offer, now, null);
                await db.SaveChangesAsync(ct);
                return Result.Success(Receipt(booking));
            }, token);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ClearTrackedEntities();
            return Conflict<CommercialServiceSubmission>("Báo giá đã thay đổi. Vui lòng tải lại.");
        }
    }

    /// <summary>The latest offer of each inquiry, attached to the views the traveler and the provider read (E4).</summary>
    private async Task<List<StayInquiryView>> AttachOffersAsync(List<StayInquiryView> views, CancellationToken token)
    {
        if (views.Count == 0) return views;
        var inquiryIds = views.Select(view => view.Id).ToList();
        var offers = await db.ServiceOffers.AsNoTracking().Where(item => inquiryIds.Contains(item.StayInquiryId))
            .OrderByDescending(item => item.Id).ToListAsync(token);
        if (offers.Count == 0) return views;

        var latest = offers.GroupBy(item => item.StayInquiryId).ToDictionary(group => group.Key, group => group.First());
        var serviceIds = latest.Values.Select(item => item.ServiceId).Distinct().ToList();
        var services = await db.CommercialServices.AsNoTracking().Where(item => serviceIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, token);
        var now = clock.UtcNow;
        return views.Select(view => latest.TryGetValue(view.Id, out var offer)
            ? view with { Offer = ServiceOfferView.From(offer, services[offer.ServiceId], now) }
            : view).ToList();
    }

    private Task<bool> IsActiveRoleAsync(long userId, UserRole role, CancellationToken token) =>
        db.Users.AnyAsync(user => user.Id == userId && user.Role == role && user.Status == AccountStatus.Active
            && !user.MustChangePassword, token);

    private void AddAudit(long actorId, string action, ServiceOffer offer, DateTimeOffset now, long? replacedOfferId) =>
        db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(actorId, action, OfferEntity, offer.Id, now, AuditOutcome.Success,
            afterData: JsonSerializer.Serialize(new
            {
                offer.Status,
                offer.StayInquiryId,
                offer.ServiceId,
                offer.TotalPrice,
                offer.Quantity,
                offer.ServiceBookingId,
                ReplacedOfferId = replacedOfferId,
            })));

    private static CommercialServiceSubmission Receipt(ServiceBooking booking) =>
        new(booking.Id, $"SR-{booking.Id}", booking.Status, booking.TotalPrice, booking.RefundAmount + 0.00m, booking.RefundStatus);

    private static Result<T> OfferClosed<T>(ServiceOffer offer) =>
        offer.Status == ServiceOffer.Expired
            ? Result.Failure<T>(CommercialServiceErrorCodes.OfferExpired, "Báo giá đã hết hạn.")
            : Result.Failure<T>(CommercialServiceErrorCodes.OfferNotOpen, "Báo giá không còn hiệu lực.");

    /// <summary>E4: an email contact goes to the booking's email, anything else to its phone (digits and a leading +).</summary>
    internal static (string? Phone, string? Email) SplitContact(string contact)
    {
        var text = contact.Trim();
        if (text.Contains('@')) return (null, text.ToLowerInvariant());
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        return (text.StartsWith('+') ? "+" + digits : digits, null);
    }

    private static string Vnd(decimal amount) =>
        amount.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '.');
}