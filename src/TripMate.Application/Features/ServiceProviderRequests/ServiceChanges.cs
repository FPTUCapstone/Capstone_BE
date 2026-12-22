using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.ServiceProviderRequests;

/// <summary>A new time, end, party/room/vehicle count or service. Only a provider may set its own price.</summary>
public sealed record ChangeProposal(string Version, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, int Quantity,
    long? ServiceId = null, decimal? Amount = null, string? Note = null, int? Guests = null, string? ExpectedTerms = null,
    decimal? ExpectedPriceAmount = null, string? ExpectedPriceUnit = null);
public sealed record ChangeDecision(string Version, string Decision, string? Reason = null);
public sealed record ChangeOption(long Id, string Name, decimal PriceAmount, string PriceUnit, ReturnTerms? Terms = null);
public sealed record ChangeItemView(ServiceChange Change, string[] Actions);
public sealed record ChangesView(long Id, string Version, string Category, DateTimeOffset StartsAt, DateTimeOffset? EndsAt,
    int Quantity, long ServiceId, string ServiceName, decimal TotalPrice, decimal NetPrepaid, string? Mode,
    ChangeItemView[] Changes, ChangeOption[] Options, int? Guests = null);
public sealed record ServiceChanges(string Role, long Id, ChangeProposal? Proposal = null, int? ChangeId = null,
    ChangeDecision? Decision = null) : IRequest<Result<ChangesView>>;

/// <summary>
/// R08/R09, H08–H10, H14/H15/H18, V09/V10: change requests on a confirmed booking. The original booking keeps its
/// place while a request is open; capacity is checked when proposing (fail fast) and again, with the booking itself
/// excluded, when the other party accepts. Prices come from the booking's own unit price (same service) or the
/// price list (another service); a provider may quote its own price, which the traveler then accepts or rejects.
/// </summary>
public sealed class ServiceChangesHandler(IApplicationDbContext db, ICurrentUserService current, IDateTimeProvider clock,
    IServiceProviderRequestLock locks) : IRequestHandler<ServiceChanges, Result<ChangesView>>
{
    public async Task<Result<ChangesView>> Handle(ServiceChanges request, CancellationToken token)
    {
        var role = request.Role switch { "traveler" => UserRole.Traveler, "provider" => UserRole.ServiceProvider, _ => (UserRole?)null };
        if (role is null || current.UserId is not long actor || current.Role != role.ToString()
            || !await db.Users.AnyAsync(u => u.Id == actor && u.Role == role && u.Status == AccountStatus.Active && !u.MustChangePassword, token))
            return Failure(ProviderRequestErrors.Forbidden, "Tài khoản không có quyền thao tác.");
        if (request.Proposal is null && request.Decision is null)
        {
            var booking = await Owned(role.Value, actor).AsNoTracking().SingleOrDefaultAsync(b => b.Id == request.Id, token);
            return booking is null ? NotFound() : Result.Success(await ViewAsync(booking, request.Role, token));
        }
        try
        {
            return await db.ExecuteInTransactionAsync(async ct =>
            {
                db.ClearTrackedEntities();
                await locks.AcquireBookingAsync(request.Id, ct);
                var booking = await Owned(role.Value, actor).SingleOrDefaultAsync(b => b.Id == request.Id, ct);
                if (booking is null) return NotFound();
                var version = request.Proposal?.Version ?? request.Decision!.Version;
                if (Convert.ToBase64String(booking.RowVersion) != version) return Conflict();
                var now = clock.UtcNow;
                var result = request.Proposal is { } proposal
                    ? await ProposeAsync(booking, request.Role, actor, proposal, now, ct)
                    : await DecideAsync(booking, request.Role, actor, request.ChangeId ?? 0, request.Decision!, now, ct);
                if (result is not null) return result;
                await db.SaveChangesAsync(ct);
                return Result.Success(await ViewAsync(booking, request.Role, ct));
            }, token);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ClearTrackedEntities();
            return Conflict();
        }
    }

    private IQueryable<ServiceBooking> Owned(UserRole role, long actor) =>
        db.ServiceBookings.Include(b => b.Service).Where(b => role == UserRole.Traveler
            ? b.TravelerUserId == actor : b.RespondedByUserId == actor);

    private async Task<Result<ChangesView>?> ProposeAsync(ServiceBooking booking, string role, long actor,
        ChangeProposal proposal, DateTimeOffset now, CancellationToken ct)
    {
        var target = proposal.ServiceId is long other && other != booking.ServiceId
            ? await Alternatives(booking.Service).SingleOrDefaultAsync(service => service.Id == other, ct)
            : booking.Service;
        if (target is null) return Failure(ProviderRequestErrors.InvalidInput, "Dịch vụ thay thế không hợp lệ.");
        // Changing the catalogue does not change the booking's row version.
        if (target.Id != booking.ServiceId &&
            (proposal.ExpectedPriceAmount != target.PriceAmount || proposal.ExpectedPriceUnit != target.PriceUnit))
            return Failure(ProviderRequestErrors.InvalidState, "Vui lòng tải lại để xác nhận đơn giá và đơn vị tính của dịch vụ thay thế.");
        var terms = LateFeePolicy.For(target);
        if (target.Id != booking.ServiceId && !terms.Matches(proposal.ExpectedTerms, target.ServiceCategory == CommercialService.CategoryHotel))
            return Failure(ProviderRequestErrors.InvalidState, "Điều kiện dịch vụ đã thay đổi. Vui lòng tải lại trước khi đề xuất.");
        // A service in use can only be extended: its start, count and service are the booking's own, whatever is sent.
        var extending = booking.ChangeMode(now) == "extend";
        var start = extending ? booking.StartAtUtc : proposal.StartsAt.ToUniversalTime();
        var end = proposal.EndsAt?.ToUniversalTime();
        if (target.ServiceCategory == CommercialService.CategoryHotel && end is DateTimeOffset checkOut)
        {
            if (!extending) start = ServiceBooking.VietnamDateAt(start, ServiceBooking.HotelCheckInTime);
            end = ServiceBooking.VietnamDateAt(checkOut, ServiceBooking.HotelCheckOutTime);
            var nights = ServiceBooking.VietnamDate(end.Value).DayNumber - ServiceBooking.VietnamDate(start).DayNumber;
            if (nights is < 1 or > ServiceBooking.MaxHotelNights)
                return Failure(ProviderRequestErrors.InvalidInput, $"Thời gian lưu trú phải từ 1 đến {ServiceBooking.MaxHotelNights} đêm.");
        }
        if (end is DateTimeOffset finish && Invalid(target.ServiceCategory, finish - start) is string invalid)
            return Failure(ProviderRequestErrors.InvalidInput, invalid);
        if (target.Capacity is int limit && target.ServiceCategory == CommercialService.CategoryHotel && proposal.Quantity > limit)
            return Failure(NoCapacity, "Số phòng vượt quá số phòng của loại phòng này. Đơn hiện tại được giữ nguyên.");
        var listed = PriceFor(booking, target, start, end, extending ? booking.Quantity : proposal.Quantity);
        var amount = role == "provider" && proposal.Amount is decimal quoted ? quoted : listed;
        // A service already in use keeps its start; only the extra time must fit (no published slot at its start needed).
        var quantity = extending ? booking.Quantity : proposal.Quantity;
        if (await ServiceCapacity.CheckAnyAsync(db, locks, target, start, end, quantity, ct, booking.Id, !extending)
            != ServiceCapacityResult.Fits)
            return Failure(NoCapacity, "Thời gian hoặc số lượng mới không còn đủ chỗ. Đơn hiện tại được giữ nguyên.");
        // TM-253: the full terms of another service are captured now and frozen only when the change is accepted. A price
        // the provider quoted is not the list price, so it is kept as a total (like a stay offer).
        var targetTerms = target.Id == booking.ServiceId ? null
            : await ServiceTermsCapture.CaptureAsync(db, target, booking.PaymentPolicy, now, ct, priceFromOffer: amount != listed);
        if (booking.ProposeChange(role, now, start, end, quantity, target.Id, target.Name, amount, proposal.Note, proposal.Guests,
                terms, targetTerms) is string reason)
            return Failure(ProviderRequestErrors.InvalidState, reason);
        var change = booking.ChangesAt(now)[^1];
        Audit(actor, "ServiceChangeProposed", booking, change, now);
        Notify(booking, role, actor, "Có đề xuất thay đổi đơn",
            $"Đơn SR-{booking.Id} có đề xuất thay đổi: {Describe(change)}. Vui lòng trả lời trước {ProviderRequestEvents.VietnamTime(change.ExpiresAt)}.", now);
        return null;
    }

    private async Task<Result<ChangesView>?> DecideAsync(ServiceBooking booking, string role, long actor, int changeId,
        ChangeDecision decision, DateTimeOffset now, CancellationToken ct)
    {
        var change = booking.ChangesAt(now).FirstOrDefault(item => item.Id == changeId);
        if (change is null) return NotFound();
        var fits = false;
        if (decision.Decision == "accept" && change.Status == ServiceBooking.ChangePending)
        {
            var target = change.ServiceId == booking.ServiceId ? booking.Service
                : await db.CommercialServices.SingleOrDefaultAsync(service => service.Id == change.ServiceId, ct);
            fits = target is not null && await ServiceCapacity.CheckAnyAsync(db, locks, target, change.Start, change.End,
                change.Quantity, ct, booking.Id, booking.ReadUse()?.Stage == "Ready") == ServiceCapacityResult.Fits;
            if (!fits) return Failure(NoCapacity, "Không còn đủ chỗ cho thay đổi này. Đơn hiện tại được giữ nguyên.");
        }
        var outcome = booking.DecideChange(changeId, role, decision.Decision, decision.Reason, now, fits);
        if (outcome == ServiceChangeResult.Stale)
            return Failure(ProviderRequestErrors.VersionConflict, "Đơn đã thay đổi sau khi đề xuất được tạo. Hãy tạo đề xuất mới.");
        if (outcome == ServiceChangeResult.Invalid)
            return Failure(ProviderRequestErrors.InvalidState, "Đề xuất đã hết hạn, đã được trả lời hoặc bạn không thể thực hiện thao tác này.");
        var decided = booking.ChangesAt(now).Single(item => item.Id == changeId);
        Audit(actor, "ServiceChange" + outcome, booking, decided, now);
        var money = decided.Refund > 0 ? $" Đối tác cần hoàn {ProviderRequestEvents.Vnd(decided.Refund)} VND."
            : decided.Due > 0 ? $" Còn {ProviderRequestEvents.Vnd(decided.Due)} VND thanh toán tại chỗ." : "";
        Notify(booking, role, actor, outcome switch
        {
            ServiceChangeResult.Applied => "Thay đổi đơn đã được chấp nhận",
            ServiceChangeResult.Rejected => "Thay đổi đơn bị từ chối",
            _ => "Đề xuất thay đổi đã được rút lại",
        }, $"Đơn SR-{booking.Id}: {Describe(decided)}.{(outcome == ServiceChangeResult.Applied ? money : "")}", now);
        return null;
    }

    private async Task<ChangesView> ViewAsync(ServiceBooking booking, string role, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var services = await Alternatives(booking.Service).AsNoTracking().OrderBy(service => service.Name).ToArrayAsync(ct);
        var use = booking.ReadUse();
        var options = services.Select(service => new ChangeOption(service.Id, service.Name, service.PriceAmount, service.PriceUnit,
            service.Id == booking.ServiceId && use != null
                ? new ReturnTerms(use.Security / booking.Quantity, use.LatePolicy)
                : LateFeePolicy.For(service))).ToArray();
        var changes = booking.ChangesAt(now).Select(change => new ChangeItemView(change,
            change.Status != ServiceBooking.ChangePending ? []
                : change.By == role ? ["withdraw"] : ["accept", "reject"])).ToArray();
        return new ChangesView(booking.Id, Convert.ToBase64String(booking.RowVersion), booking.Service.ServiceCategory,
            booking.StartAtUtc, booking.EndAtUtc, booking.Quantity, booking.ServiceId,
            booking.AgreedTerms()?.ServiceName ?? booking.Service.Name, booking.TotalPrice,
            booking.NetPrepaid, booking.ChangeMode(now), changes, options, use?.Guests);
    }

    /// <summary>Services the booking may move to: same category, same place (POI) or same provider, open for booking.</summary>
    private IQueryable<CommercialService> Alternatives(CommercialService service) =>
        db.CommercialServices.Where(item => item.ServiceCategory == service.ServiceCategory
            && item.AvailabilityStatus == CommercialService.AvailabilityAvailable
            && (service.PoiId != null ? item.PoiId == service.PoiId : item.ProviderId == service.ProviderId));

    /// <summary>
    /// The same service keeps the booking's own unit price (a negotiated stay price is not replaced by the list price)
    /// and the unit agreed for the booking (TM-253: the provider may have changed the service's unit since); another
    /// service is priced from its list price and unit. VND, rounded down.
    /// </summary>
    internal static decimal PriceFor(ServiceBooking booking, CommercialService target, DateTimeOffset start, DateTimeOffset? end,
        int quantity)
    {
        if (target.Id == booking.ServiceId && start == booking.StartAtUtc && end == booking.EndAtUtc && quantity == booking.Quantity)
            return booking.TotalPrice;
        if (target.Id != booking.ServiceId)
            return decimal.Floor(target.PriceAmount * quantity * CommercialServiceBookingHandler.CalculateBillingUnits(target, start, end));
        var unit = booking.AgreedTerms()?.PriceUnit ?? target.PriceUnit;
        var units = CommercialServiceBookingHandler.CalculateBillingUnits(target.ServiceCategory, unit, start, end);
        var oldUnits = booking.Quantity
            * CommercialServiceBookingHandler.CalculateBillingUnits(target.ServiceCategory, unit, booking.StartAtUtc, booking.EndAtUtc);
        return oldUnits <= 0 ? booking.TotalPrice : decimal.Floor(booking.TotalPrice / oldUnits * quantity * units);
    }

    private static string? Invalid(string category, TimeSpan duration) => category switch
    {
        CommercialService.CategoryVehicle when duration < TimeSpan.FromHours(1) || duration > TimeSpan.FromDays(VehicleAvailability.MaximumRentalDays) =>
            "Thời lượng thuê xe phải từ 1 giờ đến 30 ngày.",
        CommercialService.CategoryRestaurant when duration < TimeSpan.FromMinutes(30) || duration > TimeSpan.FromHours(6) =>
            "Thời lượng đặt bàn phải từ 30 phút đến 6 giờ.",
        _ => null,
    };

    private static string Describe(ServiceChange change)
    {
        var parts = new List<string>();
        if (change.Start != change.OldStart) parts.Add($"bắt đầu {ProviderRequestEvents.VietnamTime(change.Start)}");
        if (change.End != change.OldEnd && change.End is DateTimeOffset end) parts.Add($"kết thúc {ProviderRequestEvents.VietnamTime(end)}");
        if (change.Guests != null && change.Guests != change.OldGuests) parts.Add($"số khách {change.OldGuests} → {change.Guests}");
        if (change.Quantity != change.OldQuantity) parts.Add($"số lượng {change.OldQuantity} → {change.Quantity}");
        if (change.ServiceId != change.OldServiceId) parts.Add($"đổi sang {change.ServiceName}");
        parts.Add($"giá {ProviderRequestEvents.Vnd(change.OldAmount)} → {ProviderRequestEvents.Vnd(change.Amount)} VND");
        return string.Join(", ", parts);
    }

    private void Notify(ServiceBooking booking, string role, long actor, string title, string body, DateTimeOffset now)
    {
        var other = role == "traveler" ? booking.RespondedByUserId : booking.TravelerUserId;
        if (other is long userId && userId != actor) ProviderRequestEvents.Notify(db, userId, title, body, booking.Id, now);
    }

    private void Audit(long actor, string action, ServiceBooking booking, ServiceChange change, DateTimeOffset now) =>
        db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(actor, action, ProviderRequestEvents.EntityType, booking.Id, now,
            AuditOutcome.Success, afterData: JsonSerializer.Serialize(change)));

    /// <summary>
    /// Own code (not the booking form's MSG71), so clients show this message: the booking is kept, nothing to re-pick.
    /// </summary>
    public const string NoCapacity = "ServiceChange.NoCapacity";

    private static Result<ChangesView> Failure(string code, string message) => Result.Failure<ChangesView>(code, message);
    private static Result<ChangesView> NotFound() => Failure(ProviderRequestErrors.NotFound, "Không tìm thấy đơn hoặc đề xuất.");
    private static Result<ChangesView> Conflict() => Failure(ProviderRequestErrors.VersionConflict, "Đơn đã thay đổi. Hãy tải lại.");
}