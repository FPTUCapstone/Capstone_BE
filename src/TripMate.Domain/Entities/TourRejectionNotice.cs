namespace TripMate.Domain.Entities;

/// <summary>
/// Durable in-app delivery work for a single Tour rejection (UC-60, SRS 3.9.7.2). A Tour can be rejected,
/// resubmitted and rejected again, so every rejection is its own row.
/// </summary>
public sealed class TourRejectionNotice
{
    private TourRejectionNotice()
    {
    }

    public TourRejectionNotice(
        long tourId, long operatorUserId, string tourTitle, string rejectionReason, DateTimeOffset rejectedAtUtc)
    {
        TourId = tourId;
        OperatorUserId = operatorUserId;
        TourTitle = tourTitle;
        RejectionReason = rejectionReason;
        RejectedAtUtc = rejectedAtUtc.ToUniversalTime();
        NextAttemptAtUtc = RejectedAtUtc;
    }

    public long Id { get; private set; }
    public long TourId { get; private set; }
    public long OperatorUserId { get; private set; }
    public string TourTitle { get; private set; } = string.Empty;
    public string RejectionReason { get; private set; } = string.Empty;
    public DateTimeOffset RejectedAtUtc { get; private set; }
    public DateTimeOffset NextAttemptAtUtc { get; private set; }
}