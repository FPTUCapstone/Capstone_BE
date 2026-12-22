using System.Security.Cryptography;
using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Bookings.DirectRefunds.Overdue;
using TripMate.Application.Features.Operator.CommissionStatements;
using TripMate.Application.Features.Tours.Shared;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Application.Features.Traveler.Bookings.Contracts;
using TripMate.Application.Features.Traveler.Bookings.Expiry;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Bookings.Create;

public sealed class CreateTourBookingCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    PendingBookingExpiryProcessor expiryProcessor,
    TourBookingOptions options,
    IPiiProtector piiProtector)
    : IRequestHandler<CreateTourBookingCommand, Result<CreateTourBookingResponse>>
{
    // Mirrors CreateTourPackageCommandHandler: concurrent duplicates all read "no operation yet"
    // under SERIALIZABLE and then collide on the (traveler, key) unique index, or the booking_code
    // unique index, or are chosen as deadlock victims. Re-running lets the loser find the winner's
    // committed operation and replay it instead of failing.
    private const int MaxAttempts = 5;

    public async Task<Result<CreateTourBookingResponse>> Handle(
        CreateTourBookingCommand request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId || currentUser.Role != nameof(UserRole.Traveler))
            return AccessDenied();
        if (request.IdempotencyKey == Guid.Empty)
            return Result.Failure<CreateTourBookingResponse>(
                TourBookingErrorCodes.IdempotencyKeyRequired, "An Idempotency-Key is required to create a booking.");
        if (request.Participants is null || request.Participants.Count == 0)
            return Result.Failure<CreateTourBookingResponse>(
                TourBookingErrorCodes.ParticipantsRequired, "At least one participant is required.");
        if (!long.TryParse(request.TourScheduleId, out var scheduleId) || scheduleId <= 0)
            return Result.Failure<CreateTourBookingResponse>(
                TourBookingErrorCodes.ScheduleNotFound, "The selected tour departure was not found.");

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await CreateAttemptAsync(request, travelerId, scheduleId, cancellationToken);
            }
            catch (Exception exception) when (attempt < MaxAttempts
                && (exception is DbUpdateException || dbContext.IsDeadlock(exception)))
            {
                dbContext.ClearTrackedEntities();
            }
        }
    }

    private async Task<Result<CreateTourBookingResponse>> CreateAttemptAsync(
        CreateTourBookingCommand request, long travelerId, long scheduleId, CancellationToken cancellationToken)
    {
        return await dbContext.ExecuteInSerializableTransactionAsync(async transactionCancellationToken =>
        {
            var isActiveTraveler = await dbContext.Users.AsNoTracking().AnyAsync(user =>
                user.Id == travelerId && user.Role == UserRole.Traveler && user.Status == AccountStatus.Active,
                transactionCancellationToken);
            if (!isActiveTraveler) return AccessDenied();

            var now = clock.UtcNow;
            var fingerprint = ComputeFingerprint(request);
            var existingOperation = await dbContext.TourBookingCreateOperations
                .Include(operation => operation.Booking)
                .SingleOrDefaultAsync(operation =>
                    operation.TravelerUserId == travelerId && operation.IdempotencyKey == request.IdempotencyKey,
                    transactionCancellationToken);
            if (existingOperation is not null)
                return ReplayExisting(existingOperation, fingerprint);

            var schedule = await dbContext.TourSchedules
                .Include(scheduleEntity => scheduleEntity.Tour)
                .SingleOrDefaultAsync(scheduleEntity => scheduleEntity.Id == scheduleId, transactionCancellationToken);
            if (schedule is null
                || !await TourVisibility.IsPublicAsync(dbContext.Tours, schedule.TourId, now, transactionCancellationToken))
                return Result.Failure<CreateTourBookingResponse>(
                    TourBookingErrorCodes.ScheduleNotFound, "The selected tour departure was not found.");
            if (schedule.Status == TourScheduleStatus.Scheduled && schedule.IsWithinBookingCutoff(now))
                return Result.Failure<CreateTourBookingResponse>(
                    TourBookingErrorCodes.BookingCutoffReached,
                    "Bookings for this departure are closed. Bookings close 72 hours before departure.");
            if (!schedule.IsOpenForBooking(now))
                return Result.Failure<CreateTourBookingResponse>(
                    TourBookingErrorCodes.ScheduleNotOpen, "This tour departure is no longer open for booking.");
            if (await OverdueRefundTransfers.HasUnsettledAsync(dbContext, schedule.Tour.OperatorUserId, now, transactionCancellationToken)
                || await DirectCommissionAccess.HasOverdueAsync(dbContext, schedule.Tour.OperatorUserId, now, transactionCancellationToken))
                return Result.Failure<CreateTourBookingResponse>(
                    TourBookingErrorCodes.OperatorBookingsSuspended,
                    "This tour operator is temporarily not accepting new bookings.");

            // UC-70 bookability: the same canonical timeline policy that payment-time
            // materialization uses must accept the tour template before any mutation, so a
            // paid booking can always become a navigable BookedTour itinerary.
            List<BookedTourStopInput> templateStops = await dbContext.TourItineraryItems
                .Where(stop => stop.TourId == schedule.TourId)
                .Select(stop => new BookedTourStopInput(
                    stop.DayNo, stop.SequenceNo, stop.PoiId,
                    stop.PlannedTime, stop.StayDurationMinutes, stop.Notes))
                .ToListAsync(transactionCancellationToken);
            if (BookedTourItineraryTimeline.Plan(
                    templateStops, schedule.Tour.TimeZoneId,
                    schedule.StartAtUtc, schedule.EndAtUtc).Stops is null)
                return Result.Failure<CreateTourBookingResponse>(
                    TourBookingErrorCodes.TourItineraryNotBookable,
                    "The tour program is not fully scheduled yet; this departure cannot be booked.");

            // Reject an invalid commercial itinerary before housekeeping mutates any existing
            // booking or releases its capacity. Valid requests still expire stale holds before
            // capacity and unpaid-booking checks below.
            await expiryProcessor.ExpireDueBookingsForTravelerInCurrentTransactionAsync(
                travelerId, transactionCancellationToken);

            var unpaidCount = await dbContext.Bookings.AsNoTracking().CountAsync(booking =>
                booking.TravelerUserId == travelerId && booking.Status == BookingStatus.PendingPayment,
                transactionCancellationToken);
            if (unpaidCount >= options.MaxUnpaidBookingsPerTraveler)
                return Result.Failure<CreateTourBookingResponse>(
                    TourBookingErrorCodes.TooManyUnpaidBookings,
                    "You have too many pending bookings; complete payment or cancel one to proceed.");

            if (request.Participants.Count > schedule.RemainingCapacity)
                return Result.Failure<CreateTourBookingResponse>(
                    TourBookingErrorCodes.InsufficientCapacity,
                    $"Only {schedule.RemainingCapacity} slot(s) remain for this departure.");

            Voucher? voucher = null;
            if (!string.IsNullOrWhiteSpace(request.VoucherCode))
            {
                var normalizedCode = request.VoucherCode.Trim().ToUpperInvariant();
                voucher = await dbContext.Vouchers.Include(v => v.ApplicableTours)
                    .SingleOrDefaultAsync(v => v.Code == normalizedCode, transactionCancellationToken);
                if (voucher is null)
                    return Result.Failure<CreateTourBookingResponse>(
                        TourBookingErrorCodes.VoucherNotFound, "The voucher code was not found.");
            }

            var redemptionCount = voucher is null
                ? 0
                : await dbContext.VoucherRedemptions.AsNoTracking().Include(r => r.Booking)
                    .CountAsync(r => r.VoucherId == voucher.Id && r.Booking.TravelerUserId == travelerId &&
                        r.Booking.Status != BookingStatus.Expired &&
                        (r.Booking.Status != BookingStatus.Cancelled || r.Booking.PaymentStatus != PaymentStatus.Unpaid),
                        transactionCancellationToken);

            var participantTypes = request.Participants.Select(participant => participant.ParticipantType).ToList();
            var pricing = TourBookingPricingCalculator.Calculate(
                schedule, schedule.Tour.BasePrice, participantTypes, voucher, schedule.TourId, redemptionCount, now);
            if (pricing.IsFailure)
                return Result.Failure<CreateTourBookingResponse>(pricing.ErrorCode!, pricing.ErrorMessage!);

            var depositQuote = TourBookingDepositCalculator.Evaluate(
                schedule.Tour, schedule, pricing.Value.TotalAmount, now);
            if (request.PaymentPlan == BookingPaymentPlan.Deposit && !depositQuote.DepositEligible)
                return Result.Failure<CreateTourBookingResponse>(
                    TourBookingErrorCodes.DepositNotEligible,
                    "Deposit payment is not available for this departure; please pay the full amount.");

            var contractVersionId = await BookingContractTerms.ReadVersionAsync(
                dbContext, schedule.Tour.OperatorUserId, transactionCancellationToken);
            var contract = contractVersionId is long versionId
                ? BookingContractTerms.Create(versionId, schedule, request.PaymentPlan, pricing.Value, depositQuote)
                : null;
            if (contract is not null && !contract.Matches(request.ContractAcceptanceToken, travelerId, piiProtector))
                return Result.Failure<CreateTourBookingResponse>(
                    BookingContractTerms.AcceptanceRequired, "Review and accept the current tour contract.");

            var paymentExpiresAtUtc = TourBookingDepositCalculator.ComputeInitialPaymentExpiresAt(
                now,
                options.PaymentExpiry,
                schedule.BookingCutoffAtUtc,
                request.PaymentPlan,
                depositQuote.BalanceDueAtUtc);
            if (paymentExpiresAtUtc <= now)
                return Result.Failure<CreateTourBookingResponse>(
                    TourBookingErrorCodes.BookingCutoffReached,
                    "Bookings for this departure are closed. Bookings close 72 hours before departure.");

            // Booking codes are unique document numbers. Their sequence must be derived from
            // the code prefix, rather than BookedAtUtc: financial/test backfills may correct a
            // booking timestamp without changing its already-issued document number.
            var bookingCodePrefix = $"BK-{now.ToUniversalTime():yyyyMMdd}-";
            var existingDailyCodes = await dbContext.Bookings.AsNoTracking()
                .Where(booking => booking.BookingCode.StartsWith(bookingCodePrefix))
                .Select(booking => booking.BookingCode)
                .ToListAsync(transactionCancellationToken);
            var dailySequence = existingDailyCodes
                .Select(code => int.TryParse(code[bookingCodePrefix.Length..], out var sequence) ? sequence : 0)
                .DefaultIfEmpty(0)
                .Max() + 1;
            var bookingCode = Booking.GenerateCode(now, dailySequence);

            // BR-33: the document number is PII and must be encrypted before it reaches the entity;
            // nothing downstream of this point ever sees or persists the plaintext.
            var participants = request.Participants.Select(participant => BookingParticipant.Create(
                participant.FullName, participant.ParticipantType, participant.PhoneNumber, participant.Email,
                participant.IdDocumentType,
                string.IsNullOrWhiteSpace(participant.IdDocumentNumber)
                    ? null
                    : piiProtector.Protect(participant.IdDocumentNumber),
                participant.Nationality)).ToList();
            // BR-158: each seat keeps its own list price so a later partial cancellation can
            // release exactly that participant's share of the paid amount.
            foreach (var participant in participants)
                participant.SetListPrice(schedule.GetEffectivePrice(participant.ParticipantType, schedule.Tour.BasePrice));

            var effectiveAdultPrice = schedule.GetEffectivePrice(ParticipantType.Adult, schedule.Tour.BasePrice);
            var booking = Booking.Create(bookingCode, travelerId, scheduleId, voucher?.Id, effectiveAdultPrice,
                pricing.Value.DiscountAmount, pricing.Value.TotalAmount, participants, now,
                paymentExpiresAtUtc);
            if (request.PaymentPlan == BookingPaymentPlan.Deposit)
            {
                booking.ConfigureDepositPlan(
                    depositQuote.DepositPercent!.Value,
                    depositQuote.DepositAmount!.Value,
                    depositQuote.BalanceAmount,
                    depositQuote.BalanceDueAtUtc!.Value);
            }

            var hasReadyChannel = await dbContext.OperatorPaymentChannels
                .AnyAsync(c => c.TourOperatorUserId == schedule.Tour.OperatorUserId
                             && c.Status == OperatorPaymentChannel.StatusReady,
                    transactionCancellationToken);
            if (hasReadyChannel)
                booking.StampPaymentFlow(PaymentFlow.OperatorDirect);

            schedule.ReserveCapacity(participants.Count);
            dbContext.Bookings.Add(booking);
            if (contract is not null)
                dbContext.BookingContractAcceptances.Add(BookingContractAcceptance.Create(
                    booking, contractVersionId!.Value, travelerId, now, contract.Serialize()));
            if (voucher is not null && pricing.Value.DiscountAmount > 0)
            {
                voucher.IncrementUsage();
                dbContext.VoucherRedemptions.Add(VoucherRedemption.Create(voucher, booking, pricing.Value.DiscountAmount, now));
            }

            dbContext.TourBookingCreateOperations.Add(
                TourBookingCreateOperation.Create(travelerId, request.IdempotencyKey, fingerprint, booking, now));
            await dbContext.SaveChangesAsync(transactionCancellationToken);

            return Result.Success(ToResponse(booking, isReplay: false));
        }, cancellationToken);
    }

    private static Result<CreateTourBookingResponse> ReplayExisting(
        TourBookingCreateOperation existingOperation, string fingerprint)
    {
        if (!string.Equals(existingOperation.PayloadFingerprint, fingerprint, StringComparison.Ordinal))
            return Result.Failure<CreateTourBookingResponse>(
                TourBookingErrorCodes.IdempotencyKeyPayloadMismatch,
                "The Idempotency-Key was already used with different request data.");

        if (existingOperation.Booking is null)
            return Result.Failure<CreateTourBookingResponse>(
                TourBookingErrorCodes.IdempotencyKeyPayloadMismatch, "The previous create request did not complete.");

        return Result.Success(ToResponse(existingOperation.Booking, isReplay: true));
    }

    private static CreateTourBookingResponse ToResponse(Booking booking, bool isReplay) => new(
        booking.Id.ToString(),
        booking.BookingCode,
        booking.Status.ToString(),
        booking.TourScheduleId.ToString(),
        "VND",
        booking.SubtotalAmount,
        booking.DiscountAmount,
        booking.TotalAmount,
        booking.PaymentExpiresAtUtc ?? booking.BookedAtUtc,
        booking.BookedAtUtc,
        PaymentPlan: booking.PaymentPlan.ToString(),
        AmountDueNow: booking.PaymentPlan == BookingPaymentPlan.Deposit && booking.DepositAmount.HasValue
            ? booking.DepositAmount.Value
            : booking.TotalAmount,
        DepositAmount: booking.DepositAmount,
        BalanceAmount: booking.BalanceAmount,
        PaidAmount: booking.PaidAmount,
        BalanceDueAtUtc: booking.BalanceDueAtUtc)
    { IsReplay = isReplay };

    private static string ComputeFingerprint(CreateTourBookingCommand request)
    {
        byte[] canonicalPayload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.TourScheduleId,
            request.PaymentPlan,
            Participants = request.Participants.Select(participant => new
            {
                FullName = participant.FullName.Trim(),
                participant.ParticipantType,
                PhoneNumber = participant.PhoneNumber?.Trim(),
                Email = participant.Email?.Trim(),
                participant.IdDocumentType,
                IdDocumentNumber = participant.IdDocumentNumber?.Trim(),
                Nationality = participant.Nationality?.Trim().ToUpperInvariant(),
            }),
            VoucherCode = request.VoucherCode?.Trim().ToUpperInvariant(),
        });
        if (request.ContractAcceptanceToken is not null)
            canonicalPayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Booking = Convert.ToHexString(SHA256.HashData(canonicalPayload)),
                request.ContractAcceptanceToken
            });

        return Convert.ToHexString(SHA256.HashData(canonicalPayload));
    }

    private static Result<CreateTourBookingResponse> AccessDenied() =>
        Result.Failure<CreateTourBookingResponse>(
            TourBookingErrorCodes.AccessRequired, "An active Traveler account is required.");
}