namespace TripMate.Domain.Enums;

/// <summary>How sure the opening hours of a place are (UC-51/52 batch C, 22/12/2026).</summary>
public enum OpeningHoursStatus
{
    /// <summary>Published by the place or an official source.</summary>
    Verified = 1,

    /// <summary>A TripMate planning window or estimate, e.g. a public bridge with free access.</summary>
    Estimated = 2,
}
