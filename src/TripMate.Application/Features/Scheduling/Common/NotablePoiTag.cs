namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>
/// The catalog tag "Nổi bật" (a place the team marked as notable). Compared in the normalized form the preference
/// scoring uses, so case and diacritics do not matter.
/// </summary>
internal static class NotablePoiTag
{
    /// <summary>The normalized token of the tag "Nổi bật".</summary>
    public const string Token = "noi bat";

    public static bool IsNotable(IEnumerable<string>? tagNames) =>
        tagNames is not null
        && tagNames.Any(tag => !string.IsNullOrWhiteSpace(tag)
            && TravelerPreferenceScoring.NormalizePoiPreferenceToken(tag.Trim()) == Token);
}