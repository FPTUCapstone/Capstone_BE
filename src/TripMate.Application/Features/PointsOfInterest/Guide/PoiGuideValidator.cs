using System.Text.Json;

namespace TripMate.Application.Features.PointsOfInterest.Guide;

public static class PoiGuideValidator
{
    public const int SchemaVersion = 1;
    public const int MaxPayloadBytes = 64 * 1024;
    public const int MaxSources = 256;
    public const int MaxItemsPerSection = 50;

    public static string[] Validate(PoiGuidePayload? payload, IReadOnlyCollection<PoiGuideSource>? evidence,
        IReadOnlyCollection<long> photoIds, DateTimeOffset now, bool publish = false)
    {
        var errors = new List<string>();
        Evaluate(payload, evidence, photoIds, now, publish, errors);
        return errors.ToArray();
    }

    // Only evidence already approved for this revision belongs in the public projection.
    public static PoiGuideDto? ToPublic(PoiGuidePayload? payload, IReadOnlyCollection<PoiGuideSource>? evidence,
        IReadOnlyCollection<long> photoIds, DateTimeOffset now, int version, DateTimeOffset publishedAtUtc)
    {
        var result = Evaluate(payload, evidence, photoIds, now, true, []);
        return result is null ? null : new PoiGuideDto(result.Value.Payload, version, publishedAtUtc, result.Value.Sources);
    }

    private static (PoiGuidePayload Payload, PoiGuideSource[] Sources)? Evaluate(
        PoiGuidePayload? payload, IReadOnlyCollection<PoiGuideSource>? evidence,
        IReadOnlyCollection<long> photoIds, DateTimeOffset now, bool publish, List<string> errors)
    {
        if (payload is not { SchemaVersion: SchemaVersion } || evidence?.Count > MaxSources ||
            JsonSerializer.SerializeToUtf8Bytes<PoiGuidePayload>(payload, JsonSerializerOptions.Web).Length > MaxPayloadBytes)
        {
            errors.Add("payload");
            return null;
        }

        var sources = new List<PoiGuideSource>();
        var permittedPaths = new HashSet<string>(StringComparer.Ordinal);
        var eligible = new List<PoiGuideSource>();
        foreach (var source in evidence ?? [])
        {
            if (source is null || !Text(source.FieldPath, 200) || !Text(source.Publisher, 300) ||
                !PublicLink(source.Url) || source.CheckedAtUtc == default || source.CheckedAtUtc > now ||
                source.ValidUntil <= source.CheckedAtUtc)
            {
                errors.Add("evidence");
                continue;
            }
            eligible.Add(source);
        }

        T[] Section<T>(string name, T[]? entries, Func<T, bool> valid, Func<T, string[]>? fields = null)
            where T : class
        {
            if (entries is null) return [];
            if (entries.Length > MaxItemsPerSection)
            {
                errors.Add(name);
                return [];
            }

            var visible = new List<T>();
            for (int index = 0; index < entries.Length; index++)
            {
                string path = $"{name}[{index}]";
                var item = entries[index];
                if (item is null || !valid(item))
                {
                    errors.Add(path);
                    continue;
                }

                string[] children = fields?.Invoke(item) ?? [];
                var paths = children.Select(field => $"{path}.{field}").ToHashSet(StringComparer.Ordinal);
                permittedPaths.Add(path);
                permittedPaths.UnionWith(paths);
                var matches = eligible.Where(source => source.FieldPath == path || paths.Contains(source.FieldPath))
                    .Select(source => WithDeadline(source, name, item as PoiGuidePrice))
                    .Where(source => source.ValidUntil > now)
                    .ToArray();
                // An item-level citation covers the entire entry. Otherwise every populated field needs evidence.
                if (!matches.Any(source => source.FieldPath == path) &&
                    (paths.Count == 0 || !paths.IsSubsetOf(matches.Select(source => source.FieldPath))))
                {
                    if (publish) errors.Add(path);
                    continue;
                }

                string outputPath = $"{name}[{visible.Count}]";
                sources.AddRange(matches.Select(source => source with
                {
                    FieldPath = outputPath + source.FieldPath[path.Length..]
                }));
                if (item is PoiGuidePrice price)
                    visible.Add((T)(object)(price with { ValidUntil = matches.Min(source => source.ValidUntil) }));
                else
                    visible.Add(item);
            }
            return visible.ToArray();
        }

        var photos = new HashSet<long>();
        var codes = new HashSet<string>();
        var filtered = new PoiGuidePayload(SchemaVersion,
            Highlights: Section("highlights", payload.Highlights, value => Text(value)),
            Activities: Section("activities", payload.Activities,
                item => Text(item.Title) && (item.Minutes is null or > 0) && (item.Notes is null || Text(item.Notes)),
                ActivityFields),
            BestTimes: Section("bestTimes", payload.BestTimes, value => Text(value)),
            Amenities: Section("amenities", payload.Amenities,
                item => item.Code is "parking" or "shower" or "shade" or "restroom" or "wheelchairAccess" &&
                    item.State is "yes" or "no" or "unknown" && codes.Add(item.Code),
                _ => ["code", "state"]),
            Audiences: Section("audiences", payload.Audiences, value => Text(value)),
            Prices: Section("prices", payload.Prices,
                item => Text(item.Label) && Text(item.Unit) && item.Currency == "VND" &&
                    item.AmountMin >= 0 && (item.AmountMax is null || item.AmountMax >= item.AmountMin) &&
                    item.ValidUntil > now,
                item => item.AmountMax.HasValue
                    ? ["label", "amountMin", "amountMax", "unit", "currency", "validUntil"]
                    : ["label", "amountMin", "unit", "currency", "validUntil"]),
            Access: Section("access", payload.Access, value => Text(value)),
            Rules: Section("rules", payload.Rules, value => Text(value)),
            Faq: Section("faq", payload.Faq,
                item => Text(item.Question) && Text(item.Answer), _ => ["question", "answer"]),
            PhotoCredits: Section("photoCredits", payload.PhotoCredits,
                item => item.PhotoId > 0 && photoIds.Contains(item.PhotoId) && Text(item.Alt) &&
                    Text(item.Credit, 500) && Text(item.License, 500) && PublicLink(item.Url) && photos.Add(item.PhotoId)));

        if (eligible.Any(source => !permittedPaths.Contains(source.FieldPath))) errors.Add("fieldPath");
        if (publish && sources.Count == 0) errors.Add("sources");
        return sources.Count == 0 ? null : (filtered, sources.ToArray());
    }

    private static string[] ActivityFields(PoiGuideActivity activity)
    {
        List<string> fields = ["title"];
        if (activity.Minutes.HasValue) fields.Add("minutes");
        if (activity.Notes is not null) fields.Add("notes");
        return fields.ToArray();
    }

    private static PoiGuideSource WithDeadline(PoiGuideSource source, string section, PoiGuidePrice? price)
    {
        int days = section switch
        {
            "prices" or "bestTimes" => 30,
            "amenities" or "access" => 90,
            _ => 365
        };
        var deadline = source.CheckedAtUtc.AddDays(days);
        if (deadline > source.ValidUntil) deadline = source.ValidUntil;
        if (price is not null && price.ValidUntil < deadline) deadline = price.ValidUntil;
        return source with { ValidUntil = deadline };
    }

    private static bool Text(string? value, int limit = 2000) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= limit &&
        value.IndexOfAny(['<', '>']) < 0 && !value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));

    private static bool PublicLink(string? url)
    {
        if (url is null || !Text(url, 2048) || url.Any(char.IsWhiteSpace) || url.Contains('\\') ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback || uri.UserInfo.Length != 0 ||
            !uri.IsDefaultPort || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return false;
        var host = uri.IdnHost.TrimEnd('.');
        return host.Contains('.') && !new[] { ".localhost", ".local", ".internal", ".lan", ".home", ".arpa" }
            .Any(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }
}