using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.ServiceProviderRequests;

public sealed record ReviewServiceRefund(long BookingId, string Decision, string Version, string? Evidence)
    : IRequest<Result<bool>>;

public sealed class ReviewServiceRefundHandler(IApplicationDbContext db, ICurrentUserService current,
    IDateTimeProvider clock) : IRequestHandler<ReviewServiceRefund, Result<bool>>
{
    public async Task<Result<bool>> Handle(ReviewServiceRefund request, CancellationToken token)
    {
        var staff = request.Decision is "verified" or "retry";
        var role = staff ? UserRole.Staff : UserRole.Traveler;
        if (current.UserId is not long actor || current.Role != role.ToString()
            || !await db.Users.AnyAsync(u => u.Id == actor && u.Role == role
                && u.Status == AccountStatus.Active && !u.MustChangePassword, token))
            return Result.Failure<bool>(ProviderRequestErrors.Forbidden, "Tài khoản không có quyền đối soát.");
        if (request.Decision is not ("received" or "dispute" or "verified" or "retry")
            || (staff && (string.IsNullOrWhiteSpace(request.Evidence) || request.Evidence.Trim().Length < 5))
            || request.Evidence?.Length > 300)
            return Result.Failure<bool>(ProviderRequestErrors.InvalidInput, "Thông tin đối soát không hợp lệ.");

        var booking = await db.ServiceBookings.Include(b => b.Service).SingleOrDefaultAsync(
            b => b.Id == request.BookingId && (staff || b.TravelerUserId == actor), token);
        if (booking == null)
            return Result.Failure<bool>(ProviderRequestErrors.NotFound, "Không tìm thấy đơn.");
        var now = clock.UtcNow;
        var before = Snapshot(booking);
        if (string.IsNullOrEmpty(request.Version) || Convert.ToBase64String(booking.RowVersion) != request.Version
            || !booking.ReviewRefund(request.Decision, now)) return Conflict();

        db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(actor, "ServiceRefundReview", ProviderRequestEvents.EntityType,
            booking.Id, now, AuditOutcome.Success, beforeData: before,
            afterData: JsonSerializer.Serialize(new { request.Decision, request.Evidence, booking.RefundSettled, booking.RefundStatus })));
        var provider = booking.RespondedByUserId ?? await CommercialServiceBookingHandler.PaymentRecipientUserIdAsync(db, booking.Service, token);
        var message = request.Decision switch
        {
            "dispute" => "Khách báo chưa nhận đủ tiền. Cần đối soát trước khi chuyển thêm.",
            "retry" => "Đã xác minh giao dịch không thành công. Đối tác cần chuyển lại và cung cấp mã mới.",
            _ => booking.RefundStatus == ServiceBooking.RefundStatusCompleted
                ? "Đã xác nhận nhận đủ tiền hoàn." : "Đã xác nhận khoản chuyển trước. Vẫn còn tiền cần hoàn."
        };
        if (provider.HasValue)
            ProviderRequestEvents.Notify(db, provider.Value, "Đối soát hoàn tiền", $"SR-{booking.Id}. {message}", booking.Id, now);
        if (staff || request.Decision == "received")
            ProviderRequestEvents.Notify(db, booking.TravelerUserId, "Kết quả đối soát", $"SR-{booking.Id}. {message}", booking.Id, now);
        try
        {
            // SQL rowversion guards the audited change and its notifications in the same SaveChanges transaction.
            await db.SaveChangesAsync(token);
            return Result.Success(true);
        }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
    }

    private static string Snapshot(ServiceBooking b) => JsonSerializer.Serialize(new
        { b.RefundReference, b.RefundAmount, b.RefundReported, b.RefundSettled, b.RefundDisputedAt });

    private static Result<bool> Conflict() => Result.Failure<bool>(ProviderRequestErrors.VersionConflict,
        "Khoản hoàn đã thay đổi. Vui lòng tải lại để kiểm tra.");
}
