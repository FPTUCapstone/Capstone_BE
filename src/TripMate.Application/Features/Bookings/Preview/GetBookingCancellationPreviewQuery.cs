using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Bookings.Preview;

/// <param name="ParticipantIds">BR-158: when set, previews cancelling only these participants.</param>
public sealed record GetBookingCancellationPreviewQuery(long BookingId, IReadOnlyList<long>? ParticipantIds = null)
    : IRequest<Result<BookingCancellationPreviewResponse>>;

public sealed record BookingCancellationPreviewResponse(
    long BookingId,
    string TourTitle,
    DateTimeOffset DepartureAtUtc,
    int Quantity,
    decimal TotalAmount,
    string BookingStatus,
    string PaymentStatus,
    bool CanCancel,
    string? BlockingReasonCode,
    string? BlockingReason,
    decimal EstimatedRefundAmount,
    string RefundStatus)
{
    /// <summary>Every participant ever on the booking, so the Traveler can pick who stays home.</summary>
    public IReadOnlyList<BookingCancellationPreviewParticipant> Participants { get; init; } = [];

    /// <summary>True when a BR-158 partial cancellation is possible for this booking right now.</summary>
    public bool PartialCancellationAvailable { get; init; }

    public string? PartialUnavailableReason { get; init; }

    /// <summary>"Full" or "Partial", matching what <see cref="EstimatedRefundAmount"/> describes.</summary>
    public string Scope { get; init; } = "Full";

    /// <summary>PaidAmount share of the selected participants (Partial) or of the remaining ones (Full).</summary>
    public decimal RefundBaseAmount { get; init; }

    /// <summary>BR-135 percentage applied to <see cref="RefundBaseAmount"/>, when known.</summary>
    public decimal? RefundPercent { get; init; }
}

public sealed record BookingCancellationPreviewParticipant(
    long ParticipantId,
    string FullName,
    string ParticipantType,
    bool IsCancelled,
    DateTimeOffset? CancelledAtUtc,
    decimal PaidShare);
