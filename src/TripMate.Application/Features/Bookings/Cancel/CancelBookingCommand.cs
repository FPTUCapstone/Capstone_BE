using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Bookings.Cancel;

/// <param name="ParticipantIds">BR-158: when set, only these participants are cancelled.</param>
public sealed record CancelBookingCommand(long BookingId, Guid IdempotencyKey, string? ReasonCategory,
    string? ReasonDetail, bool Confirmed = false, IReadOnlyList<long>? ParticipantIds = null)
    : IRequest<Result<CancelBookingResponse>>;

public sealed record CancelBookingResponse(long BookingId, string Status, decimal RefundAmount,
    string RefundStatus, DateTimeOffset CancelledAtUtc, long? RefundId,
    IReadOnlyList<long>? CancelledParticipantIds = null, int? RemainingQuantity = null);