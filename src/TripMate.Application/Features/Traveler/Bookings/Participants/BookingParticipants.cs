using System.Text.Json;

using FluentValidation;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Bookings.Participants;

public static class BookingParticipantErrorCodes
{
    public const string AccessRequired = "booking_participant.access_required";
    public const string NotFound = "booking_participant.not_found";
    public const string EditClosed = "booking_participant.edit_closed";
    public const string InvalidInput = "booking_participant.invalid_input";
}

/// <summary>
/// Travellers fix a typo in a name, a new phone number or a document before departure. Editing
/// closes <see cref="EditCutoffBeforeDeparture"/> before departure so the operator's passenger
/// and insurance lists are final; a checked-in, cancelled, expired or completed booking is closed.
/// </summary>
public static class BookingParticipantEditPolicy
{
    public static readonly TimeSpan EditCutoffBeforeDeparture = TimeSpan.FromHours(24);

    public static DateTimeOffset EditDeadline(DateTimeOffset departureUtc) => departureUtc - EditCutoffBeforeDeparture;

    public static string? BlockingReason(Booking booking, DateTimeOffset nowUtc)
    {
        if (booking.Status == BookingStatus.Completed)
            return "Chuyến đi đã kết thúc nên thông tin hành khách chỉ còn để xem.";
        if (booking.Status is BookingStatus.Cancelled or BookingStatus.Interrupted)
            return "Đơn đã bị hủy nên không thể sửa thông tin hành khách.";
        if (booking.Status == BookingStatus.Expired)
            return "Đơn đã hết hạn thanh toán nên không thể sửa thông tin hành khách.";
        if (booking.Status is not (BookingStatus.PendingPayment or BookingStatus.DepositPaid or BookingStatus.Confirmed))
            return "Đơn không còn hiệu lực nên không thể sửa thông tin hành khách.";
        if (booking.Tickets.Any(ticket => ticket.Status == TicketStatus.Used))
            return "Đơn đã check-in nên không thể sửa thông tin hành khách.";
        if (nowUtc >= EditDeadline(booking.TourSchedule.StartAtUtc))
            return "Đã quá hạn sửa thông tin hành khách (24 giờ trước giờ khởi hành). Vui lòng liên hệ nhà điều hành.";
        return null;
    }
}

public sealed record GetMyBookingParticipantsQuery(long BookingId) : IRequest<Result<MyBookingParticipantsResponse>>;

public sealed record MyBookingParticipantsResponse(
    long BookingId,
    string BookingCode,
    string BookingStatus,
    bool CanEdit,
    string? EditBlockedReason,
    DateTimeOffset EditDeadlineUtc,
    IReadOnlyList<MyBookingParticipantDto> Participants);

public sealed record MyBookingParticipantDto(
    long ParticipantId,
    string FullName,
    string ParticipantType,
    string? PhoneNumber,
    string? Email,
    string? IdDocumentType,
    string? IdDocumentNumberMasked,
    string? Nationality,
    bool IsCancelled,
    DateTimeOffset? CancelledAtUtc);

public sealed class GetMyBookingParticipantsQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IPiiProtector piiProtector)
    : IRequestHandler<GetMyBookingParticipantsQuery, Result<MyBookingParticipantsResponse>>
{
    public async Task<Result<MyBookingParticipantsResponse>> Handle(
        GetMyBookingParticipantsQuery request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId || currentUser.Role != nameof(UserRole.Traveler))
            return Result.Failure<MyBookingParticipantsResponse>(
                BookingParticipantErrorCodes.AccessRequired, "An active Traveler account is required.");

        Booking? booking = await dbContext.Bookings.AsNoTracking()
            .Include(candidate => candidate.TourSchedule)
            .Include(candidate => candidate.Tickets)
            .Include(candidate => candidate.Participants)
            .SingleOrDefaultAsync(candidate => candidate.Id == request.BookingId
                && candidate.TravelerUserId == travelerId, cancellationToken);
        if (booking is null)
            return Result.Failure<MyBookingParticipantsResponse>(
                BookingParticipantErrorCodes.NotFound, "The booking could not be found.");

        string? blocked = BookingParticipantEditPolicy.BlockingReason(booking, clock.UtcNow);
        var participants = booking.Participants.OrderBy(participant => participant.Id)
            .Select(participant => new MyBookingParticipantDto(
                participant.Id,
                participant.FullName,
                participant.ParticipantType.ToString(),
                participant.PhoneNumber,
                participant.Email,
                participant.IdDocumentType?.ToString(),
                Mask(participant.IdDocumentNumber),
                participant.Nationality,
                participant.IsCancelled,
                participant.CancelledAtUtc))
            .ToList();

        return Result.Success(new MyBookingParticipantsResponse(
            booking.Id, booking.BookingCode, booking.Status.ToString(), blocked is null, blocked,
            BookingParticipantEditPolicy.EditDeadline(booking.TourSchedule.StartAtUtc), participants));
    }

    private string? Mask(string? protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
            return null;
        string plain;
        try
        {
            plain = piiProtector.Unprotect(protectedValue);
        }
        catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or FormatException)
        {
            return "••••";
        }

        return plain.Length <= 4 ? new string('•', plain.Length) : new string('•', plain.Length - 4) + plain[^4..];
    }
}

/// <param name="IdDocumentNumber">Null keeps the stored document number; empty clears it.</param>
public sealed record UpdateBookingParticipantCommand(
    long BookingId,
    long ParticipantId,
    string FullName,
    string? PhoneNumber,
    string? Email,
    BookingIdDocumentType? IdDocumentType,
    string? IdDocumentNumber,
    string? Nationality) : IRequest<Result<MyBookingParticipantDto>>;

public sealed class UpdateBookingParticipantCommandValidator : AbstractValidator<UpdateBookingParticipantCommand>
{
    public UpdateBookingParticipantCommandValidator()
    {
        RuleFor(command => command.BookingId).GreaterThan(0);
        RuleFor(command => command.ParticipantId).GreaterThan(0);
        RuleFor(command => command.FullName).NotEmpty().WithMessage("Họ tên hành khách là bắt buộc.")
            .MaximumLength(BookingParticipant.FullNameMaxLength);
        RuleFor(command => command.PhoneNumber).MaximumLength(BookingParticipant.PhoneNumberMaxLength);
        RuleFor(command => command.Email).MaximumLength(BookingParticipant.EmailMaxLength)
            .EmailAddress().When(command => !string.IsNullOrWhiteSpace(command.Email))
            .WithMessage("Email không hợp lệ.");
        RuleFor(command => command.IdDocumentType).IsInEnum().When(command => command.IdDocumentType.HasValue);
        RuleFor(command => command.IdDocumentNumber).MaximumLength(BookingParticipant.IdDocumentNumberMaxLength);
        RuleFor(command => command.Nationality).Length(BookingParticipant.NationalityLength)
            .When(command => !string.IsNullOrWhiteSpace(command.Nationality))
            .WithMessage("Quốc tịch dùng mã 3 ký tự, ví dụ VNM.");
    }
}

public sealed class UpdateBookingParticipantCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IPiiProtector piiProtector)
    : IRequestHandler<UpdateBookingParticipantCommand, Result<MyBookingParticipantDto>>
{
    public async Task<Result<MyBookingParticipantDto>> Handle(
        UpdateBookingParticipantCommand request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId || currentUser.Role != nameof(UserRole.Traveler))
            return Result.Failure<MyBookingParticipantDto>(
                BookingParticipantErrorCodes.AccessRequired, "An active Traveler account is required.");

        var validation = new UpdateBookingParticipantCommandValidator().Validate(request);
        if (!validation.IsValid)
            return Result.Failure<MyBookingParticipantDto>(
                BookingParticipantErrorCodes.InvalidInput, validation.Errors[0].ErrorMessage);

        return await dbContext.ExecuteInSerializableTransactionAsync(async token =>
        {
            Booking? booking = await dbContext.Bookings
                .Include(candidate => candidate.TourSchedule).ThenInclude(schedule => schedule.Tour)
                .Include(candidate => candidate.Tickets)
                .Include(candidate => candidate.Participants)
                .SingleOrDefaultAsync(candidate => candidate.Id == request.BookingId
                    && candidate.TravelerUserId == travelerId, token);
            BookingParticipant? participant = booking?.Participants
                .SingleOrDefault(candidate => candidate.Id == request.ParticipantId);
            if (booking is null || participant is null)
                return Result.Failure<MyBookingParticipantDto>(
                    BookingParticipantErrorCodes.NotFound, "The participant could not be found.");
            if (participant.IsCancelled)
                return Result.Failure<MyBookingParticipantDto>(
                    BookingParticipantErrorCodes.EditClosed, "Hành khách này đã được hủy khỏi đơn.");

            DateTimeOffset now = clock.UtcNow;
            string? blocked = BookingParticipantEditPolicy.BlockingReason(booking, now);
            if (blocked is not null)
                return Result.Failure<MyBookingParticipantDto>(BookingParticipantErrorCodes.EditClosed, blocked);

            var before = new
            {
                participant.FullName,
                participant.PhoneNumber,
                participant.Email,
                IdDocumentType = participant.IdDocumentType?.ToString(),
                participant.Nationality,
            };
            bool replaceDocument = request.IdDocumentNumber is not null;
            string? protectedDocument = string.IsNullOrWhiteSpace(request.IdDocumentNumber)
                ? null
                : piiProtector.Protect(request.IdDocumentNumber.Trim());
            participant.UpdateDetails(request.FullName, request.PhoneNumber, request.Email, request.IdDocumentType,
                protectedDocument, replaceDocument, request.Nationality);

            // The document number never reaches the audit log (BR-33); only the fact it changed.
            dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(travelerId,
                AuditActionTypes.BookingParticipantUpdated, AuditEntityTypes.Booking, booking.Id, now,
                AuditOutcome.Success, $"Participant {participant.Id} updated by the Traveler.",
                beforeData: JsonSerializer.Serialize(before),
                afterData: JsonSerializer.Serialize(new
                {
                    participant.FullName,
                    participant.PhoneNumber,
                    participant.Email,
                    IdDocumentType = participant.IdDocumentType?.ToString(),
                    participant.Nationality,
                    IdDocumentChanged = replaceDocument,
                })));
            if (booking.TourSchedule.Tour is { OperatorUserId: > 0 } tour)
            {
                string body = $"Du khách đã cập nhật thông tin hành khách {participant.FullName} trong đơn "
                    + $"{booking.BookingCode} ({tour.Title}). Vui lòng kiểm tra lại danh sách đoàn.";
                dbContext.Notifications.Add(new Notification
                {
                    UserId = tour.OperatorUserId,
                    Channel = NotificationChannel.InApp,
                    Type = Notification.BookingParticipantUpdatedType,
                    Title = "Thông tin hành khách đã thay đổi",
                    Body = body.Length > 1000 ? body[..997] + "..." : body,
                    RelatedEntityType = Notification.BookingRelatedEntityType,
                    RelatedEntityId = booking.Id,
                    Status = NotificationStatus.Pending,
                    CreatedAtUtc = now,
                });
            }

            await dbContext.SaveChangesAsync(token);
            return Result.Success(new MyBookingParticipantDto(participant.Id, participant.FullName,
                participant.ParticipantType.ToString(), participant.PhoneNumber, participant.Email,
                participant.IdDocumentType?.ToString(),
                participant.IdDocumentNumber is null ? null : "••••", participant.Nationality, false, null));
        }, cancellationToken);
    }
}