using System.Globalization;

using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

/// <summary>
/// TM-234: the evening pre-trip check of one itinerary chain for one local date, stored in trip.PreTripChecks.
/// The unique (chain_key, local_date) index makes the check, and the notification inserted with it, happen at most
/// once per chain and date across job instances and itinerary versions.
/// </summary>
public sealed class ItineraryPreTripCheck : BaseEntity
{
    public const int ChainKeyMaxLength = 40;
    public const int OutcomeMaxLength = 20;

    public const string WarningOutcome = "Warning";
    public const string InfoOnlyOutcome = "InfoOnly";
    public const string NoRiskOutcome = "NoRisk";
    public const string WeatherUnavailableOutcome = "WeatherUnavailable";

    public static readonly string[] Outcomes =
        [WarningOutcome, InfoOnlyOutcome, NoRiskOutcome, WeatherUnavailableOutcome];

    private ItineraryPreTripCheck()
    {
    }

    public long TravelerUserId { get; private set; }

    public string ChainKey { get; private set; } = string.Empty;

    public long ItineraryId { get; private set; }

    public DateOnly LocalDate { get; private set; }

    public string Outcome { get; private set; } = NoRiskOutcome;

    public int WarningCount { get; private set; }

    public DateTimeOffset CheckedAtUtc { get; private set; }

    public long? NotificationId { get; private set; }

    public Notification? Notification { get; private set; }

    /// <summary>A CSP itinerary's versions share their scheduling request; a manual itinerary is its own chain.</summary>
    public static string ChainKeyFor(long? schedulingRequestId, long itineraryId) =>
        schedulingRequestId is { } requestId
            ? string.Create(CultureInfo.InvariantCulture, $"SR:{requestId}")
            : string.Create(CultureInfo.InvariantCulture, $"IT:{itineraryId}");

    /// <param name="notification">
    /// The InApp notification sent with the check, inserted in the same SaveChanges: assign the navigation so EF
    /// fills the generated key.
    /// </param>
    public static ItineraryPreTripCheck Create(
        long travelerUserId,
        string chainKey,
        long itineraryId,
        DateOnly localDate,
        string outcome,
        int warningCount,
        DateTimeOffset checkedAtUtc,
        Notification? notification)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(travelerUserId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(itineraryId);
        ArgumentOutOfRangeException.ThrowIfNegative(warningCount);
        ArgumentException.ThrowIfNullOrWhiteSpace(chainKey);
        if (chainKey.Length > ChainKeyMaxLength)
        {
            throw new ArgumentException("The chain key is too long.", nameof(chainKey));
        }

        if (!Outcomes.Contains(outcome, StringComparer.Ordinal))
        {
            throw new ArgumentException("Unknown pre-trip check outcome.", nameof(outcome));
        }

        return new ItineraryPreTripCheck
        {
            TravelerUserId = travelerUserId,
            ChainKey = chainKey,
            ItineraryId = itineraryId,
            LocalDate = localDate,
            Outcome = outcome,
            WarningCount = warningCount,
            CheckedAtUtc = checkedAtUtc.ToUniversalTime(),
            Notification = notification,
        };
    }
}