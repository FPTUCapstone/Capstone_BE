using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.ServiceProviderRequests;

public sealed record ListServiceProviderRequests(
    string? Status = null, DateOnly? RequestedDateFrom = null, DateOnly? RequestedDateTo = null,
    string? Keyword = null, int PageNumber = 1, int PageSize = 20)
    : IRequest<Result<ProviderRequestPage>>;

public sealed record GetServiceProviderRequest(long Id) : IRequest<Result<ProviderRequestDetail>>;
public sealed record DecideServiceProviderRequest(long Id, string Decision, string? Reason,
    string RowVersion, Guid IdempotencyKey, DateTimeOffset? SuggestedStartsAt = null) : IRequest<Result<ProviderRequestDetail>>;
public sealed record RecordServiceProviderOutcome(long Id, string Outcome, decimal? ActualAmount,
    string RowVersion, Guid IdempotencyKey) : IRequest<Result<ProviderRequestDetail>>;
/// <summary>TM-231 §12.4 D3: the provider cancels an accepted or confirmed booking; a paid one is refunded in full.</summary>
public sealed record CancelServiceProviderRequest(long Id, string? Reason, string RowVersion, Guid IdempotencyKey)
    : IRequest<Result<ProviderRequestDetail>>;
/// <summary>TM-231 §12.4 D4: the provider confirms it transferred the pending refund.</summary>
public sealed record ConfirmServiceRefund(long Id, string? Reference, string RowVersion, Guid IdempotencyKey)
    : IRequest<Result<ProviderRequestDetail>>;

public sealed record ProviderRequestPage(IReadOnlyList<ProviderRequestSummary> Items,
    int TotalCount, int PageNumber, int PageSize);

public sealed record ProviderRequestSummary(long Id, string RequestCode, long ServiceId,
    string ServiceName, string? Option, DateOnly RequestedDate, string RequestedTime,
    int Quantity, string TravelerName, string Status, DateTimeOffset? SubmittedAtUtc, string RowVersion,
    DateTimeOffset OutcomeAvailableAtUtc, DateTimeOffset AutoCompleteAtUtc, DateTimeOffset? NoShowAvailableAtUtc,
    string? UseStage, string? ServiceCategory);

public sealed record ProviderRequestDetail(long Id, string RequestCode, long ServiceId,
    string ServiceName, string? Option, long? PoiId, DateOnly RequestedDate, string RequestedTime,
    DateTimeOffset StartAtUtc, DateTimeOffset? EndAtUtc, int Quantity, decimal EstimatedAmount,
    decimal? ActualAmount, decimal? CommissionAmount, string TravelerName, string? TravelerEmail,
    string? TravelerPhone, string? SpecialRequest, string Status, DateTimeOffset? SubmittedAtUtc,
    DateTimeOffset? ResponseDeadlineUtc, DateTimeOffset OutcomeAvailableAtUtc,
    DateTimeOffset AutoCompleteAtUtc, string? RejectionReason, DateTimeOffset? RespondedAtUtc,
    DateTimeOffset? OutcomeAtUtc, bool IsAutoCompleted, long? ItineraryId, string RowVersion,
    // TM-231: payment, cancellation and refund state (appended with defaults so stored idempotent responses still load).
    string PaymentPolicy = CommercialService.PaymentPolicyPayAtVenue, decimal AmountDueOnline = 0, decimal AmountPaid = 0,
    string PaymentStatus = ServiceBooking.PaymentStatusUnpaid, DateTimeOffset? PaymentDeadlineUtc = null,
    string? CancelledBy = null, string? CancellationReason = null, DateTimeOffset? CancelledAtUtc = null,
    string RefundStatus = ServiceBooking.RefundStatusNone, decimal RefundAmount = 0, string? RefundReference = null, decimal RefundReported = 0, DateTimeOffset? RefundDisputedAt = null, string? UseStage = null,
    string? ServiceCategory = null, DateTimeOffset? SuggestedStartAtUtc = null, DateTimeOffset? NoShowAvailableAtUtc = null,
    // TM-253: the server's answer to "can the provider cancel now" (ServiceBooking.CanCancelByProvider).
    bool CanCancel = false)
{
    public static ProviderRequestDetail From(ServiceBooking booking, User traveler) => new(
        booking.Id, $"SR-{booking.Id}", booking.ServiceId, booking.Service.Name, booking.ServiceOption, booking.Service.PoiId,
        booking.RequestedDate, booking.StartAtUtc.ToOffset(ServiceBooking.VietnamOffset).ToString("HH:mm:ss",
            System.Globalization.CultureInfo.InvariantCulture),
        booking.StartAtUtc, booking.EndAtUtc, booking.Quantity, booking.TotalPrice, booking.ActualAmount,
        booking.CommissionAmount, booking.ContactName ?? traveler.FullName, booking.ContactEmail ?? traveler.Email,
        booking.ContactPhone ?? traveler.PhoneNumber, booking.SpecialRequest,
        booking.Status, booking.RequestSubmittedAtUtc, booking.ResponseDeadlineUtc,
        booking.OutcomeAvailableAtUtc, booking.AutoCompleteAtUtc, booking.RejectionReason,
        booking.RespondedAtUtc, booking.OutcomeAtUtc, booking.IsAutoCompleted, booking.ItineraryId,
        Convert.ToBase64String(booking.RowVersion),
        booking.PaymentPolicy, booking.AmountDueOnline, booking.AmountPaid, booking.PaymentStatus,
        booking.PaymentDeadlineUtc, booking.CancelledBy, booking.CancellationReason, booking.CancelledAtUtc,
        booking.RefundStatus, booking.RefundStatus == ServiceBooking.RefundStatusCompleted ? booking.RefundAmount : booking.RefundAmount - booking.RefundSettled, booking.RefundReference, booking.RefundReported, booking.RefundDisputedAt, booking.ReadUse()?.Stage,
        booking.Service.ServiceCategory, booking.SuggestedStartAtUtc, booking.NoShowAvailableAtUtc,
        booking.CanCancelByProvider());

    public ProviderRequestSummary ToSummary() => new(Id, RequestCode, ServiceId, ServiceName,
        Option, RequestedDate, RequestedTime, Quantity, TravelerName, Status, SubmittedAtUtc, RowVersion,
        OutcomeAvailableAtUtc, AutoCompleteAtUtc, NoShowAvailableAtUtc, UseStage, ServiceCategory);
}

public interface IServiceProviderRequestLock
{
    Task AcquireOperationAsync(long actorUserId, Guid key, CancellationToken cancellationToken);
    Task AcquireBookingAsync(long bookingId, CancellationToken cancellationToken);
    Task AcquireAvailabilityAsync(long serviceId, DateTimeOffset startsAt, CancellationToken cancellationToken);
}

public static class ProviderRequestErrors
{
    public const string Forbidden = "ServiceProviderRequest.Forbidden";
    public const string NotFound = "ServiceProviderRequest.NotFound";
    public const string InvalidInput = "ServiceProviderRequest.InvalidInput";
    public const string InvalidState = "ServiceProviderRequest.InvalidState";
    public const string VersionConflict = "ServiceProviderRequest.VersionConflict";
    public const string IdempotencyMismatch = "ServiceProviderRequest.IdempotencyMismatch";
}