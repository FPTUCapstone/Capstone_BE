using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Bookings.DirectRefunds.Overdue;
using TripMate.Application.Features.Operator.CommissionStatements;
using TripMate.Application.Features.Tours.Shared;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Application.Features.Traveler.Bookings.Contracts;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Bookings.Quote;

public sealed class QuoteTourBookingQueryHandler(
    IApplicationDbContext dbContext, ICurrentUserService currentUser, IDateTimeProvider clock,
    IPiiProtector? contractProtector = null)
    : IRequestHandler<QuoteTourBookingQuery, Result<QuoteTourBookingResponse>>
{
    public async Task<Result<QuoteTourBookingResponse>> Handle(
        QuoteTourBookingQuery request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId || currentUser.Role != nameof(UserRole.Traveler))
            return AccessDenied();

        var isActiveTraveler = await dbContext.Users.AsNoTracking().AnyAsync(user =>
            user.Id == travelerId && user.Role == UserRole.Traveler && user.Status == AccountStatus.Active,
            cancellationToken);
        if (!isActiveTraveler) return AccessDenied();

        if (!long.TryParse(request.TourScheduleId, out var scheduleId) || scheduleId <= 0)
            return Result.Failure<QuoteTourBookingResponse>(
                TourBookingErrorCodes.ScheduleNotFound, "The selected tour departure was not found.");

        var now = clock.UtcNow;
        var schedule = await dbContext.TourSchedules.AsNoTracking()
            .Include(scheduleEntity => scheduleEntity.Tour)
            .FirstOrDefaultAsync(scheduleEntity => scheduleEntity.Id == scheduleId, cancellationToken);
        if (schedule is null
            || !await TourVisibility.IsPublicAsync(dbContext.Tours, schedule.TourId, now, cancellationToken))
            return Result.Failure<QuoteTourBookingResponse>(
                TourBookingErrorCodes.ScheduleNotFound, "The selected tour departure was not found.");

        if (schedule.Status == TourScheduleStatus.Scheduled && schedule.IsWithinBookingCutoff(now))
            return Result.Failure<QuoteTourBookingResponse>(
                TourBookingErrorCodes.BookingCutoffReached,
                "Bookings for this departure are closed. Bookings close 72 hours before departure.");

        if (!schedule.IsOpenForBooking(now))
            return Result.Failure<QuoteTourBookingResponse>(
                TourBookingErrorCodes.ScheduleNotOpen, "This tour departure is no longer open for booking.");
        if (await OverdueRefundTransfers.HasUnsettledAsync(dbContext, schedule.Tour.OperatorUserId, now, cancellationToken)
            || await DirectCommissionAccess.HasOverdueAsync(dbContext, schedule.Tour.OperatorUserId, now, cancellationToken))
            return Result.Failure<QuoteTourBookingResponse>(
                TourBookingErrorCodes.OperatorBookingsSuspended,
                "This tour operator is temporarily not accepting new bookings.");

        var participantTypes = ExpandParticipantTypes(request.ParticipantCounts);
        if (participantTypes.Count == 0)
            return Result.Failure<QuoteTourBookingResponse>(
                TourBookingErrorCodes.ParticipantsRequired, "At least one participant is required.");

        if (participantTypes.Count > schedule.RemainingCapacity)
            return Result.Failure<QuoteTourBookingResponse>(
                TourBookingErrorCodes.InsufficientCapacity,
                $"Only {schedule.RemainingCapacity} slot(s) remain for this departure.");

        Voucher? voucher = null;
        if (!string.IsNullOrWhiteSpace(request.VoucherCode))
        {
            var normalizedCode = request.VoucherCode.Trim().ToUpperInvariant();
            voucher = await dbContext.Vouchers.AsNoTracking()
                .Include(v => v.ApplicableTours)
                .FirstOrDefaultAsync(v => v.Code == normalizedCode, cancellationToken);
            if (voucher is null)
                return Result.Failure<QuoteTourBookingResponse>(
                    TourBookingErrorCodes.VoucherNotFound, "The voucher code was not found.");
        }

        var redemptionCount = voucher is null
            ? 0
            : await dbContext.VoucherRedemptions.AsNoTracking()
                .Include(redemption => redemption.Booking)
                .CountAsync(redemption => redemption.VoucherId == voucher.Id &&
                    redemption.Booking.TravelerUserId == travelerId &&
                    redemption.Booking.Status != BookingStatus.Expired &&
                    (redemption.Booking.Status != BookingStatus.Cancelled ||
                     redemption.Booking.PaymentStatus != PaymentStatus.Unpaid), cancellationToken);

        var pricing = TourBookingPricingCalculator.Calculate(
            schedule, schedule.Tour.BasePrice, participantTypes, voucher, schedule.TourId, redemptionCount, now);
        if (pricing.IsFailure)
            return Result.Failure<QuoteTourBookingResponse>(pricing.ErrorCode!, pricing.ErrorMessage!);

        List<QuoteAvailableVoucher> availableVouchers = [];
        if (voucher is null)
        {
            var candidates = await dbContext.Vouchers.AsNoTracking()
                .Include(candidate => candidate.ApplicableTours)
                .Where(candidate => candidate.OwnerOperatorUserId == schedule.Tour.OperatorUserId
                    && candidate.Status == VoucherStatus.Active
                    && candidate.ValidFromUtc <= now && candidate.ValidToUtc > now
                    && candidate.ApplicableTours.Any(tour => tour.TourId == schedule.TourId)
                    && candidate.MinOrderAmount <= pricing.Value.SubtotalAmount
                    && (!candidate.UsageLimit.HasValue || candidate.UsedCount < candidate.UsageLimit.Value))
                .ToListAsync(cancellationToken);
            if (candidates.Count > 0)
            {
                var ids = candidates.Select(candidate => candidate.Id).ToArray();
                var counts = await dbContext.VoucherRedemptions.AsNoTracking()
                    .Where(redemption => ids.Contains(redemption.VoucherId)
                        && redemption.Booking.TravelerUserId == travelerId
                        && redemption.Booking.Status != BookingStatus.Expired
                        && (redemption.Booking.Status != BookingStatus.Cancelled
                            || redemption.Booking.PaymentStatus != PaymentStatus.Unpaid))
                    .GroupBy(redemption => redemption.VoucherId)
                    .Select(group => new { Id = group.Key, Count = group.Count() })
                    .ToDictionaryAsync(group => group.Id, group => group.Count, cancellationToken);
                foreach (var candidate in candidates)
                {
                    var candidatePricing = TourBookingPricingCalculator.Calculate(schedule, schedule.Tour.BasePrice,
                        participantTypes, candidate, schedule.TourId, counts.GetValueOrDefault(candidate.Id), now);
                    if (candidatePricing.IsSuccess && candidatePricing.Value.DiscountAmount > 0)
                        availableVouchers.Add(new(candidate.Code, candidate.Name, candidatePricing.Value.DiscountAmount));
                }
            }
        }

        var breakdown = pricing.Value.Lines
            .Select(line => new QuotePriceBreakdownLine(line.ParticipantType, line.Quantity, line.UnitPrice, line.LineAmount))
            .ToList();

        var depositQuote = TourBookingDepositCalculator.Evaluate(
            schedule.Tour, schedule, pricing.Value.TotalAmount, now);
        var selectedPlan = request.PaymentPlan == BookingPaymentPlan.Deposit && depositQuote.DepositEligible
            ? BookingPaymentPlan.Deposit
            : BookingPaymentPlan.Full;
        var amountDueNow = selectedPlan == BookingPaymentPlan.Deposit
            ? depositQuote.DepositAmount!.Value
            : pricing.Value.TotalAmount;
        var balanceAmount = selectedPlan == BookingPaymentPlan.Deposit
            ? depositQuote.BalanceAmount
            : 0m;

        var contractVersionId = await BookingContractTerms.ReadVersionAsync(dbContext, schedule.Tour.OperatorUserId, cancellationToken);
        var terms = contractVersionId is long versionId
            ? BookingContractTerms.Create(versionId, schedule, selectedPlan, pricing.Value, depositQuote)
            : null;

        return Result.Success(new QuoteTourBookingResponse(
            schedule.TourId.ToString(),
            schedule.Id.ToString(),
            "VND",
            request.ParticipantCounts,
            breakdown,
            pricing.Value.SubtotalAmount,
            pricing.Value.DiscountAmount,
            pricing.Value.TotalAmount,
            schedule.RemainingCapacity,
            pricing.Value.AppliedVoucherCode is null ? null : new QuoteAppliedVoucher(pricing.Value.AppliedVoucherCode),
            AllowDeposit: depositQuote.AllowDeposit,
            DepositEligible: depositQuote.DepositEligible,
            DepositIneligibleReason: depositQuote.DepositIneligibleReason,
            DepositPercent: depositQuote.DepositPercent,
            BalanceDueDaysBeforeDeparture: depositQuote.BalanceDueDaysBeforeDeparture,
            BalanceDueAtUtc: depositQuote.BalanceDueAtUtc,
            SelectedPaymentPlan: selectedPlan.ToString(),
            AmountDueNow: amountDueNow,
            DepositAmount: depositQuote.DepositAmount,
            BalanceAmount: balanceAmount,
            AvailableVouchers: availableVouchers.OrderByDescending(item => item.DiscountAmount).ThenBy(item => item.Code).ToList(),
            Contract: terms is null ? null : new(terms.VersionId, terms.CreateToken(travelerId, contractProtector!), System.Text.Json.JsonSerializer.SerializeToElement(terms, System.Text.Json.JsonSerializerOptions.Web))));
    }

    private static List<ParticipantType> ExpandParticipantTypes(QuoteParticipantCounts counts)
    {
        var types = new List<ParticipantType>(counts.Total);
        types.AddRange(Enumerable.Repeat(ParticipantType.Adult, Math.Max(counts.Adult, 0)));
        types.AddRange(Enumerable.Repeat(ParticipantType.Child, Math.Max(counts.Child, 0)));
        types.AddRange(Enumerable.Repeat(ParticipantType.Infant, Math.Max(counts.Infant, 0)));
        return types;
    }

    private static Result<QuoteTourBookingResponse> AccessDenied() =>
        Result.Failure<QuoteTourBookingResponse>(
            TourBookingErrorCodes.AccessRequired, "An active Traveler account is required.");
}