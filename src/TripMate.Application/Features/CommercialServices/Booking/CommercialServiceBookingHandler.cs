using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.CommercialServices.Explore;
using TripMate.Application.Features.CommercialServices.Nearby;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.CommercialServices.Booking;

public sealed record CommercialServiceOption(
    long Id,
    string Name,
    string Category,
    decimal PriceAmount,
    string PriceUnit,
    string? Description = null,
    int? Capacity = null,
    bool PriceIncludesTax = false,
    decimal? RefundableDepositAmount = null,
    string? FulfilmentLocationLabel = null,
    string? PickupOrArrivalInstructions = null,
    string? CancellationPolicySummary = null,
    IReadOnlyDictionary<string, object?>? Attributes = null,
    // TM-231 N6: how an accepted request is paid, and ContactOnly when it could not be paid right now.
    string PaymentPolicy = CommercialService.PaymentPolicyPayAtVenue,
    string BookingMode = NearbyCommercialServiceDto.BookingModeRequest);
public sealed record CommercialServiceSlot(DateTimeOffset StartsAt, int Quantity, int RemainingQuantity);
public sealed record CommercialServiceSubmission(long Id, string RequestCode, string Status, decimal EstimatedAmount,
    // TM-231 §12.4 D2: a cancellation reports what the provider owes back and where that refund stands.
    decimal RefundAmount = 0, string RefundStatus = ServiceBooking.RefundStatusNone);
public sealed record TravelerServiceBooking(
    long Id,
    string RequestCode,
    string ServiceName,
    string Status,
    DateTimeOffset StartsAt,
    int Quantity,
    decimal EstimatedAmount,
    string ServiceCategory = "",
    long? PoiId = null,
    string? ProviderName = null,
    long? ItineraryId = null,
    DateTimeOffset? EndsAt = null,
    string? RejectionReason = null,
    DateTimeOffset? ResponseDeadlineUtc = null,
    decimal? ActualAmount = null,
    string PriceUnit = "",
    string? FulfilmentLocationLabel = null,
    // TM-231 plan C6 (spec §7, C15): payment state; AwaitingPayment stays until a verified payment.
    string PaymentPolicy = CommercialService.PaymentPolicyPayAtVenue,
    int? DepositPercent = null,
    decimal AmountDueOnline = 0,
    decimal AmountPaid = 0,
    string PaymentStatus = ServiceBooking.PaymentStatusUnpaid,
    DateTimeOffset? PaymentDeadline = null,
    string RefundStatus = ServiceBooking.RefundStatusNone,
    decimal RefundAmount = 0,
    // TM-231 §12.4: the server decides whether cancelling is possible now and what it would refund (D1/D2).
    bool CanCancel = false,
    decimal CancelRefundAmount = 0,
    string? CancelledBy = null,
    string? CancellationReason = null,
    string? RefundReference = null,
    decimal RefundSettled = 0, decimal RefundReported = 0,
    DateTimeOffset? RefundDisputedAt = null, string? RefundVersion = null,
    // TM-253: what the traveler needs once the provider accepts (confirmation slip). The provider contact is only
    // filled while the booking is accepted, paid or refundable; public service terms and the traveler's own data always.
    string? ProviderContactPhone = null,
    string? ProviderContactEmail = null,
    string? PickupOrArrivalInstructions = null,
    string? CancellationPolicySummary = null,
    decimal? RefundableDepositAmount = null,
    string? LocationAddress = null,
    decimal? LocationLatitude = null,
    decimal? LocationLongitude = null,
    string? ContactName = null,
    string? ContactPhone = null,
    string? ContactEmail = null,
    string? SpecialRequest = null, bool HasServiceUse = false,
    // A rejection may come with another start the provider can serve; open until SuggestionValidUntilUtc.
    DateTimeOffset? SuggestedStartAtUtc = null, DateTimeOffset? SuggestionValidUntilUtc = null,
    decimal? SuggestedAmount = null, decimal? StaySecurity = null, int? Guests = null, LateFeePolicy? LatePolicy = null,
    // TM-253 (D3): when the booking's terms were frozen (null before this release: the slip then reads the live
    // service) and which platform cancellation table applies (ServiceTerms.RuleTiered / RuleFreeBeforeStart).
    DateTimeOffset? TermsSavedAtUtc = null, string? CancellationRule = null);

/// <summary>
/// The traveler answers a provider's suggested time. Accepting makes a new booking at the suggested start with the same
/// party, duration, contact and notes, at the current price, already accepted by the provider who suggested it
/// (Confirmed, or AwaitingPayment for a prepaid service). Declining closes the suggestion and tells the provider.
/// </summary>
public sealed record AnswerServiceSuggestion(long BookingId, bool Accept, Guid Key, decimal? ExpectedAmount = null)
    : IRequest<Result<CommercialServiceSubmission>>;
public sealed record SubmitServiceBookingBody(
    long ServiceId,
    DateTimeOffset StartsAt,
    int Quantity,
    string? ContactName,
    string? ContactPhone,
    string? ContactEmail,
    string? SpecialRequest = null,
    long? ItineraryId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? EndsAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExpectedTerms = null,
    // TM-253 (D3): the unit price and unit the traveler saw; omitted by older clients (kept out of the idempotency hash).
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ExpectedPriceAmount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExpectedPriceUnit = null);

public sealed record ListBookableServiceOptions(bool ForProvider, long? PoiId = null)
    : IRequest<Result<IReadOnlyList<CommercialServiceOption>>>;
public sealed record ListCommercialServiceSlots(long ServiceId, bool ForProvider, DateTimeOffset? From, DateTimeOffset? To)
    : IRequest<Result<IReadOnlyList<CommercialServiceSlot>>>;
public sealed record PublishCommercialServiceSlot(long ServiceId, DateTimeOffset StartsAt, int Quantity)
    : IRequest<Result<CommercialServiceSlot>>;
public sealed record SubmitCommercialServiceBooking(SubmitServiceBookingBody Body, Guid Key)
    : IRequest<Result<CommercialServiceSubmission>>;
public sealed record ListTravelerServiceBookings(
    long? BeforeId,
    string? Category = null,
    string? Status = null,
    long? ItineraryId = null)
    : IRequest<Result<IReadOnlyList<TravelerServiceBooking>>>;
public sealed record GetTravelerServiceBooking(long BookingId) : IRequest<Result<TravelerServiceBooking>>;
public sealed record CancelTravelerServiceBooking(long BookingId, decimal? ExpectedRefund = null)
    : IRequest<Result<CommercialServiceSubmission>>;

public sealed class CommercialServiceBookingHandler(IApplicationDbContext db, ICurrentUserService current,
    IDateTimeProvider clock, IServiceProviderRequestLock requestLock)
    : IRequestHandler<ListBookableServiceOptions, Result<IReadOnlyList<CommercialServiceOption>>>,
      IRequestHandler<ListCommercialServiceSlots, Result<IReadOnlyList<CommercialServiceSlot>>>,
      IRequestHandler<PublishCommercialServiceSlot, Result<CommercialServiceSlot>>,
      IRequestHandler<SubmitCommercialServiceBooking, Result<CommercialServiceSubmission>>,
      IRequestHandler<ListTravelerServiceBookings, Result<IReadOnlyList<TravelerServiceBooking>>>,
      IRequestHandler<GetTravelerServiceBooking, Result<TravelerServiceBooking>>,
      IRequestHandler<CancelTravelerServiceBooking, Result<CommercialServiceSubmission>>,
      IRequestHandler<AnswerServiceSuggestion, Result<CommercialServiceSubmission>>
{
    public const string SlotUnavailable = "MSG70";
    public const string QuantityUnavailable = "MSG71";
    public const string ServiceUnavailable = "MSG75";
    public const string PastDate = "MSG76";
    public async Task<Result<IReadOnlyList<CommercialServiceOption>>> Handle(ListBookableServiceOptions request, CancellationToken token)
    {
        var actor = request.ForProvider ? await ProviderRequestAccess.ActorAsync(db, current, token) : null;
        if (request.ForProvider && actor is null) return Forbidden<IReadOnlyList<CommercialServiceOption>>();

        var services = Services(actor).Where(service => service.ServiceCategory != CommercialService.CategoryHotel);
        if (request.PoiId.HasValue) services = services.Where(service => service.PoiId == request.PoiId);
        var rawOptions = await services.OrderBy(service => service.Name).ThenBy(service => service.Id)
            .Select(service => new
            {
                service.Id,
                service.Name,
                service.ServiceCategory,
                service.PriceAmount,
                service.PriceUnit,
                service.Description,
                service.Capacity,
                service.PriceIncludesTax,
                service.RefundableDepositAmount,
                service.FulfilmentLocationLabel,
                service.PickupOrArrivalInstructions,
                service.CancellationPolicySummary,
                service.AttributesJson,
                service.PaymentPolicy,
                // TM-231 P2/N6: the money goes to the POI-linked provider, or to the direct provider without a POI.
                ChannelReady = db.OperatorPaymentChannels.Any(channel =>
                    channel.Status == OperatorPaymentChannel.StatusReady
                    && (service.PoiId != null
                        ? db.ProviderPoiLinks.Any(link => link.PointOfInterestId == service.PoiId
                            && link.Provider.UserId == channel.TourOperatorUserId)
                        : service.Provider.UserId == channel.TourOperatorUserId)),
            }).ToListAsync(token);
        var options = rawOptions.Select(service => new CommercialServiceOption(
            service.Id,
            service.Name,
            service.ServiceCategory,
            service.PriceAmount,
            service.PriceUnit,
            service.Description,
            service.Capacity,
            service.PriceIncludesTax,
            service.RefundableDepositAmount,
            service.FulfilmentLocationLabel,
            service.PickupOrArrivalInstructions,
            service.CancellationPolicySummary,
            CommercialServiceAttributeSanitizer.Sanitize(service.ServiceCategory, service.AttributesJson),
            service.PaymentPolicy,
            NearbyCommercialServiceDto.BookingModeFor(service.PaymentPolicy, service.ChannelReady)))
            .ToList();
        return Result.Success<IReadOnlyList<CommercialServiceOption>>(options);
    }

    public async Task<Result<IReadOnlyList<CommercialServiceSlot>>> Handle(ListCommercialServiceSlots request, CancellationToken token)
    {
        var actor = request.ForProvider ? await ProviderRequestAccess.ActorAsync(db, current, token) : null;
        if (request.ForProvider && actor is null) return Forbidden<IReadOnlyList<CommercialServiceSlot>>();
        if (!await Services(actor).AnyAsync(
                service => service.Id == request.ServiceId && service.ServiceCategory != CommercialService.CategoryHotel,
                token))
            return NotFound<IReadOnlyList<CommercialServiceSlot>>();

        var from = request.From?.ToUniversalTime() ?? clock.UtcNow;
        if (from < DateTimeOffset.MinValue.AddDays(1) || from > DateTimeOffset.MaxValue.AddDays(-30))
            return Invalid<IReadOnlyList<CommercialServiceSlot>>("Choose a valid availability date range.");
        var to = request.To?.ToUniversalTime() ?? from.AddDays(30);
        if (to <= from || to - from > TimeSpan.FromDays(90) || to > DateTimeOffset.MaxValue - ServiceBooking.RestaurantDefaultDuration)
            return Invalid<IReadOnlyList<CommercialServiceSlot>>("Choose a valid availability date range.");

        // G11: the calendar uses the same rule as submit and accept (ServiceCapacity): a slot's remaining units are the
        // smallest free capacity over the time a booking starting there would hold (2 hours for a restaurant table).
        var service = await db.CommercialServices.AsNoTracking().SingleAsync(item => item.Id == request.ServiceId, token);
        var horizon = ServiceBooking.OccupiedUntil(to, null, service.ServiceCategory);
        var all = await ServiceCapacity.SlotsAsync(db, service.Id, from, horizon, token);
        var held = await ServiceCapacity.HeldAsync(db, service, from, horizon, null, token);
        if (service.ServiceCategory == CommercialService.CategoryVehicle)
            await VehicleAvailability.ApplyPickupLimitsAsync(db, service.Id, held, all, from, token);
        var slots = all.Where(slot => slot.At >= from && slot.At < to && (request.ForProvider || slot.Quantity > 0))
            .OrderBy(slot => slot.At)
            .Select(slot => new CommercialServiceSlot(slot.At, slot.Quantity, Math.Max(0, ServiceCapacity.Remaining(all, held,
                slot.At, ServiceBooking.OccupiedUntil(slot.At, null, service.ServiceCategory)))))
            .ToList();
        return Result.Success<IReadOnlyList<CommercialServiceSlot>>(slots);
    }

    public async Task<Result<CommercialServiceSlot>> Handle(PublishCommercialServiceSlot request, CancellationToken token)
    {
        var startsAt = request.StartsAt.ToUniversalTime();
        if (startsAt <= clock.UtcNow || startsAt > DateTimeOffset.MaxValue.AddDays(-5) || request.Quantity < 0)
            return Invalid<CommercialServiceSlot>("Choose a future time and a nonnegative quantity.");

        return await db.ExecuteInTransactionAsync(async ct =>
        {
            db.ClearTrackedEntities();
            await requestLock.AcquireAvailabilityAsync(request.ServiceId, ServiceCapacity.ServiceWideLockInstant, ct);
            await requestLock.AcquireAvailabilityAsync(request.ServiceId, startsAt, ct);
            var actor = await ProviderRequestAccess.ActorAsync(db, current, ct);
            if (actor is null) return Forbidden<CommercialServiceSlot>();
            var service = await db.ExecuteWithSerializableReadsAsync(
                readToken => Services(actor).SingleOrDefaultAsync(
                    item => item.Id == request.ServiceId && item.ServiceCategory != CommercialService.CategoryHotel,
                    readToken),
                ct);
            if (service is null) return NotFound<CommercialServiceSlot>();
            if (service.Capacity is int capacity && request.Quantity > capacity)
                return Invalid<CommercialServiceSlot>("The published quantity exceeds the service capacity.");
            var held = await ServiceCapacity.HeldAsync(db, service, startsAt, startsAt.AddTicks(1), null, ct);
            var confirmed = held.Sum(h => h.Quantity);
            if (request.Quantity < confirmed) return Conflict<CommercialServiceSlot>("This time already has confirmed requests.");

            var slot = await db.ServiceAvailability.SingleOrDefaultAsync(
                item => item.ServiceId == service.Id && item.StartsAtUtc == startsAt, ct);
            if (service.ServiceCategory == CommercialService.CategoryVehicle && confirmed > 0
                && (slot is null || request.Quantity < slot.Quantity)
                && await VehicleAvailability.ExceedsPublishedLimitAsync(db, service, startsAt, request.Quantity, ct))
                return Conflict<CommercialServiceSlot>("Existing rentals exceed the new quantity during this slot.");
            if (slot is null) db.ServiceAvailability.Add(new ServiceAvailability(service.Id, startsAt, request.Quantity));
            else slot.SetQuantity(request.Quantity);
            await db.SaveChangesAsync(ct);
            return Result.Success(new CommercialServiceSlot(startsAt, request.Quantity, request.Quantity - confirmed));
        }, token);
    }

    public async Task<Result<CommercialServiceSubmission>> Handle(SubmitCommercialServiceBooking request, CancellationToken token)
    {
        if (current.UserId is not long travelerId || current.Role != nameof(UserRole.Traveler))
            return Forbidden<CommercialServiceSubmission>();
        var body = request.Body with
        {
            StartsAt = request.Body.StartsAt.ToUniversalTime(),
            EndsAt = request.Body.EndsAt?.ToUniversalTime(),
            ContactName = request.Body.ContactName?.Trim(),
            ContactPhone = request.Body.ContactPhone?.Trim(),
            ContactEmail = request.Body.ContactEmail?.Trim().ToLowerInvariant(),
            SpecialRequest = string.IsNullOrWhiteSpace(request.Body.SpecialRequest) ? null : request.Body.SpecialRequest.Trim(),
        };
        if (request.Key == Guid.Empty || body.ServiceId <= 0 || body.Quantity <= 0 || body.ItineraryId <= 0
            || string.IsNullOrWhiteSpace(body.ContactName) || body.ContactName.Length > 150
            || string.IsNullOrWhiteSpace(body.ContactPhone) || body.ContactPhone.Length > 20
            || string.IsNullOrWhiteSpace(body.ContactEmail) || body.ContactEmail.Length > 256 || !new EmailAddressAttribute().IsValid(body.ContactEmail)
            || body.SpecialRequest?.Length > ServiceBooking.SpecialRequestMaxLength)
            return Invalid<CommercialServiceSubmission>("Enter the required booking and contact details.");
        if (body.EndsAt is DateTimeOffset endsAt && endsAt <= body.StartsAt)
            return Invalid<CommercialServiceSubmission>("Return or end time must be after the start time.");

        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body)));
        return await db.ExecuteInTransactionAsync(async ct =>
        {
            db.ClearTrackedEntities();
            await requestLock.AcquireOperationAsync(travelerId, request.Key, ct);
            if (!await db.Users.AnyAsync(user => user.Id == travelerId && user.Role == UserRole.Traveler
                && user.Status == AccountStatus.Active && !user.MustChangePassword, ct))
                return Forbidden<CommercialServiceSubmission>();
            var previous = await db.ServiceBookings.AsNoTracking().SingleOrDefaultAsync(
                item => item.TravelerUserId == travelerId && item.SubmitKey == request.Key, ct);
            if (previous is not null)
                return previous.SubmitHash == hash ? Result.Success(Submitted(previous))
                    : Conflict<CommercialServiceSubmission>("The idempotency key was used for a different request.");

            if (!IsValidPhone(body.ContactPhone))
                return Invalid<CommercialServiceSubmission>("Enter a valid contact phone number.");

            var now = clock.UtcNow;
            // TM-231 SB-02: a hotel stay is fixed to 14:00 check-in / 12:00 check-out on Vietnam dates, so the
            // lock, the duplicate check and the stored booking all use the normalized instants.
            var category = await db.CommercialServices.AsNoTracking().Where(item => item.Id == body.ServiceId)
                .Select(item => item.ServiceCategory).SingleOrDefaultAsync(ct);
            var isHotel = category == CommercialService.CategoryHotel;
            if (isHotel)
            {
                if (body.EndsAt is not DateTimeOffset checkOut)
                    return Invalid<CommercialServiceSubmission>("Choose the check-out date.");
                var nights = ServiceBooking.VietnamDate(checkOut).DayNumber - ServiceBooking.VietnamDate(body.StartsAt).DayNumber;
                if (nights is < 1 or > ServiceBooking.MaxHotelNights)
                    return Invalid<CommercialServiceSubmission>(
                        $"A stay must be between 1 and {ServiceBooking.MaxHotelNights} nights.");
                body = body with
                {
                    StartsAt = ServiceBooking.VietnamDateAt(body.StartsAt, ServiceBooking.HotelCheckInTime),
                    EndsAt = ServiceBooking.VietnamDateAt(checkOut, ServiceBooking.HotelCheckOutTime),
                };
            }

            if (body.StartsAt <= now)
                return Result.Failure<CommercialServiceSubmission>(PastDate, "Choose a future time.");
            // TM-253 (D4): the provider must be able to answer before start − 30 min, so a request needs an hour's notice.
            if (body.StartsAt - now < ServiceBooking.MinimumRequestLead)
                return Result.Failure<CommercialServiceSubmission>(CommercialServiceErrorCodes.TooSoon,
                    "Vui lòng đặt trước giờ sử dụng ít nhất 1 giờ để đối tác kịp xác nhận.");
            // Overlapping bookings can start at different slots, so capacity is serialised per service.
            await requestLock.AcquireAvailabilityAsync(body.ServiceId, ServiceCapacity.ServiceWideLockInstant, ct);
            var service = await db.ExecuteWithSerializableReadsAsync(
                readToken => Services(null).SingleOrDefaultAsync(item => item.Id == body.ServiceId, readToken), ct);
            if (service is null)
                return Result.Failure<CommercialServiceSubmission>(ServiceUnavailable, "The service is no longer open for booking.");
            // TM-253 (D3): the traveler commits to the price shown; a provider edit in between needs a reload.
            if ((body.ExpectedPriceAmount is decimal expectedPrice && expectedPrice != service.PriceAmount)
                || (body.ExpectedPriceUnit is string expectedUnit && expectedUnit != service.PriceUnit))
                return Result.Failure<CommercialServiceSubmission>(CommercialServiceErrorCodes.PriceChanged,
                    "Giá dịch vụ đã thay đổi. Vui lòng tải lại.");
            if (body.ItineraryId is long itineraryId && !await db.Itineraries.AnyAsync(
                item => item.Id == itineraryId && item.TravelerUserId == travelerId, ct))
                return NotFound<CommercialServiceSubmission>();
            // TM-231 P2: an online policy needs the provider's Staff-approved channel; otherwise it is contact-only.
            if (service.RequiresOnlinePayment && !await HasReadyChannelAsync(db, service, ct))
                return Result.Failure<CommercialServiceSubmission>(CommercialServiceErrorCodes.ChannelNotReady,
                    "This service only accepts contact requests right now.");
            // TM-231 §12.2 B6: one active request per traveler, service and start.
            if (await db.ServiceBookings.AnyAsync(item => item.TravelerUserId == travelerId
                    && item.ServiceId == service.Id && item.StartAtUtc == body.StartsAt
                    && (item.Status == ServiceBooking.PendingConfirmation || item.Status == ServiceBooking.AwaitingPayment), ct))
                return Result.Failure<CommercialServiceSubmission>(CommercialServiceErrorCodes.DuplicateActiveRequest,
                    "You already have an active request for this service and time.");
            if (isHotel && service.Capacity is int rooms && body.Quantity > rooms)
                return Result.Failure<CommercialServiceSubmission>(QuantityUnavailable,
                    "The requested number of rooms exceeds what the hotel offers.");

            // A table is held for a known time so overlapping reservations are counted (the Web used to send no end).
            if (service.ServiceCategory == CommercialService.CategoryRestaurant && body.EndsAt is null)
                body = body with { EndsAt = body.StartsAt + ServiceBooking.RestaurantDefaultDuration };
            if (!isHotel && body.EndsAt is DateTimeOffset requestedEnd)
            {
                var duration = requestedEnd - body.StartsAt;
                if (service.ServiceCategory == CommercialService.CategoryVehicle
                    && (duration < TimeSpan.FromHours(1) || duration > TimeSpan.FromDays(VehicleAvailability.MaximumRentalDays)))
                    return Invalid<CommercialServiceSubmission>("Vehicle rental duration must be between 1 hour and 30 days.");
                if (service.ServiceCategory == CommercialService.CategoryRestaurant
                    && (duration < TimeSpan.FromMinutes(30) || duration > TimeSpan.FromHours(6)))
                    return Invalid<CommercialServiceSubmission>("Restaurant reservation duration must be between 30 minutes and 6 hours.");
            }
            var billingUnits = CalculateBillingUnits(service, body.StartsAt, body.EndsAt);
            // TM-77 finding P2-TM77-2: a multi-day Vehicle/PerDay rental must hold inventory for
            // every day it occupies, not only the day it starts — otherwise a second rental whose
            // own StartsAt falls on day 2+ of an already-confirmed multi-day rental could still
            // book the same vehicle for that day.
            // TM-231 P8: hotel rooms are not tracked as slots; the provider checks rooms when deciding.
            if (!isHotel)
            {
                var capacity = await ServiceCapacity.CheckAsync(db, requestLock, service, body.StartsAt, body.EndsAt,
                    body.Quantity, ct);
                if (capacity == ServiceCapacityResult.NoSlot)
                    return Result.Failure<CommercialServiceSubmission>(SlotUnavailable, "The selected time is unavailable.");
                if (capacity == ServiceCapacityResult.Full)
                    return Result.Failure<CommercialServiceSubmission>(QuantityUnavailable, "The requested quantity exceeds the remaining availability.");
            }
            var estimatedAmount = service.PriceAmount * body.Quantity * billingUnits;
            var terms = LateFeePolicy.For(service);
            if (!terms.Matches(body.ExpectedTerms, service.ServiceCategory == CommercialService.CategoryHotel))
                return Invalid<CommercialServiceSubmission>("Điều kiện bảo đảm hoặc trả trễ đã thay đổi. Vui lòng tải lại.");
            if (!terms.Fits(body.Quantity, estimatedAmount) || estimatedAmount > ServiceBooking.MaximumAmount)
                return Invalid<CommercialServiceSubmission>("The estimated amount exceeds the supported limit.");
            // TM-231 §12.2 B4: the gateway cannot take 0 < amount < its minimum.
            if (ServiceBooking.IsBelowOnlineMinimum(
                    ServiceBooking.AmountDueOnlineFor(service.PaymentPolicy, service.DepositPercent, estimatedAmount)))
                return Result.Failure<CommercialServiceSubmission>(CommercialServiceErrorCodes.AmountTooSmall,
                    $"The amount to pay online must be at least {ServiceBooking.MinimumOnlineAmountVnd:0} VND.");

            // TM-231 SB-04: the policy is snapshotted; later service edits never change this booking.
            var booking = ServiceBooking.CreatePendingRequest(travelerId, service.Id, body.StartsAt, body.EndsAt,
                body.Quantity, estimatedAmount, now, body.ItineraryId, service.Name, body.SpecialRequest,
                service.PaymentPolicy, service.DepositPercent);
            booking.SetSubmission(request.Key, hash, body.ContactName!, body.ContactPhone!, body.ContactEmail!);
            booking.PlanUse(service, terms: await ServiceTermsCapture.CaptureAsync(db, service, booking.PaymentPolicy, now, ct));
            db.ServiceBookings.Add(booking);
            await db.SaveChangesAsync(ct);
            return Result.Success(Submitted(booking));
        }, token);
    }

    public async Task<Result<IReadOnlyList<TravelerServiceBooking>>> Handle(ListTravelerServiceBookings request, CancellationToken token)
    {
        if (current.UserId is not long travelerId || current.Role != nameof(UserRole.Traveler)
            || !await IsActiveTravelerAsync(travelerId, token))
            return Forbidden<IReadOnlyList<TravelerServiceBooking>>();
        if (request.BeforeId <= 0 || request.ItineraryId <= 0)
            return Invalid<IReadOnlyList<TravelerServiceBooking>>("Invalid request filter.");
        var query = TravelerRequests(travelerId).AsNoTracking();
        if (request.BeforeId is long beforeId) query = query.Where(item => item.Id < beforeId);
        if (!string.IsNullOrWhiteSpace(request.Category))
        {
            var category = request.Category.Trim();
            // TM-231 B6: hotels are requested through the same flow, so the traveler can filter them too.
            if (category is not (CommercialService.CategoryVehicle or CommercialService.CategoryRestaurant
                or CommercialService.CategoryHotel))
                return Invalid<IReadOnlyList<TravelerServiceBooking>>("Invalid service category filter.");
            query = query.Where(item => item.Service.ServiceCategory == category);
        }
        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            var status = request.Status.Trim();
            query = query.Where(item => item.Status == status);
        }
        if (request.ItineraryId is long itineraryId)
        {
            var itinerary = await db.Itineraries.AsNoTracking()
                .Where(item => item.Id == itineraryId && item.TravelerUserId == travelerId)
                .Select(item => new { item.Id, item.SchedulingRequestId })
                .SingleOrDefaultAsync(token);
            if (itinerary is null) return NotFound<IReadOnlyList<TravelerServiceBooking>>();
            query = query.Where(item => item.ItineraryId != null && db.Itineraries.Any(linked =>
                linked.Id == item.ItineraryId && linked.TravelerUserId == travelerId
                && (linked.Id == itinerary.Id || (itinerary.SchedulingRequestId != null
                    && linked.SchedulingRequestId == itinerary.SchedulingRequestId))));
        }
        return Result.Success<IReadOnlyList<TravelerServiceBooking>>(
            await ProjectTravelerAsync(query.OrderByDescending(item => item.Id).Take(20), token));
    }

    public async Task<Result<TravelerServiceBooking>> Handle(GetTravelerServiceBooking request, CancellationToken token)
    {
        if (current.UserId is not long travelerId || current.Role != nameof(UserRole.Traveler)
            || !await IsActiveTravelerAsync(travelerId, token))
            return Forbidden<TravelerServiceBooking>();
        var found = await ProjectTravelerAsync(
            TravelerRequests(travelerId).AsNoTracking().Where(item => item.Id == request.BookingId), token);
        return found.Count == 1 ? Result.Success(found[0]) : NotFound<TravelerServiceBooking>();
    }

    private async Task<List<TravelerServiceBooking>> ProjectTravelerAsync(IQueryable<ServiceBooking> query,
        CancellationToken token)
    {
        var now = clock.UtcNow;
        var raw = await query
            .Select(item => new
            {
                Booking = item,
                ServiceName = item.Service.Name,
                item.Service.ServiceCategory,
                item.Service.PoiId,
                Responder = db.ServiceProviders
                    .Where(provider => item.RespondedByUserId != null && provider.UserId == item.RespondedByUserId)
                    .Select(provider => new { provider.Name, provider.ContactPhone, provider.ContactEmail }).FirstOrDefault(),
                ProviderName = item.Service.Provider.Name,
                item.Service.PriceUnit,
                item.Service.PriceAmount,
                item.Service.FulfilmentLocationLabel,
                item.Service.PickupOrArrivalInstructions,
                item.Service.CancellationPolicySummary,
                item.Service.RefundableDepositAmount,
                Place = db.PointsOfInterest.Where(poi => poi.Id == item.Service.PoiId)
                    .Select(poi => new { poi.Address, poi.Latitude, poi.Longitude }).FirstOrDefault(),
            }).ToListAsync(token);
        return raw.Select(item =>
        {
            var use = item.Booking.ReadUse();
            // TM-253 (D3): the frozen terms of the booking's current service, the live service for older bookings.
            var terms = item.Booking.AgreedTerms();
            return new TravelerServiceBooking(
            item.Booking.Id,
            "SR-" + item.Booking.Id,
            terms?.ServiceName ?? item.ServiceName,
            item.Booking.Status,
            item.Booking.StartAtUtc,
            item.Booking.Quantity,
            item.Booking.TotalPrice,
            item.ServiceCategory,
            item.PoiId,
            item.Responder?.Name ?? item.ProviderName,
            item.Booking.ItineraryId,
            item.Booking.EndAtUtc,
            item.Booking.RejectionReason,
            item.Booking.ResponseDeadlineUtc,
            item.Booking.ActualAmount,
            terms?.PriceUnit ?? item.PriceUnit,
            terms is null ? item.FulfilmentLocationLabel : terms.LocationLabel,
            item.Booking.PaymentPolicy,
            item.Booking.DepositPercent,
            item.Booking.AmountDueOnline,
            item.Booking.AmountPaid,
            item.Booking.PaymentStatus,
            item.Booking.PaymentDeadlineUtc,
            item.Booking.RefundStatus,
            item.Booking.RefundAmount,
            item.Booking.CanCancelByTraveler(now),
            item.Booking.RefundIfCancelledByTraveler(now),
            item.Booking.CancelledBy,
            item.Booking.CancellationReason,
            item.Booking.RefundReference, item.Booking.RefundSettled, item.Booking.RefundReported,
            item.Booking.RefundDisputedAt, Convert.ToBase64String(item.Booking.RowVersion),
            ShowsProviderContact(item.Booking) ? item.Responder?.ContactPhone : null,
            ShowsProviderContact(item.Booking) ? item.Responder?.ContactEmail : null,
            terms is null ? item.PickupOrArrivalInstructions : terms.Instructions,
            terms is null ? item.CancellationPolicySummary : terms.ProviderNote,
            use is { Vehicle: true } ? use.Security / item.Booking.Quantity
                : terms is null ? item.RefundableDepositAmount : terms.SecurityPerUnit,
            terms is null ? item.Place?.Address : terms.Address,
            terms is null ? item.Place?.Latitude : terms.Latitude,
            terms is null ? item.Place?.Longitude : terms.Longitude,
            item.Booking.ContactName,
            item.Booking.ContactPhone,
            item.Booking.ContactEmail,
            item.Booking.SpecialRequest, item.Booking.FulfilmentJson != null,
            item.Booking.HasOpenSuggestion(now) ? item.Booking.SuggestedStartAtUtc : null,
            item.Booking.HasOpenSuggestion(now) ? item.Booking.SuggestionValidUntilUtc : null,
            item.Booking.HasOpenSuggestion(now) ? SuggestionPrice(item.ServiceCategory, item.PriceUnit, item.PriceAmount,
                item.Booking) : null,
            item.ServiceCategory == CommercialService.CategoryHotel ? use?.Security : null,
            use?.Guests, use?.LatePolicy, terms?.SavedAt, terms?.CancellationRule);
        }).ToList();
    }

    /// <summary>
    /// TM-253: the provider's phone and email are shared only once the provider accepted the request (to pay, collect
    /// the service or settle a refund), never for a request that is pending, rejected or expired.
    /// </summary>
    internal static bool ShowsProviderContact(ServiceBooking booking) =>
        booking.Status is ServiceBooking.AwaitingPayment or ServiceBooking.Confirmed or ServiceBooking.Completed
        || (booking.Status == ServiceBooking.Cancelled && booking.AmountPaid > 0);

    public async Task<Result<CommercialServiceSubmission>> Handle(CancelTravelerServiceBooking request, CancellationToken token)
    {
        if (current.UserId is not long travelerId || current.Role != nameof(UserRole.Traveler))
            return Forbidden<CommercialServiceSubmission>();

        try
        {
            return await db.ExecuteInTransactionAsync(async ct =>
            {
                db.ClearTrackedEntities();
                await requestLock.AcquireBookingAsync(request.BookingId, ct);
                if (!await IsActiveTravelerAsync(travelerId, ct))
                    return Forbidden<CommercialServiceSubmission>();
                var booking = await TravelerRequests(travelerId).Include(item => item.Service)
                    .SingleOrDefaultAsync(item => item.Id == request.BookingId, ct);
                if (booking is null) return NotFound<CommercialServiceSubmission>();
                if (booking.Status == ServiceBooking.Cancelled) return Result.Success(Receipt(booking, booking.Status));

                var now = clock.UtcNow;
                var before = booking.Status;
                if (request.ExpectedRefund is decimal quote && booking.RefundIfCancelledByTraveler(now) != quote)
                    return Conflict<CommercialServiceSubmission>("Số tiền hoàn đã thay đổi. Vui lòng kiểm tra lại trước khi hủy.");
                // TM-231 D1: pending (existing rule), awaiting payment and confirmed-before-start can be cancelled.
                if (booking.TryCancelByTraveler(now))
                {
                    if (before == ServiceBooking.PendingConfirmation)
                    {
                        ProviderRequestEvents.Record(db, booking, travelerId, before, now);
                    }
                    else
                    {
                        // The link may still be open at payOS; money arriving later ends in a refund (C10).
                        await ServicePaymentAttemptCloser.CloseOpenAsync(db, booking.Id, now, ct);
                        var providerUserId = await PaymentRecipientUserIdAsync(db, booking.Service, ct);
                        ProviderRequestEvents.RecordCancellation(db, booking, travelerId, before, providerUserId, now);
                    }
                    await db.SaveChangesAsync(ct);
                    return Result.Success(Receipt(booking, booking.Status));
                }
                if (booking.TryExpire(now))
                {
                    ProviderRequestEvents.Record(db, booking, null, ServiceBooking.PendingConfirmation, now);
                    await db.SaveChangesAsync(ct);
                }
                return Conflict<CommercialServiceSubmission>("The request can no longer be cancelled.");
            }, token);
        }
        catch (DbUpdateConcurrencyException)
        {
            // B10: another writer (payment, provider, expiry job) committed first.
            db.ClearTrackedEntities();
            return Result.Failure<CommercialServiceSubmission>(ProviderRequestErrors.VersionConflict,
                "The request changed. Reload its details.");
        }
    }

    public async Task<Result<CommercialServiceSubmission>> Handle(AnswerServiceSuggestion request, CancellationToken token)
    {
        if (current.UserId is not long travelerId || current.Role != nameof(UserRole.Traveler) || request.Key == Guid.Empty)
            return Forbidden<CommercialServiceSubmission>();
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { request.BookingId, request.Accept })));
        try
        {
            return await db.ExecuteInTransactionAsync(async ct =>
            {
                db.ClearTrackedEntities();
                await requestLock.AcquireOperationAsync(travelerId, request.Key, ct);
                await requestLock.AcquireBookingAsync(request.BookingId, ct);
                if (!await IsActiveTravelerAsync(travelerId, ct)) return Forbidden<CommercialServiceSubmission>();
                var replay = await db.ServiceBookings.AsNoTracking().SingleOrDefaultAsync(
                    item => item.TravelerUserId == travelerId && item.SubmitKey == request.Key, ct);
                if (replay is not null)
                    return replay.SubmitHash == hash ? Result.Success(Receipt(replay, replay.Status))
                        : Conflict<CommercialServiceSubmission>("The idempotency key was used for a different request.");

                var original = await TravelerRequests(travelerId).Include(item => item.Service)
                    .SingleOrDefaultAsync(item => item.Id == request.BookingId, ct);
                if (original is null) return NotFound<CommercialServiceSubmission>();
                var now = clock.UtcNow;
                if (!original.HasOpenSuggestion(now) || original.RespondedByUserId is not long providerUserId)
                    return Conflict<CommercialServiceSubmission>("Đề xuất này không còn hiệu lực.");
                var suggested = original.SuggestedStartAtUtc!.Value;
                original.CloseSuggestion();
                var code = $"SR-{original.Id}";
                if (!request.Accept)
                {
                    ProviderRequestEvents.Notify(db, providerUserId, "Khách không nhận giờ đề xuất",
                        $"Khách đã từ chối giờ {ProviderRequestEvents.VietnamTime(suggested)} bạn đề xuất cho {code}.", original.Id, now);
                    await db.SaveChangesAsync(ct);
                    return Result.Success(Receipt(original, original.Status));
                }

                await requestLock.AcquireAvailabilityAsync(original.ServiceId, ServiceCapacity.ServiceWideLockInstant, ct);
                var service = await Services(null).SingleOrDefaultAsync(item => item.Id == original.ServiceId, ct);
                if (service is null)
                    return Result.Failure<CommercialServiceSubmission>(ServiceUnavailable, "The service is no longer open for booking.");
                DateTimeOffset? end = original.EndAtUtc is DateTimeOffset previousEnd ? suggested + (previousEnd - original.StartAtUtc) : null;
                if (await ServiceCapacity.CheckAnyAsync(db, requestLock, service, suggested, end, original.Quantity, ct) != ServiceCapacityResult.Fits)
                    return Result.Failure<CommercialServiceSubmission>(QuantityUnavailable, "The suggested time is no longer available.");
                var amount = service.PriceAmount * original.Quantity * CalculateBillingUnits(service, suggested, end);
                // The traveler confirms the price they were shown; a price list change in between needs a new look.
                if (request.ExpectedAmount is decimal expected && expected != amount)
                    return Conflict<CommercialServiceSubmission>("Giá đã thay đổi. Vui lòng xem lại giá mới trước khi đồng ý.");
                if (amount > ServiceBooking.MaximumAmount)
                    return Invalid<CommercialServiceSubmission>("The estimated amount exceeds the supported limit.");
                if (service.RequiresOnlinePayment
                    && (!await HasReadyChannelAsync(db, service, ct) || !ServiceBooking.PaymentWindowAvailable(suggested, now)
                        || ServiceBooking.IsBelowOnlineMinimum(ServiceBooking.AmountDueOnlineFor(service.PaymentPolicy, service.DepositPercent, amount))))
                    return Result.Failure<CommercialServiceSubmission>(CommercialServiceErrorCodes.ChannelNotReady,
                        "This service cannot take the suggested booking online right now. Contact the provider.");

                var booking = ServiceBooking.CreatePendingRequest(travelerId, service.Id, suggested, end, original.Quantity,
                    amount, now, original.ItineraryId, service.Name, original.SpecialRequest, service.PaymentPolicy, service.DepositPercent);
                booking.SetSubmission(request.Key, hash, original.ContactName ?? "Khách", original.ContactPhone ?? "-",
                    original.ContactEmail ?? "-");
                booking.PlanUse(service, terms: await ServiceTermsCapture.CaptureAsync(db, service, booking.PaymentPolicy, now, ct));
                if (!booking.TryAccept(providerUserId, now, agreedUpFront: true))
                    return Conflict<CommercialServiceSubmission>("Đề xuất này không còn hiệu lực.");
                db.ServiceBookings.Add(booking);
                await db.SaveChangesAsync(ct);
                ProviderRequestEvents.Record(db, booking, travelerId, ServiceBooking.PendingConfirmation, now);
                ProviderRequestEvents.Notify(db, providerUserId, "Khách đồng ý giờ đề xuất",
                    $"Khách đã đồng ý giờ {ProviderRequestEvents.VietnamTime(suggested)} cho {code}. Đơn mới SR-{booking.Id} đã được tạo.", booking.Id, now);
                await db.SaveChangesAsync(ct);
                return Result.Success(Receipt(booking, booking.Status));
            }, token);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ClearTrackedEntities();
            return Result.Failure<CommercialServiceSubmission>(ProviderRequestErrors.VersionConflict, "The request changed. Reload its details.");
        }
    }

    private IQueryable<ServiceBooking> TravelerRequests(long travelerId) =>
        db.ServiceBookings.Where(item => item.TravelerUserId == travelerId && item.RequestSubmittedAtUtc != null);

    private Task<bool> IsActiveTravelerAsync(long travelerId, CancellationToken token) =>
        db.Users.AnyAsync(user => user.Id == travelerId && user.Role == UserRole.Traveler
            && user.Status == AccountStatus.Active && !user.MustChangePassword, token);

    private IQueryable<CommercialService> Services(long? providerUserId) =>
        db.CommercialServices.AsNoTracking().Where(service =>
            ((service.PoiId != null && db.ProviderPoiLinks.Any(link => link.PointOfInterestId == service.PoiId
                && link.Provider.Status == ServiceProvider.StatusActive
                && link.Provider.User != null && link.Provider.User.Role == UserRole.ServiceProvider
                && link.Provider.User.Status == AccountStatus.Active && !link.Provider.User.MustChangePassword
                && (!providerUserId.HasValue || link.Provider.UserId == providerUserId)
                && link.Poi.Status == PointOfInterestStatus.Active))
            || (service.PoiId == null
                && service.Provider.Status == ServiceProvider.StatusActive
                && service.Provider.User != null && service.Provider.User.Role == UserRole.ServiceProvider
                && service.Provider.User.Status == AccountStatus.Active && !service.Provider.User.MustChangePassword
                && (!providerUserId.HasValue || service.Provider.UserId == providerUserId)))
            && (providerUserId.HasValue || service.AvailabilityStatus == CommercialService.AvailabilityAvailable));

    /// <summary>
    /// TM-231 P2: the provider who answers requests for the service (the POI-linked provider, or the direct
    /// provider of a service without a POI) receives the money, so its payment channel must be Ready.
    /// </summary>
    internal static async Task<bool> HasReadyChannelAsync(IApplicationDbContext db, CommercialService service,
        CancellationToken token)
    {
        var providerUserId = await PaymentRecipientUserIdAsync(db, service, token);
        return providerUserId is long userId && await db.OperatorPaymentChannels.AnyAsync(
            channel => channel.TourOperatorUserId == userId && channel.Status == OperatorPaymentChannel.StatusReady, token);
    }

    /// <summary>The provider login that answers requests for the service and is paid for it (TM-231 P2).</summary>
    internal static async Task<long?> PaymentRecipientUserIdAsync(IApplicationDbContext db, CommercialService service,
        CancellationToken token) =>
        service.PoiId is long poiId
            ? await db.ProviderPoiLinks.Where(link => link.PointOfInterestId == poiId)
                .Select(link => link.Provider.UserId).FirstOrDefaultAsync(token)
            : await db.ServiceProviders.Where(provider => provider.Id == service.ProviderId)
                .Select(provider => provider.UserId).FirstOrDefaultAsync(token);

    private static CommercialServiceSubmission Submitted(ServiceBooking item) =>
        Receipt(item, ServiceBooking.PendingConfirmation);

    private static CommercialServiceSubmission Receipt(ServiceBooking item, string status) =>
        // "+ 0.00m" fixes the scale at 2, so a replay read back from SQL (0.00) serializes like the first answer.
        new(item.Id, $"SR-{item.Id}", status, item.TotalPrice, item.RefundAmount - item.RefundSettled - item.RefundReported + 0.00m, item.RefundStatus);

    /// <summary>
    /// The slot days a request holds, in ascending order: every day of a multi-day Vehicle/PerDay rental
    /// (TM-77 P2-TM77-2), otherwise only its start. Shared by submit and accept (TM-231 §12.2 B7).
    /// </summary>
    internal static DateTimeOffset[] OccupiedDays(CommercialService service, DateTimeOffset startsAt, DateTimeOffset? endsAt)
    {
        var billingUnits = CalculateBillingUnits(service, startsAt, endsAt);
        return service.ServiceCategory == CommercialService.CategoryVehicle
            && service.PriceUnit == CommercialService.PriceUnitPerDay && billingUnits > 1
            ? Enumerable.Range(0, billingUnits).Select(offset => startsAt.AddDays(offset)).ToArray()
            : [startsAt];
    }

    /// <summary>The price of a suggested time: the current list price for the same party and duration.</summary>
    internal static decimal SuggestionPrice(string category, string priceUnit, decimal priceAmount, ServiceBooking booking)
    {
        var start = booking.SuggestedStartAtUtc!.Value;
        DateTimeOffset? end = booking.EndAtUtc is DateTimeOffset previous ? start + (previous - booking.StartAtUtc) : null;
        return priceAmount * booking.Quantity * CalculateBillingUnits(category, priceUnit, start, end);
    }

    internal static int CalculateBillingUnits(CommercialService service, DateTimeOffset startsAt, DateTimeOffset? endsAt) =>
        CalculateBillingUnits(service.ServiceCategory, service.PriceUnit, startsAt, endsAt);

    internal static int CalculateBillingUnits(string category, string priceUnit, DateTimeOffset startsAt, DateTimeOffset? endsAt)
    {
        // TM-231 SB-02: a hotel stay is billed per night between the normalized Vietnam dates.
        if (category == CommercialService.CategoryHotel
            && priceUnit == CommercialService.PriceUnitPerNight && endsAt is DateTimeOffset checkOut)
            return Math.Max(1, ServiceBooking.VietnamDate(checkOut).DayNumber - ServiceBooking.VietnamDate(startsAt).DayNumber);

        if (category == CommercialService.CategoryVehicle
            && priceUnit == CommercialService.PriceUnitPerDay
            && endsAt is DateTimeOffset returnAt && returnAt > startsAt)
        {
            return Math.Max(1, (int)Math.Ceiling((returnAt - startsAt).TotalHours / 24.0));
        }

        return 1;
    }

    internal static bool IsValidPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone) || phone.Length > 20) return false;
        if (!Regex.IsMatch(phone, @"^\+?[0-9\s\-\(\)\.]+$")) return false;
        var digits = phone.Count(char.IsDigit);
        return digits is >= 8 and <= 15;
    }

    private static Result<T> Forbidden<T>() => Result.Failure<T>(ProviderRequestErrors.Forbidden, "This account cannot perform the operation.");
    private static Result<T> NotFound<T>() => Result.Failure<T>(ProviderRequestErrors.NotFound, "The service or itinerary was not found.");
    private static Result<T> Invalid<T>(string message) => Result.Failure<T>(ProviderRequestErrors.InvalidInput, message);
    private static Result<T> Conflict<T>(string message) => Result.Failure<T>(ProviderRequestErrors.InvalidState, message);
}