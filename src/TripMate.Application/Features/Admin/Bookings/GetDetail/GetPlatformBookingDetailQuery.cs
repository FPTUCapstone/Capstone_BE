using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.Bookings.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Admin.Bookings.GetDetail;

public sealed record GetPlatformBookingDetailQuery(long BookingId)
    : IRequest<Result<PlatformBookingDetailDto>>;

public sealed record PlatformBookingDetailDto(
    long BookingId,
    string BookingCode,
    string Status,
    string PaymentStatus,
    string PaymentFlow,
    int Quantity,
    decimal GrossAmount,
    decimal DiscountAmount,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal BalanceAmount,
    DateTimeOffset BookedAtUtc,
    DateTimeOffset? PaymentExpiresAtUtc,
    DateTimeOffset? CancelledAtUtc,
    string? CancelReason,
    PlatformBookingTravelerDetailDto Traveler,
    PlatformBookingTourDetailDto Tour,
    IReadOnlyList<PlatformBookingParticipantDto> Participants,
    IReadOnlyList<PlatformBookingTransactionDto> Transactions,
    IReadOnlyList<PlatformBookingRefundDto> Refunds);

public sealed record PlatformBookingTravelerDetailDto(
    long UserId,
    string FullName,
    string? Email,
    string? PhoneNumber);

public sealed record PlatformBookingTourDetailDto(
    long TourId,
    string Title,
    long OperatorUserId,
    string OperatorName,
    long ScheduleId,
    DateTimeOffset StartAtUtc,
    DateTimeOffset EndAtUtc);

public sealed record PlatformBookingParticipantDto(
    long ParticipantId,
    string FullName,
    string ParticipantType,
    string? Email,
    string? PhoneNumber);

public sealed record PlatformBookingTransactionDto(
    long TransactionId,
    string Gateway,
    string InstallmentType,
    decimal Amount,
    string Currency,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? SucceededAtUtc);

public sealed record PlatformBookingRefundDto(
    long RefundId,
    string Source,
    string Status,
    decimal Amount,
    string? Reason,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset? ProcessedAtUtc);

public sealed class GetPlatformBookingDetailQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService)
    : IRequestHandler<GetPlatformBookingDetailQuery, Result<PlatformBookingDetailDto>>
{
    public async Task<Result<PlatformBookingDetailDto>> Handle(
        GetPlatformBookingDetailQuery request,
        CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is null || currentUserService.Role != nameof(UserRole.Staff))
        {
            return Result.Failure<PlatformBookingDetailDto>(
                PlatformBookingErrorCodes.Forbidden,
                "You do not have permission to access this function.");
        }

        if (request.BookingId <= 0)
        {
            return Result.Failure<PlatformBookingDetailDto>(
                PlatformBookingErrorCodes.NotFound,
                "Booking was not found.");
        }

        var row = await (
            from booking in dbContext.Bookings.AsNoTracking()
            join traveler in dbContext.Users.AsNoTracking() on booking.TravelerUserId equals traveler.Id
            where booking.Id == request.BookingId
            select new
            {
                booking.Id,
                booking.BookingCode,
                booking.Status,
                booking.PaymentStatus,
                booking.PaymentFlow,
                booking.Quantity,
                GrossAmount = booking.TotalAmount + booking.DiscountAmount,
                booking.DiscountAmount,
                booking.TotalAmount,
                booking.PaidAmount,
                booking.BalanceAmount,
                booking.BookedAtUtc,
                booking.PaymentExpiresAtUtc,
                booking.CancelledAtUtc,
                booking.CancelReason,
                TravelerId = traveler.Id,
                TravelerName = traveler.FullName,
                TravelerEmail = traveler.Email,
                TravelerPhone = traveler.PhoneNumber,
                TourId = booking.TourSchedule.Tour.Id,
                TourTitle = booking.TourSchedule.Tour.Title,
                OperatorUserId = booking.TourSchedule.Tour.OperatorUserId,
                OperatorName = booking.TourSchedule.Tour.OperatorProfile.CompanyName,
                ScheduleId = booking.TourSchedule.Id,
                booking.TourSchedule.StartAtUtc,
                booking.TourSchedule.EndAtUtc,
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            return Result.Failure<PlatformBookingDetailDto>(
                PlatformBookingErrorCodes.NotFound,
                "Booking was not found.");
        }

        var participants = await dbContext.BookingParticipants.AsNoTracking()
            .Where(p => p.BookingId == row.Id)
            .OrderBy(p => p.Id)
            .Select(p => new PlatformBookingParticipantDto(
                p.Id,
                p.FullName,
                p.ParticipantType.ToString(),
                p.Email,
                p.PhoneNumber))
            .ToListAsync(cancellationToken);

        var transactions = await dbContext.PaymentTransactions.AsNoTracking()
            .Where(t => t.BookingId == row.Id)
            .OrderByDescending(t => t.CreatedAtUtc)
            .ThenByDescending(t => t.Id)
            .Select(t => new PlatformBookingTransactionDto(
                t.Id,
                t.Gateway.ToString(),
                t.InstallmentType.ToString(),
                t.Amount,
                t.Currency,
                t.Status.ToString(),
                t.CreatedAtUtc,
                t.SucceededAtUtc))
            .ToListAsync(cancellationToken);

        var refunds = await dbContext.Refunds.AsNoTracking()
            .Where(r => r.BookingId == row.Id)
            .OrderByDescending(r => r.RequestedAtUtc)
            .ThenByDescending(r => r.Id)
            .Select(r => new PlatformBookingRefundDto(
                r.Id,
                r.Source.ToString(),
                r.Status.ToString(),
                r.Amount,
                r.Reason,
                r.RequestedAtUtc,
                r.ProcessedAtUtc))
            .ToListAsync(cancellationToken);

        return Result.Success(new PlatformBookingDetailDto(
            row.Id,
            row.BookingCode,
            row.Status.ToString(),
            row.PaymentStatus.ToString(),
            row.PaymentFlow.ToString(),
            row.Quantity,
            row.GrossAmount,
            row.DiscountAmount,
            row.TotalAmount,
            row.PaidAmount,
            row.BalanceAmount,
            row.BookedAtUtc,
            row.PaymentExpiresAtUtc,
            row.CancelledAtUtc,
            row.CancelReason,
            new PlatformBookingTravelerDetailDto(row.TravelerId, row.TravelerName, row.TravelerEmail, row.TravelerPhone),
            new PlatformBookingTourDetailDto(row.TourId, row.TourTitle, row.OperatorUserId, row.OperatorName, row.ScheduleId, row.StartAtUtc, row.EndAtUtc),
            participants,
            transactions,
            refunds));
    }
}
