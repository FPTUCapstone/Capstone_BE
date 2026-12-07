using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Tours.Shared;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Application.Features.Traveler.Preferences.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.TourRecommendations.Refresh;

internal sealed record TourRecommendationCandidateSchedule(
    long Id,
    DateTimeOffset StartAtUtc,
    DateTimeOffset EndAtUtc,
    int TotalCapacity,
    int ReservedCapacity,
    DateTimeOffset? RegistrationDeadlineAtUtc,
    bool MatchesRequestedDate = false);

internal sealed record TourRecommendationCandidate(
    long TourId,
    string Title,
    decimal BasePrice,
    int DurationDays,
    string OperatorName,
    IReadOnlyCollection<string> Destinations,
    IReadOnlyCollection<string> InterestTokens,
    IReadOnlyCollection<string> HistoryTokens,
    TourRecommendationCandidateSchedule RepresentativeSchedule,
    string? Pace = null,
    IReadOnlyCollection<string>? TransportTokens = null,
    IReadOnlyCollection<string>? DietTokens = null)
{
    public IReadOnlyCollection<string> TransportTokens { get; init; } = TransportTokens ?? [];

    public IReadOnlyCollection<string> DietTokens { get; init; } = DietTokens ?? [];
}

internal interface ITourRecommendationCandidateReader
{
    IAsyncEnumerable<IReadOnlyList<TourRecommendationCandidate>> ReadBatchesAsync(
        DateTimeOffset nowUtc,
        DateOnly? startDate,
        DateOnly? endDate,
        CancellationToken cancellationToken);
}

internal sealed class TourRecommendationCandidateReader(IApplicationDbContext dbContext)
    : ITourRecommendationCandidateReader
{
    private const int BatchSize = 100;

    public async IAsyncEnumerable<IReadOnlyList<TourRecommendationCandidate>> ReadBatchesAsync(
        DateTimeOffset nowUtc,
        DateOnly? startDate,
        DateOnly? endDate,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long lastTourId = 0;
        while (true)
        {
            var rows = await dbContext.Tours
                .AsNoTracking()
                .Where(TourVisibility.PublicTour(nowUtc))
                .Where(tour => tour.Id > lastTourId)
                .Where(tour => tour.Schedules.Any(schedule =>
                    schedule.Status == TourScheduleStatus.Scheduled
                    && schedule.StartAtUtc > nowUtc
                    && schedule.EndAtUtc > schedule.StartAtUtc
                    && (!schedule.RegistrationDeadlineAtUtc.HasValue
                        || nowUtc < schedule.RegistrationDeadlineAtUtc.Value)
                    && schedule.TotalCapacity > 0
                    && schedule.ReservedCapacity >= 0
                    && schedule.ReservedCapacity < schedule.TotalCapacity))
                .OrderBy(tour => tour.Id)
                .Take(BatchSize)
                .Select(tour => new
                {
                    TourId = tour.Id,
                    tour.Title,
                    tour.BasePrice,
                    tour.DurationDays,
                    tour.TimeZoneId,
                    Stops = tour.ItineraryItems.Select(stop => new BookedTourStopInput(
                        stop.DayNo, stop.SequenceNo, stop.PoiId, stop.PlannedTime,
                        stop.StayDurationMinutes, stop.Notes)).ToArray(),
                    OperatorName = tour.OperatorProfile.CompanyName,
                    Category = tour.Category == null ? null : tour.Category.Name,
                    tour.PaceLevel,
                    tour.SupportedTransportModesJson,
                    tour.DietaryAccommodationsJson,
                    Destinations = tour.Destinations
                        .OrderBy(link => link.SequenceNo)
                        .Select(link => link.Destination.Name)
                        .ToArray(),
                    PoiCategories = tour.ItineraryItems
                        .Select(item => item.Poi.Category.Name)
                        .ToArray(),
                    PoiTags = tour.ItineraryItems
                        .SelectMany(item => item.Poi.PoiTags)
                        .Select(link => link.Tag.Name)
                        .ToArray(),
                    Schedules = tour.Schedules
                        .Where(schedule =>
                            schedule.Status == TourScheduleStatus.Scheduled
                            && schedule.StartAtUtc > nowUtc
                            && schedule.EndAtUtc > schedule.StartAtUtc
                            && (!schedule.RegistrationDeadlineAtUtc.HasValue
                                || nowUtc < schedule.RegistrationDeadlineAtUtc.Value)
                            && schedule.TotalCapacity > 0
                            && schedule.ReservedCapacity >= 0
                            && schedule.ReservedCapacity < schedule.TotalCapacity)
                        .Select(schedule => new TourRecommendationCandidateSchedule(
                            schedule.Id,
                            schedule.StartAtUtc,
                            schedule.EndAtUtc,
                            schedule.TotalCapacity,
                            schedule.ReservedCapacity,
                            schedule.RegistrationDeadlineAtUtc,
                            false))
                        .ToArray(),
                })
                .ToListAsync(cancellationToken);

            if (rows.Count == 0)
            {
                yield break;
            }

            var batch = rows
                .Select(row => new
                {
                    Row = row,
                    Schedules = row.Schedules.Where(schedule =>
                        BookedTourItineraryTimeline.Plan(row.Stops, row.TimeZoneId,
                            schedule.StartAtUtc, schedule.EndAtUtc).Stops is not null).ToArray(),
                })
                .Where(candidate => candidate.Schedules.Length > 0)
                .Select(candidate =>
            {
                var row = candidate.Row;
                var representative = SelectRepresentativeSchedule(
                    candidate.Schedules, startDate, endDate)!;
                string[] interestTokens = ExtractCandidateInterestTokens(
                    row.PoiCategories,
                    row.PoiTags,
                    row.Category);
                string[] historyTokens = row.Destinations
                    .Concat(row.Category is null ? [] : [row.Category])
                    .ToArray();
                return new TourRecommendationCandidate(
                    row.TourId,
                    row.Title,
                    row.BasePrice,
                    row.DurationDays,
                    row.OperatorName,
                    row.Destinations,
                    interestTokens,
                    historyTokens,
                    representative,
                    row.PaceLevel?.ToString(),
                    ParseJsonArray(row.SupportedTransportModesJson),
                    ParseJsonArray(row.DietaryAccommodationsJson));
            }).ToArray();

            yield return batch;
            lastTourId = rows[^1].TourId;
        }
    }

    /// <summary>
    /// Maps English and Vietnamese POI and tour labels to canonical traveler interest keys.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> InterestSynonymMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["food & drink"] = "culinary",
            ["food and drink"] = "culinary",
            ["am thuc"] = "culinary",
            ["an uong"] = "culinary",
            ["restaurant"] = "culinary",
            ["nha hang"] = "culinary",
            ["quan an"] = "culinary",
            ["cafe"] = "culinary",
            ["café"] = "culinary",
            ["coffee"] = "culinary",
            ["theme park"] = "adventure",
            ["water park"] = "adventure",
            ["natural attraction"] = "nature",
            ["nature & natural attraction"] = "nature",
            ["culture & museum"] = "culture",
            ["ngam binh minh"] = "nature",
            ["cheo sup"] = "adventure",

            // Canonical Vietnamese POI category/tag names from production data, ASCII-folded per
            // RemoveDiacritics (which also folds 'đ'/'Đ' to 'd'/'D' before stripping marks).
            ["bai bien"] = "beach",
            ["bien"] = "beach",
            ["danh lam & di san"] = "heritage",
            ["giai tri"] = "adventure",
            ["thien nhien"] = "nature",
            ["van hoa"] = "culture",
            ["gia dinh"] = "relaxation",
            ["mien phi"] = "relaxation",
            ["ngam hoang hon"] = "nature",
            ["phieu luu"] = "adventure",
            ["chup anh"] = "photography",
            ["chup anh dep"] = "photography",
            ["dem"] = "nature",
            ["lich su"] = "history",
            ["tam linh"] = "heritage",
            ["mua sam"] = "shopping",
            ["kien truc"] = "architecture",
            ["thu gian"] = "relaxation",

            // Confirmed via direct production query against catalog.POICategories/catalog.Tags
            // (2026-11-25) and unified POI interest tags (2026-12-05): specific Vietnamese dish
            // and dining tags that conceptually belong to "culinary".
            ["banh mi"] = "culinary",
            ["banh xeo"] = "culinary",
            ["bun"] = "culinary",
            ["bun bo"] = "culinary",
            ["cao lau"] = "culinary",
            ["che"] = "culinary",
            ["com"] = "culinary",
            ["com hen"] = "culinary",
            ["hai san"] = "culinary",
            ["mi quang"] = "culinary",
            ["nem lui"] = "culinary",
            ["pho"] = "culinary",
            ["ca phe"] = "culinary",
            ["tra sua"] = "culinary",
            ["an vat"] = "culinary",
            ["an chay"] = "culinary",
            ["an trua"] = "culinary",
            ["an toi"] = "culinary",
            ["do ngot"] = "culinary",
            ["do uong"] = "culinary",
            ["nhau"] = "culinary",
            ["duong pho"] = "culinary",
            ["food"] = "culinary",
            ["food drink"] = "culinary",

            // Other production tags confirmed to conceptually match a canonical interest key.
            ["bao tang"] = "museum",
            ["di san"] = "heritage",
            ["thang canh"] = "heritage",
            ["unesco"] = "heritage",
            ["spiritual"] = "heritage",
            ["family"] = "relaxation",
            ["cap doi"] = "relaxation",
            ["tre em"] = "relaxation",
            ["entertainment"] = "adventure",
            ["vui choi"] = "adventure",
            ["hoat dong duoi nuoc"] = "adventure",
            ["the thao"] = "adventure",
            ["da ngoai"] = "adventure",
            ["kham pha"] = "adventure",
            ["nhom ban"] = "adventure",
            ["du lich mot minh"] = "adventure",
            ["nightlife"] = "nature",
            ["ve dem"] = "nature",
            ["ngam canh"] = "nature",
            ["ngoai troi"] = "nature",
            ["di bo"] = "nature",
            ["nghe thuat"] = "culture",
            ["thu cong"] = "culture",
            ["am nhac"] = "culture",
        };

    private static readonly IReadOnlyDictionary<string, string[]> TourCategoryInterestMap =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["beach & island"] = ["beach"],
            ["culture & heritage"] = ["culture", "heritage"],
            ["nature & adventure"] = ["nature", "adventure"],
            ["food & culinary"] = ["culinary"],
            ["family fun"] = ["relaxation", "gia dinh", "giai tri"],
            ["city highlights"] = ["culture", "photography"],
        };

    private static readonly HashSet<string> ExcludedNonInterestCategories =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "luu tru",
        };

    internal static string[] ExtractCandidateInterestTokens(
        IEnumerable<string?> poiCategories,
        IEnumerable<string?> poiTags,
        string? tourCategory)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in poiCategories.Concat(poiTags))
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string trimmed = raw.Trim();
            string folded = RemoveDiacritics(trimmed);
            if (!ExcludedNonInterestCategories.Contains(folded))
            {
                string unified = TravelerPreferenceScoring.NormalizePoiPreferenceToken(trimmed);
                if (unified.Length > 0)
                {
                    tokens.Add(unified);
                }
            }

            string? canonical = ResolveCanonicalInterestKey(trimmed);
            if (canonical is not null)
            {
                tokens.Add(canonical);
            }
        }

        if (!string.IsNullOrWhiteSpace(tourCategory))
        {
            string trimmedCategory = tourCategory.Trim();
            string foldedCategory = RemoveDiacritics(trimmedCategory);
            bool matched = false;

            if (TourCategoryInterestMap.TryGetValue(foldedCategory, out var mappedKeys))
            {
                foreach (var key in mappedKeys)
                {
                    tokens.Add(key);
                }

                matched = true;
            }

            string? canonicalCategory = ResolveCanonicalInterestKey(trimmedCategory);
            if (canonicalCategory is not null)
            {
                tokens.Add(canonicalCategory);
                matched = true;
            }

            if (!matched)
            {
                string unifiedCategory = TravelerPreferenceScoring.NormalizePoiPreferenceToken(trimmedCategory);
                if (unifiedCategory.Length > 0)
                {
                    tokens.Add(unifiedCategory);
                }
            }
        }

        return tokens.ToArray();
    }

    internal static string? ResolveCanonicalInterestKey(string? rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return null;
        }

        var trimmed = rawToken.Trim();
        return TravelerPreferenceKeys.InterestKeys.FirstOrDefault(
            key => string.Equals(key, trimmed, StringComparison.OrdinalIgnoreCase))
            ?? InterestSynonymMap.GetValueOrDefault(RemoveDiacritics(trimmed));
    }

    /// <summary>Parses an operator-entered JSON string array (same shape as the UC-09 preference
    /// columns); null, blank, or malformed JSON yields no tokens rather than throwing.</summary>
    internal static string[] ParseJsonArray(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return (System.Text.Json.JsonSerializer.Deserialize<string?[]>(json) ?? [])
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!)
                .ToArray();
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// TM-71 finding P2-TM71-1: 'đ'/'Đ' is its own Unicode code point, not a base letter plus a
    /// combining mark, so NFD normalization alone leaves it untouched — a fully undiacritized
    /// user input (e.g. "gia dinh") never matched the dictionary keys below while they still held
    /// a literal 'đ' (e.g. "gia đinh"). Folding it to 'd'/'D' first makes diacritic stripping total.
    /// </summary>
    private static string RemoveDiacritics(string value) =>
        new(value
            .Replace('đ', 'd')
            .Replace('Đ', 'D')
            .Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character)
                != UnicodeCategory.NonSpacingMark)
            .ToArray());

    internal static bool IsBookable(
        TourRecommendationCandidateSchedule schedule,
        DateTimeOffset nowUtc) =>
        schedule.StartAtUtc > nowUtc
        && schedule.EndAtUtc > schedule.StartAtUtc
        && (!schedule.RegistrationDeadlineAtUtc.HasValue
            || nowUtc < schedule.RegistrationDeadlineAtUtc.Value)
        && schedule.TotalCapacity > 0
        && schedule.ReservedCapacity >= 0
        && schedule.ReservedCapacity < schedule.TotalCapacity;

    internal static TourRecommendationCandidateSchedule? SelectRepresentativeSchedule(
        IEnumerable<TourRecommendationCandidateSchedule> schedules,
        DateOnly? startDate,
        DateOnly? endDate)
    {
        var ordered = schedules
            .OrderBy(schedule => schedule.StartAtUtc)
            .ThenBy(schedule => schedule.Id)
            .ToArray();
        if (ordered.Length == 0)
        {
            return null;
        }

        var matching = ordered.Where(schedule => MatchesDate(schedule.StartAtUtc, startDate, endDate))
            .ToArray();
        var selected = matching.FirstOrDefault() ?? ordered[0];
        return selected with { MatchesRequestedDate = matching.Length > 0 };
    }

    private static bool MatchesDate(
        DateTimeOffset departureAtUtc,
        DateOnly? startDate,
        DateOnly? endDate)
    {
        if (!startDate.HasValue && !endDate.HasValue)
        {
            return false;
        }

        var departureDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeBySystemTimeZoneId(departureAtUtc, "Asia/Ho_Chi_Minh").DateTime);
        return (!startDate.HasValue || departureDate >= startDate.Value)
            && (!endDate.HasValue || departureDate <= endDate.Value);
    }
}