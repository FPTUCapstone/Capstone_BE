using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.ServiceProviderRequests;

public sealed record UseChange(string Version, string Action, string? Note, decimal Amount,
    IReadOnlyList<BillLine>? Lines = null);
public sealed record UseView(long Id, string Name, string Version, ServiceUse? State, string[] Actions,
    string Status = "", string Category = "", DateTimeOffset? StartsAt = null, DateTimeOffset? EndsAt = null,
    decimal TotalPrice = 0, decimal AmountPaid = 0, decimal RefundAmount = 0, decimal RefundSettled = 0, decimal LateFeePreview = 0);

/// <summary>
/// The service record of one booking, or Staff's queue of records that need review (oldest first, paged, searchable by
/// booking code). <paramref name="Page"/> starts at 1.
/// </summary>
public sealed record ServiceOperations(string Role, long? Id, UseChange? Change, int Page = 1, string? Search = null)
    : IRequest<Result<UseView[]>>;

public sealed class ServiceOperationsHandler(IApplicationDbContext db, ICurrentUserService current, IDateTimeProvider clock,
    IServiceProviderRequestLock locks)
    : IRequestHandler<ServiceOperations, Result<UseView[]>>
{
    public const int PageSize = 50;

    public async Task<Result<UseView[]>> Handle(ServiceOperations request, CancellationToken token)
    {
        var role = request.Role switch { "traveler" => UserRole.Traveler, "provider" => UserRole.ServiceProvider, _ => UserRole.Staff };
        if (current.UserId is not long actor || current.Role != role.ToString()
            || !await db.Users.AnyAsync(u => u.Id == actor && u.Role == role && u.Status == AccountStatus.Active && !u.MustChangePassword, token))
            return Result.Failure<UseView[]>(ProviderRequestErrors.Forbidden, "Tài khoản không có quyền thao tác.");
        if (request.Page < 1) return Result.Failure<UseView[]>(ProviderRequestErrors.InvalidInput, "Trang không hợp lệ.");
        if (request.Change is not null && request.Id is long id)
        {
            try
            {
                return await db.ExecuteInTransactionAsync(ct => MutateAsync(request, role, actor, id, ct), token);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ClearTrackedEntities();
                return Conflict();
            }
        }
        if (request.Id is null && !PaginationPolicy.TryComputeOffset(request.Page, PageSize, out _))
            return Result.Success(Array.Empty<UseView>());
        var rows = await Query(role, actor, request, asNoTracking: true).ToListAsync(token);
        if (request.Id != null && rows.Count == 0)
            return Result.Failure<UseView[]>(ProviderRequestErrors.NotFound, "Không tìm thấy đơn.");
        var now = clock.UtcNow;
        return Result.Success(rows.Select(b => View(b, request.Role, now)).ToArray());
    }

    private IQueryable<ServiceBooking> Query(UserRole role, long actor, ServiceOperations request, bool asNoTracking = false)
    {
        // A no-show stays reachable so the traveler can contest it and Staff can review it.
        var source = asNoTracking ? db.ServiceBookings.AsNoTracking() : db.ServiceBookings;
        var query = source.Include(b => b.Service).Where(b => b.Status == ServiceBooking.Confirmed
            || b.Status == ServiceBooking.Completed || (b.Status == ServiceBooking.NoShow && b.FulfilmentJson != null));
        if (role == UserRole.Traveler) query = query.Where(b => b.TravelerUserId == actor);
        if (role == UserRole.ServiceProvider) query = query.Where(b => b.RespondedByUserId == actor);
        if (role == UserRole.Staff) query = query.Where(b => b.NeedsReview);
        if (request.Id != null) return query.Where(b => b.Id == request.Id);
        var search = request.Search?.Trim().ToUpperInvariant().Replace("SR-", "");
        if (long.TryParse(search, out var code)) query = query.Where(b => b.Id == code);
        PaginationPolicy.TryComputeOffset(request.Page, PageSize, out var offset);
        return query.OrderBy(b => b.Id).Skip(offset).Take(PageSize);
    }

    private async Task<Result<UseView[]>> MutateAsync(ServiceOperations request, UserRole role, long actor, long id,
        CancellationToken ct)
    {
        db.ClearTrackedEntities();
        await locks.AcquireBookingAsync(id, ct);
        var change = request.Change!;
        var b = await Query(role, actor, request).SingleOrDefaultAsync(ct);
        if (b is null) return Result.Failure<UseView[]>(ProviderRequestErrors.NotFound, "Không tìm thấy đơn.");
        if (Convert.ToBase64String(b.RowVersion) != change.Version) return Conflict();
        var now = clock.UtcNow;
        if (role == UserRole.ServiceProvider && change.Action == "start"
            && b.Service.ServiceCategory == CommercialService.CategoryVehicle
            && !await ServiceCapacity.CanHandOverAsync(db, locks, b, now, ct))
            return Result.Failure<UseView[]>(ProviderRequestErrors.InvalidState,
                "Chưa đủ xe đã trả để bàn giao. Kiểm tra biên bản của lượt thuê trước rồi thử lại.");
        // Seating before the reserved time only when the table is free from now on (other parties may still sit there).
        if (change.Action == "seat" && now < b.StartAtUtc
            && await ServiceCapacity.CheckAsync(db, locks, b.Service, now, b.EndAtUtc, b.Quantity, ct, b.Id,
                requireSlots: false) != ServiceCapacityResult.Fits)
            return Result.Failure<UseView[]>(ProviderRequestErrors.InvalidState, "Chưa có bàn trống để nhận khách sớm.");
        if (!b.ApplyUse(request.Role, actor, now, change.Action, change.Note, change.Amount, change.Lines))
            return Result.Failure<UseView[]>(ProviderRequestErrors.InvalidInput,
                "Kiểm tra bước xử lý, số tiền, bảng kê và nội dung biên bản. Mã hoàn phải khác giao dịch trước.");
        db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(actor, "ServiceUse", ProviderRequestEvents.EntityType,
            b.Id, now, AuditOutcome.Success, afterData: System.Text.Json.JsonSerializer.Serialize(change)));
        var (title, body) = UseNotice(b, change);
        foreach (var party in new long?[] { b.TravelerUserId, b.RespondedByUserId }.Distinct())
            if (party.HasValue && party != actor)
                ProviderRequestEvents.Notify(db, party.Value, title, body, b.Id, now);
        await db.SaveChangesAsync(ct);
        return Result.Success(new[] { View(b, request.Role, now) });
    }

    private static UseView View(ServiceBooking b, string role, DateTimeOffset now) =>
        new(b.Id, b.Service.Name, Convert.ToBase64String(b.RowVersion), b.ReadUse(), b.Actions(role, now), b.Status,
            b.Service.ServiceCategory, b.StartAtUtc, b.EndAtUtc, b.TotalPrice, b.AmountPaid, b.RefundAmount, b.RefundSettled,
            b.ReadUse() is { Stage: "Active", LatePolicy: { } policy } ? b.LateFeeAt(policy, now) : 0);

    /// <summary>A notice that says what happened and what is expected next, without amounts beyond the booking's own.</summary>
    internal static (string Title, string Body) UseNotice(ServiceBooking b, UseChange change)
    {
        var code = $"SR-{b.Id}";
        var total = change.Amount + (change.Action == "finish" ? b.ReadUse()?.LateFee ?? 0 : 0);
        var amount = ProviderRequestEvents.Vnd(total);
        var due = ProviderRequestEvents.Vnd(b.ReadUse()?.Due ?? 0);
        return change.Action switch
        {
            "seat" => ("Đã nhận bàn", $"Nhà hàng ghi nhận bạn đã nhận bàn cho {code}."),
            "bill" => ("Có hóa đơn mới", $"Nhà hàng gửi hóa đơn {amount} VND cho {code}. Vui lòng kiểm tra và xác nhận hoặc báo sai lệch."),
            "noshow" => ("Ghi nhận khách không đến", $"Đơn {code} được ghi nhận là khách không đến. Nếu không đúng, bạn có thể phản đối trong 7 ngày."),
            "unserved" => ("Khách báo chưa được phục vụ", $"Khách báo chưa được phục vụ cho {code}. Nhân viên TripMate sẽ xử lý."),
            "finish" when total > 0 => ("Cần xác nhận biên bản trả", $"Biên bản trả của {code} có khoản {amount} VND. Vui lòng kiểm tra và xác nhận hoặc báo sai lệch."),
            "finish" => ("Cần xác nhận biên bản trả", $"Vui lòng kiểm tra và xác nhận biên bản trả của {code}."),
            "start" => ("Cần xác nhận bàn giao", $"Vui lòng xác nhận đã nhận dịch vụ và số tiền đã thu cho {code}."),
            "repay" => ("Cần xác nhận đã nhận tiền", $"Đối tác báo đã hoàn {amount} VND tiền bảo đảm cho {code}. Vui lòng kiểm tra tài khoản."),
            "agree" or "assess" when b.ReadUse() is { Stage: "Payment" } => ("Cần thanh toán phần còn lại", $"Đơn {code} còn {due} VND cần thanh toán tại chỗ. Đối tác xác nhận khi đã nhận đủ."),
            "paid" => ("Khách báo đã thanh toán", $"Khách báo đã trả {due} VND cho {code}. Vui lòng kiểm tra và xác nhận đã nhận."),
            "collect" or "collected" => ("Đã ghi nhận thanh toán", $"Khoản thanh toán tại chỗ của {code} đã được xác nhận."),
            "unpaid" when b.ReadUse() is { Issue: "Payment" } => ("Có tranh chấp thanh toán", $"Đối tác báo chưa nhận được tiền cho {code}. Nhân viên TripMate sẽ đối chiếu."),
            "unpaid" => ("Có kết luận thanh toán", $"Nhân viên TripMate kết luận khoản còn lại của {code} chưa được thanh toán."),
            "contest" => ("Khách phản đối ghi nhận vắng mặt", $"Khách phản đối việc {code} bị ghi nhận không đến. Nhân viên TripMate sẽ xử lý."),
            "uphold" or "overturn" => ("Có kết luận về ghi nhận vắng mặt", $"Nhân viên TripMate đã có kết luận cho {code}."),
            "dispute" or "escalate" or "complain" => ("Có tranh chấp dịch vụ", $"Đơn {code} đang chờ nhân viên TripMate xử lý."),
            "assess" or "verify" or "retry" or "resolve" => ("Có kết luận xử lý", $"Nhân viên TripMate đã có kết luận cho {code}. Vui lòng xem biên bản dịch vụ."),
            "agree" or "received" or "receive" => ("Khách đã xác nhận", $"Khách đã xác nhận biên bản dịch vụ {code}."),
            _ => ("Cập nhật dịch vụ", $"Đơn {code} có cập nhật mới. Vui lòng kiểm tra biên bản dịch vụ."),
        };
    }

    private static Result<UseView[]> Conflict() => Result.Failure<UseView[]>(ProviderRequestErrors.VersionConflict, "Đơn đã thay đổi. Hãy tải lại.");
}