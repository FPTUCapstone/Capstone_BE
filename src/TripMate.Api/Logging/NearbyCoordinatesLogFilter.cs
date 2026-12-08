using Serilog.Core;
using Serilog.Events;

namespace TripMate.Api.Logging;

/// <summary>
/// TM-231 spec §12.1 N3: the nearby endpoint receives the traveler's position in the query string.
/// Drop only the log events that carry that query string; errors of the same request are still logged.
/// </summary>
public sealed class NearbyCoordinatesLogFilter : ILogEventFilter
{
    public const string NearbyPath = "/api/v1/commercial-services/nearby";
    private static readonly string[] PathProperties = ["Path", "RequestPath"];

    public bool IsEnabled(LogEvent logEvent)
    {
        if (!logEvent.Properties.TryGetValue("QueryString", out var query)
            || string.IsNullOrEmpty(Unquote(query)))
            return true;

        foreach (var name in PathProperties)
        {
            if (logEvent.Properties.TryGetValue(name, out var path)
                && string.Equals(Unquote(path).TrimEnd('/'), NearbyPath, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static string Unquote(LogEventPropertyValue value) =>
        value is ScalarValue { Value: var raw } ? raw?.ToString() ?? string.Empty : value.ToString().Trim('"');
}