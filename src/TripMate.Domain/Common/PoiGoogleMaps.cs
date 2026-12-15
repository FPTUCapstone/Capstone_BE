using System.Text.RegularExpressions;

namespace TripMate.Domain.Common;

public static class PoiGoogleMaps
{
    public const int UrlLimit = 2048;
    public const int PlaceIdLimit = 255;

    // A source URL is not a public link in general. Only reuse the exact audited CID form.
    public static string? FromSource(string? value) =>
        value is not null && Regex.IsMatch(value, @"\Ahttps://www\.google\.com/maps\?cid=[1-9][0-9]{0,19}\z")
            ? value : null;

    public static bool ValidPlaceId(string? value) => string.IsNullOrWhiteSpace(value)
        || Regex.IsMatch(value.Trim(), @"\A[A-Za-z0-9_-]{1,255}\z");

    public static bool ValidLink(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var raw = value.Trim();
        if (raw.Length > UrlLimit || raw.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\')
            || !Uri.TryCreate(raw, UriKind.Absolute, out var url) || url.Scheme != "https"
            || !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Fragment.Length != 0
            || !raw.StartsWith("https://" + url.Host + "/", StringComparison.OrdinalIgnoreCase)) return false;

        var path = url.AbsolutePath;
        var hasTarget = Regex.IsMatch(url.Query, @"[?&](?:cid=[1-9][0-9]{0,19}|(?:q|query)=[^&]+)(?:&|\z)");
        return url.Host switch
        {
            "maps.app.goo.gl" => Regex.IsMatch(path, @"\A/[a-zA-Z0-9_-]+/?\z"),
            "goo.gl" => Regex.IsMatch(path, @"\A/maps/[a-zA-Z0-9_-]+/?\z"),
            "maps.google.com" when path == "/" => hasTarget,
            "www.google.com" or "google.com" or "maps.google.com" or "www.google.com.vn" or "maps.google.com.vn"
                => Regex.IsMatch(path, @"\A/maps/(?:(?:place|search)/[^/]|@-?[0-9])")
                    || (Regex.IsMatch(path, @"\A/maps(?:/search)?/?\z") && hasTarget),
            _ => false,
        };
    }
}