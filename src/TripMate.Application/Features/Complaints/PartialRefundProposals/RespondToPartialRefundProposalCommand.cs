using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Application.Features.Bookings.DirectRefunds.Create;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Complaints.PartialRefundProposals;

public enum PartialRefundDecision
{
    Accept = 1,
    CounterOffer = 2,
    Decline = 3,
}

/// <summary>UC-75 Respond to Partial Refund Proposal (SRS §3.8.6.3).</summary>
public sealed record RespondToPartialRefundProposalCommand(long ComplaintId, PartialRefundDecision Decision,
    string? Reason = null, decimal? RequestedAmount = null)
    : IRequest<Result<RespondToPartialRefundProposalResponse>>;

public sealed record RespondToPartialRefundProposalResponse(
    long ComplaintId,
    string Status,
    decimal? ApprovedAmount,
    DateTimeOffset RespondedAtUtc,
    decimal? CounterOfferAmount = null);

public sealed class RespondToPartialRefundProposalCommandHandler(
    IApplicationDbContext dbContext,
    IPartialRefundProposalStore store,
    IComplaintRefundRequestCreator refundRequests,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IPiiProtector? piiProtector = null)
    : IRequestHandler<RespondToPartialRefundProposalCommand, Result<RespondToPartialRefundProposalResponse>>
{
    public async Task<Result<RespondToPartialRefundProposalResponse>> Handle(
        RespondToPartialRefundProposalCommand request, CancellationToken cancellationToken)
    {
        if (!PartialRefundProposalAccess.TryGetTraveler(currentUser, out long travelerId))
            return PartialRefundProposalAccess.Unauthorized<RespondToPartialRefundProposalResponse>();
        if (request.ComplaintId <= 0)
            return PartialRefundProposalAccess.NotFound<RespondToPartialRefundProposalResponse>();

        // A double-submitted answer can lose the serializable race as a deadlock victim. The retry reads the
        // winner's committed answer and returns MSG165 instead of surfacing a 500.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await RespondAsync(request, travelerId, cancellationToken);
            }
            catch (Exception exception) when (attempt < 3 && dbContext.IsDeadlock(exception))
            {
                dbContext.ClearTrackedEntities();
            }
        }
    }

    private async Task<Result<RespondToPartialRefundProposalResponse>> RespondAsync(
        RespondToPartialRefundProposalCommand request, long travelerId, CancellationToken cancellationToken)
    {
        return await dbContext.ExecuteInSerializableTransactionAsync(async transactionCancellationToken =>
        {
            var proposal = await store.FindAsync(request.ComplaintId, transactionCancellationToken);
            if (proposal is null) return PartialRefundProposalAccess.NotFound<RespondToPartialRefundProposalResponse>();
            if (proposal.TravelerUserId != travelerId)
                return PartialRefundProposalAccess.Forbidden<RespondToPartialRefundProposalResponse>();

            var nowUtc = clock.UtcNow;
            // G1 + G5: an answered proposal, or one past its deadline before the job ran, is closed.
            if (!PartialRefundProposalRules.IsOpen(proposal.Status, proposal.ResponseDeadlineUtc, nowUtc))
                return PartialRefundProposalAccess.ResponseClosed<RespondToPartialRefundProposalResponse>();

            bool accepted = request.Decision == PartialRefundDecision.Accept;
            bool counterOffer = request.Decision == PartialRefundDecision.CounterOffer;
            bool finalDecline = request.Decision == PartialRefundDecision.Decline;
            if (!accepted && !counterOffer && !finalDecline)
                return Result.Failure<RespondToPartialRefundProposalResponse>(PartialRefundProposalErrorCodes.ResponseClosed,
                    "The response decision is invalid.");
            var trimmedReason = request.Reason?.Trim();
            if ((counterOffer || finalDecline) && (string.IsNullOrWhiteSpace(trimmedReason) ||
                trimmedReason.Length > TripMate.Domain.Entities.PostTripComplaint.RejectionReasonMaxLength))
                return Result.Failure<RespondToPartialRefundProposalResponse>(PartialRefundProposalErrorCodes.ReasonRequired,
                    "A reason is required when declining a partial-refund proposal.");

            if (counterOffer)
            {
                if (proposal.Round != 1 || request.RequestedAmount is not > 0m ||
                    request.RequestedAmount > proposal.RefundableAmount ||
                    request.RequestedAmount.Value != decimal.Round(request.RequestedAmount.Value, 2))
                    return Result.Failure<RespondToPartialRefundProposalResponse>(PartialRefundProposalErrorCodes.CounterAmountInvalid,
                        "The requested amount must be greater than zero, have at most two decimal places, and be no greater than the refundable amount.");
                if (!await store.TryCounterAsync(proposal.ComplaintId, travelerId, request.RequestedAmount.Value,
                    trimmedReason!, nowUtc, nowUtc.AddDays(3), transactionCancellationToken))
                    return PartialRefundProposalAccess.ResponseClosed<RespondToPartialRefundProposalResponse>();
                dbContext.PostTripComplaintNegotiationEvents.Add(TripMate.Domain.Entities.PostTripComplaintNegotiationEvent.Create(
                    proposal.ComplaintId, proposal.Round, travelerId, TripMate.Domain.Enums.PostTripComplaintNegotiationActor.Traveler,
                    TripMate.Domain.Enums.PostTripComplaintNegotiationEventType.CounterOffer, request.RequestedAmount, trimmedReason, nowUtc));
                dbContext.Notifications.Add(PartialRefundProposalNotifications.CounterOffered(proposal, request.RequestedAmount.Value, nowUtc));
                await dbContext.SaveChangesAsync(transactionCancellationToken);
                return Result.Success(new RespondToPartialRefundProposalResponse(proposal.ComplaintId,
                    PostTripComplaintStatus.AwaitingOperatorReconsideration.ToString(), null, nowUtc, request.RequestedAmount));
            }

            if (finalDecline && proposal.Round != 2)
                return PartialRefundProposalAccess.ResponseClosed<RespondToPartialRefundProposalResponse>();

            // BR-143: for OperatorDirect bookings, the TO handles refund directly via the DirectRefundCase
            // lifecycle. The obligation is created before the complaint closes: when it is rejected (cap or
            // duplicate source) the acceptance goes to Staff review instead of closing Approved with no refund.
            bool operatorDirect = accepted && await dbContext.Bookings.AsNoTracking()
                .AnyAsync(b => b.Id == proposal.BookingId && b.PaymentFlow == PaymentFlow.OperatorDirect,
                    transactionCancellationToken);
            bool routedToStaff = operatorDirect
                && !await TryCreateDirectRefundCaseAsync(proposal, nowUtc, transactionCancellationToken);

            var outcome = accepted && !routedToStaff
                ? PostTripComplaintStatus.Approved
                : PostTripComplaintStatus.AwaitingStaffReview;
            bool transitioned = accepted
                ? await store.TryCloseAsync(proposal.ComplaintId, outcome, nowUtc, transactionCancellationToken)
                : await store.TryDeclineFinallyAsync(proposal.ComplaintId, travelerId, trimmedReason!, nowUtc, transactionCancellationToken);
            if (!transitioned) return PartialRefundProposalAccess.ResponseClosed<RespondToPartialRefundProposalResponse>();

            if (accepted && !operatorDirect)
            {
                // Legacy platform-collected bookings keep the existing UC-42 path.
                await refundRequests.CreateForAcceptedComplaintAsync(proposal.ComplaintId, proposal.BookingId,
                    proposal.ProposedAmount, nowUtc, transactionCancellationToken);
            }

            dbContext.PostTripComplaintNegotiationEvents.Add(TripMate.Domain.Entities.PostTripComplaintNegotiationEvent.Create(
                proposal.ComplaintId, proposal.Round, travelerId, TripMate.Domain.Enums.PostTripComplaintNegotiationActor.Traveler,
                accepted ? TripMate.Domain.Enums.PostTripComplaintNegotiationEventType.Accepted : TripMate.Domain.Enums.PostTripComplaintNegotiationEventType.Declined,
                accepted ? proposal.ProposedAmount : null, request.Reason, nowUtc));
            if (routedToStaff)
                dbContext.Notifications.AddRange(PartialRefundProposalNotifications.AcceptedUnderStaffReview(proposal, nowUtc));
            else
                dbContext.Notifications.Add(accepted ? PartialRefundProposalNotifications.Accepted(proposal, nowUtc)
                    : PartialRefundProposalNotifications.Declined(proposal, nowUtc));
            await dbContext.SaveChangesAsync(transactionCancellationToken);

            return Result.Success(new RespondToPartialRefundProposalResponse(proposal.ComplaintId, outcome.ToString(),
                outcome == PostTripComplaintStatus.Approved ? proposal.ProposedAmount : null, nowUtc));
        }, cancellationToken);
    }

    private async Task<bool> TryCreateDirectRefundCaseAsync(PartialRefundProposal proposal, DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var booking = await dbContext.Bookings.AsNoTracking()
            .SingleAsync(b => b.Id == proposal.BookingId, cancellationToken);
        var verified = await BookingCancellationPaymentVerifier.GetVerifiedPaymentsAsync(dbContext, booking,
            cancellationToken);
        long paidAmountVnd = verified.IsAmountMatched
            ? (long)Math.Round(verified.VerifiedPaidAmount)
            : (long)Math.Round(proposal.RefundableAmount > 0 ? proposal.RefundableAmount : proposal.ProposedAmount);
        var created = await DirectRefundCaseCreator.CreateAsync(
            dbContext, proposal.BookingId, DirectRefundCase.SourcePostTripComplaint,
            (long)Math.Round(proposal.ProposedAmount), paidAmountVnd,
            nowUtc, proposal.ComplaintId, cancellationToken, piiProtector);
        return created.IsSuccess;
    }
}