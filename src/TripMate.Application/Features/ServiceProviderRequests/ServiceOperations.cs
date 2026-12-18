using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.ServiceProviderRequests;

public sealed record UseChange(string Version, string Action, string? Note, decimal Amount);
public sealed record UseView(long Id, string Name, string Version, ServiceUse? State, string[] Actions);
public sealed record ServiceOperations(string Role, long? Id, UseChange? Change) : IRequest<Result<UseView[]>>;

public sealed class ServiceOperationsHandler(IApplicationDbContext db, ICurrentUserService current, IDateTimeProvider clock)
    : IRequestHandler<ServiceOperations, Result<UseView[]>>
{
    public async Task<Result<UseView[]>> Handle(ServiceOperations request, CancellationToken token)
    {
        var role = request.Role switch { "traveler" => UserRole.Traveler, "provider" => UserRole.ServiceProvider, _ => UserRole.Staff };
        if (current.UserId is not long actor || current.Role != role.ToString()
            || !await db.Users.AnyAsync(u => u.Id == actor && u.Role == role && u.Status == AccountStatus.Active && !u.MustChangePassword, token))
            return Result.Failure<UseView[]>(ProviderRequestErrors.Forbidden, "Tài khoản không có quyền thao tác.");
        var query = db.ServiceBookings.Include(b => b.Service).Where(b => b.Status == ServiceBooking.Confirmed || b.Status == ServiceBooking.Completed);
        if (role == UserRole.Traveler) query = query.Where(b => b.TravelerUserId == actor);
        if (role == UserRole.ServiceProvider) query = query.Where(b => b.RespondedByUserId == actor);
        if (role == UserRole.Staff) query = query.Where(b => b.NeedsReview);
        if (request.Id != null) query = query.Where(b => b.Id == request.Id);
        var rows = await query.OrderBy(b => b.Id).Take(100).ToListAsync(token);
        if (request.Id != null && rows.Count == 0)
            return Result.Failure<UseView[]>(ProviderRequestErrors.NotFound, "Không tìm thấy đơn.");
        var now = clock.UtcNow;
        if (request.Change is { } change && request.Id.HasValue)
        {
            var b = rows.Single();
            if (Convert.ToBase64String(b.RowVersion) != change.Version) return Conflict();
            if (!b.ApplyUse(request.Role, actor, now, change.Action, change.Note, change.Amount))
                return Result.Failure<UseView[]>(ProviderRequestErrors.InvalidInput, "Kiểm tra bước xử lý, số tiền và nội dung biên bản. Mã hoàn phải khác giao dịch trước.");
            db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(actor, "ServiceUse", ProviderRequestEvents.EntityType,
                b.Id, now, AuditOutcome.Success, afterData: System.Text.Json.JsonSerializer.Serialize(change)));
            foreach (var id in new long?[] { b.TravelerUserId, b.RespondedByUserId }.Distinct())
                if (id.HasValue && id != actor)
                    ProviderRequestEvents.Notify(db, id.Value, "Cập nhật dịch vụ", $"Đơn SR-{b.Id} có cập nhật mới. Vui lòng kiểm tra biên bản dịch vụ.", b.Id, now);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
        }
        return Result.Success(rows.Select(b => new UseView(b.Id, b.Service.Name, Convert.ToBase64String(b.RowVersion),
            b.ReadUse(), b.Actions(request.Role, now))).ToArray());
    }

    private static Result<UseView[]> Conflict() => Result.Failure<UseView[]>(ProviderRequestErrors.VersionConflict, "Đơn đã thay đổi. Hãy tải lại.");
}