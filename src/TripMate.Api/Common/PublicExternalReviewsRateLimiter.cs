namespace TripMate.Api.Common;

/// <summary>
/// Per-address limit for the public Tripadvisor block. The daily call budget and the cache protect the
/// Tripadvisor quota; this keeps one client from flooding the endpoint itself.
/// </summary>
public static class PublicExternalReviewsRateLimiter
{
    public const string PolicyName = "public-external-reviews";
    public const int PermitLimit = 30;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
}
