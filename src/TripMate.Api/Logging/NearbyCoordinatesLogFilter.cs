using Serilog.Core;
using Serilog.Events;

namespace TripMate.Api.Logging;

/// <summary>
/// TM-231 spec §12.1 N3: the nearby endpoint receives the traveler's position in the query string.
/// Drop only the log events that carry that query string; errors of the same request are still logged.
/// The stay catalog takes the same position only when "near me" is on, so only those requests are dropped.
/// </summary>
public sealed class NearbyCoordinatesLogFilter : ILogEventFilter
{
    public const string NearbyPath = "/api/v1/commercial-services/nearby";
    public const string StayCatalogPath = "/api/v1/stays";
    private static readonly string[] PathProperties = ["Path", "RequestPath"];
    private static readonly string[] CoordinateKeys = ["lat", "lng"];

    public bool IsEnabled(LogEvent logEvent)
    {
        if (!logEvent.Properties.TryGetValue("QueryString", out var query)
            || Unquote(query) is not { Length: > 0 } queryString)
            return true;

        foreach (var name in PathProperties)
        {
            if (!logEvent.Properties.TryGetValue(name, out var pathValue)) continue;
            var path = Unquote(pathValue).TrimEnd('/');
            if (string.Equals(path, NearbyPath, StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.Equals(path, StayCatalogPath, StringComparison.OrdinalIgnoreCase) && CarriesCoordinates(queryString))
                return false;
        }

        return true;
    }

    private static bool CarriesCoordinates(string queryString) =>
        queryString.TrimStart('?').Split('&').Any(pair =>
            CoordinateKeys.Contains(pair.Split('=', 2)[0], StringComparer.OrdinalIgnoreCase));

    private static string Unquote(LogEventPropertyValue value) =>
        value is ScalarValue { Value: var raw } ? raw?.ToString() ?? string.Empty : value.ToString().Trim('"');
}