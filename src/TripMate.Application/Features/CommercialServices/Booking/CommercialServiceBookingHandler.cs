using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Explore;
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
    IReadOnlyDictionary<string, object?>? Attributes = null);
public sealed record CommercialServiceSlot(DateTimeOffset StartsAt, int Quantity, int RemainingQuantity);
public sealed record CommercialServiceSubmission(long Id, string RequestCode, string Status, decimal EstimatedAmount);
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
    string? FulfilmentLocationLabel = null);
public sealed record SubmitServiceBookingBody(
    long ServiceId,
    DateTimeOffset StartsAt,
    int Quantity,
    string? ContactName,
    string? ContactPhone,
    string? ContactEmail,
    string? SpecialRequest = null,
    long? ItineraryId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? EndsAt = null);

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
public sealed record CancelTravelerServiceBooking(long BookingId)
    : IRequest<Result<CommercialServiceSubmission>>;

public sealed class CommercialServiceBookingHandler(IApplicationDbContext db, ICurrentUserService current,
    IDateTimeProvider clock, IServiceProviderRequestLock requestLock)
    : IRequestHandler<ListBookableServiceOptions, Result<IReadOnlyList<CommercialServiceOption>>>,
      IRequestHandler<ListCommercialServiceSlots, Result<IReadOnlyList<CommercialServiceSlot>>>,
      IRequestHandler<PublishCommercialServiceSlot, Result<CommercialServiceSlot>>,
      IRequestHandler<SubmitCommercialServiceBooking, Result<CommercialServiceSubmission>>,
      IRequestHandler<ListTravelerServiceBookings, Result<IReadOnlyList<TravelerServiceBooking>>>,
      IRequestHandler<CancelTravelerServiceBooking, Result<CommercialServiceSubmission>>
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
            CommercialServiceAttributeSanitizer.Sanitize(service.ServiceCategory, service.AttributesJson)))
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
        if (from > DateTimeOffset.MaxValue.AddDays(-30))
            return Invalid<IReadOnlyList<CommercialServiceSlot>>("Choose a valid availability date range.");
        var to = request.To?.ToUniversalTime() ?? from.AddDays(30);
        if (to <= from || to - from > TimeSpan.FromDays(90))
            return Invalid<IReadOnlyList<CommercialServiceSlot>>("Choose a valid availability date range.");

        var slots = await db.ServiceAvailability.AsNoTracking()
            .Where(slot => slot.ServiceId == request.ServiceId && slot.StartsAtUtc >= from && slot.StartsAtUtc < to)
            .Where(slot => request.ForProvider || slot.Quantity > 0)
            .OrderBy(slot => slot.StartsAtUtc)
            .Select(slot => new CommercialServiceSlot(slot.StartsAtUtc, slot.Quantity,
                slot.Quantity - db.ServiceBookings.Where(booking => booking.ServiceId == slot.ServiceId
                    && booking.StartAtUtc == slot.StartsAtUtc && booking.Status == ServiceBooking.Confirmed)
                    .Sum(booking => booking.Quantity)))
            .ToListAsync(token);
        return Result.Success<IReadOnlyList<CommercialServiceSlot>>(slots.Select(slot =>
            slot with { RemainingQuantity = Math.Max(0, slot.RemainingQuantity) }).ToList());
    }

    public async Task<Result<CommercialServiceSlot>> Handle(PublishCommercialServiceSlot request, CancellationToken token)
    {
        var startsAt = request.StartsAt.ToUniversalTime();
        if (startsAt <= clock.UtcNow || startsAt > DateTimeOffset.MaxValue.AddDays(-5) || request.Quantity < 0)
            return Invalid<CommercialServiceSlot>("Choose a future time and a nonnegative quantity.");

        return await db.ExecuteInTransactionAsync(async ct =>
        {
            db.ClearTrackedEntities();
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
            var confirmed = await CountConfirmedAsync(db, service.Id, startsAt, ct);
            if (request.Quantity < confirmed) return Conflict<CommercialServiceSlot>("This time already has confirmed requests.");

            var slot = await db.ServiceAvailability.SingleOrDefaultAsync(
                item => item.ServiceId == service.Id && item.StartsAtUtc == startsAt, ct);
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
            if (body.StartsAt <= now)
                return Result.Failure<CommercialServiceSubmission>(PastDate, "Choose a future time.");
            await requestLock.AcquireAvailabilityAsync(body.ServiceId, body.StartsAt, ct);
            var service = await db.ExecuteWithSerializableReadsAsync(
                readToken => Services(null).SingleOrDefaultAsync(item => item.Id == body.ServiceId, readToken), ct);
            if (service is null || service.ServiceCategory == CommercialService.CategoryHotel)
                return Result.Failure<CommercialServiceSubmission>(ServiceUnavailable, "The service is no longer open for booking.");
            if (body.ItineraryId is long itineraryId && !await db.Itineraries.AnyAsync(
                item => item.Id == itineraryId && item.TravelerUserId == travelerId, ct))
                return NotFound<CommercialServiceSubmission>();

            if (body.EndsAt is DateTimeOffset requestedEnd)
            {
                var duration = requestedEnd - body.StartsAt;
                if (service.ServiceCategory == CommercialService.CategoryVehicle
                    && (duration < TimeSpan.FromHours(1) || duration > TimeSpan.FromDays(30)))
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
            var occupiedDays = service.ServiceCategory == CommercialService.CategoryVehicle
                && service.PriceUnit == CommercialService.PriceUnitPerDay
                && billingUnits > 1
                ? Enumerable.Range(0, billingUnits).Select(offset => body.StartsAt.AddDays(offset)).ToArray()
                : [body.StartsAt];
            foreach (var day in occupiedDays)
            {
                var slot = await db.ServiceAvailability.AsNoTracking().SingleOrDefaultAsync(
                    item => item.ServiceId == service.Id && item.StartsAtUtc == day, ct);
                if (slot is null || slot.Quantity == 0)
                    return Result.Failure<CommercialServiceSubmission>(SlotUnavailable, "The selected time is unavailable.");
                var confirmed = await CountConfirmedAsync(db, service.Id, day, ct);
                if (body.Quantity > slot.Quantity - confirmed)
                    return Result.Failure<CommercialServiceSubmission>(QuantityUnavailable, "The requested quantity exceeds the remaining availability.");
            }
            var estimatedAmount = service.PriceAmount * body.Quantity * billingUnits;
            if (estimatedAmount > ServiceBooking.MaximumAmount)
                return Invalid<CommercialServiceSubmission>("The estimated amount exceeds the supported limit.");

            var booking = ServiceBooking.CreatePendingRequest(travelerId, service.Id, body.StartsAt, body.EndsAt,
                body.Quantity, estimatedAmount, now, body.ItineraryId, service.Name, body.SpecialRequest);
            booking.SetSubmission(request.Key, hash, body.ContactName!, body.ContactPhone!, body.ContactEmail!);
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
            if (category is not (CommercialService.CategoryVehicle or CommercialService.CategoryRestaurant))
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
        var raw = await query.OrderByDescending(item => item.Id).Take(20)
            .Select(item => new
            {
                item.Id,
                ServiceName = item.Service.Name,
                item.Status,
                item.StartAtUtc,
                item.EndAtUtc,
                item.Quantity,
                item.TotalPrice,
                item.Service.ServiceCategory,
                item.Service.PoiId,
                ProviderName = item.Service.Provider.Name,
                item.ItineraryId,
                item.RejectionReason,
                item.RequestSubmittedAtUtc,
                item.ActualAmount,
                item.Service.PriceUnit,
                item.Service.FulfilmentLocationLabel,
            }).ToListAsync(token);
        var result = raw.Select(item => new TravelerServiceBooking(
            item.Id,
            "SR-" + item.Id,
            item.ServiceName,
            item.Status,
            item.StartAtUtc,
            item.Quantity,
            item.TotalPrice,
            item.ServiceCategory,
            item.PoiId,
            item.ProviderName,
            item.ItineraryId,
            item.EndAtUtc,
            item.RejectionReason,
            item.RequestSubmittedAtUtc?.AddHours(24),
            item.ActualAmount,
            item.PriceUnit,
            item.FulfilmentLocationLabel)).ToList();
        return Result.Success<IReadOnlyList<TravelerServiceBooking>>(result);
    }

    public async Task<Result<CommercialServiceSubmission>> Handle(CancelTravelerServiceBooking request, CancellationToken token)
    {
        if (current.UserId is not long travelerId || current.Role != nameof(UserRole.Traveler))
            return Forbidden<CommercialServiceSubmission>();

        return await db.ExecuteInTransactionAsync(async ct =>
        {
            db.ClearTrackedEntities();
            await requestLock.AcquireBookingAsync(request.BookingId, ct);
            if (!await IsActiveTravelerAsync(travelerId, ct))
                return Forbidden<CommercialServiceSubmission>();
            var booking = await TravelerRequests(travelerId).SingleOrDefaultAsync(item => item.Id == request.BookingId, ct);
            if (booking is null) return NotFound<CommercialServiceSubmission>();
            if (booking.Status == ServiceBooking.Cancelled) return Result.Success(Receipt(booking, booking.Status));

            var now = clock.UtcNow;
            if (booking.TryCancel(now))
            {
                ProviderRequestEvents.Record(db, booking, travelerId, ServiceBooking.PendingConfirmation, now);
                await db.SaveChangesAsync(ct);
                return Result.Success(Receipt(booking, booking.Status));
            }
            if (booking.TryExpire(now))
            {
                ProviderRequestEvents.Record(db, booking, null, ServiceBooking.PendingConfirmation, now);
                await db.SaveChangesAsync(ct);
            }
            return Conflict<CommercialServiceSubmission>("The request is no longer awaiting confirmation.");
        }, token);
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

    // TM-77 finding P2-TM77-2: a multi-day vehicle rental occupies every day in
    // [StartAtUtc, EndAtUtc), not just the slot it was booked against — matching on
    // StartAtUtc == startsAt alone let a second rental overbook a day already held by an
    // earlier, still-running multi-day booking that started on a different day.
    internal static Task<int> CountConfirmedAsync(IApplicationDbContext db, long serviceId, DateTimeOffset startsAt, CancellationToken token) =>
        db.ServiceBookings.Where(booking => booking.ServiceId == serviceId
            && booking.Status == ServiceBooking.Confirmed
            && booking.StartAtUtc <= startsAt
            && (booking.EndAtUtc == null ? booking.StartAtUtc == startsAt : booking.EndAtUtc > startsAt))
            .SumAsync(booking => booking.Quantity, token);

    private static CommercialServiceSubmission Submitted(ServiceBooking item) =>
        Receipt(item, ServiceBooking.PendingConfirmation);

    private static CommercialServiceSubmission Receipt(ServiceBooking item, string status) =>
        new(item.Id, $"SR-{item.Id}", status, item.TotalPrice);

    internal static int CalculateBillingUnits(CommercialService service, DateTimeOffset startsAt, DateTimeOffset? endsAt)
    {
        if (service.ServiceCategory == CommercialService.CategoryVehicle
            && service.PriceUnit == CommercialService.PriceUnitPerDay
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