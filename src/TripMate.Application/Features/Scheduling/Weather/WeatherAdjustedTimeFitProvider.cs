using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Routing;
using TripMate.Application.Features.Scheduling.TimeOfDay;

namespace TripMate.Application.Features.Scheduling.Weather;

/// <summary>
/// Lowers the time-of-day factor of a place during its bad-weather hours (UC-10 A3, W3). A visit that overlaps part of
/// an hour gets that share of the penalty, the rule <see cref="RealTimeFitProvider"/> uses for its windows. The
/// weather only lowers a score, so the upper bounds of the inner provider stay valid and are returned unchanged.
/// </summary>
public sealed class WeatherAdjustedTimeFitProvider : ITimeFitProvider
{
    private const double MinFactor = 0.2;
    private const double MaxFactorLimit = 1.5;

    private readonly ITimeFitProvider _inner;
    private readonly TimeFitWindow[][] _windows;

    internal WeatherAdjustedTimeFitProvider(ITimeFitProvider inner, TimeFitWindow[][] windows)
    {
        _inner = inner;
        _windows = windows;
    }

    public double Factor(int node, int startMin, int endMin)
    {
        var factor = _inner.Factor(node, startMin, endMin);
        var duration = endMin - startMin;
        if ((uint)node >= (uint)_windows.Length || duration <= 0)
        {
            return factor;
        }

        var weather = 1.0;
        foreach (var window in _windows[node])
        {
            var overlap = Math.Min(endMin, window.Close) - Math.Max(startMin, window.Open);
            if (overlap > 0)
            {
                weather *= 1.0 + (window.Factor - 1.0) * overlap / duration;
            }
        }

        return weather == 1.0 ? factor : Math.Clamp(factor * weather, MinFactor, MaxFactorLimit);
    }

    public double MaxFactor(int node) => _inner.MaxFactor(node);

    public double MaxFactorFrom(int node, int fromMinute) => _inner.MaxFactorFrom(node, fromMinute);
}

/// <summary>Wraps the time-fit factory of a generation with the weather of its places.</summary>
public sealed class WeatherAdjustedTimeFitProviderFactory(ITimeFitProviderFactory inner, SchedulingWeather weather)
    : ITimeFitProviderFactory
{
    private readonly ITimeFitProviderFactory _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly SchedulingWeather _weather = weather ?? throw new ArgumentNullException(nameof(weather));

    public ITimeFitProvider Create(RoutingContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var provider = _inner.Create(ctx);
        if (_weather.IsEmpty)
        {
            return provider;
        }

        var windows = new TimeFitWindow[ctx.Nodes.Count][];
        var any = false;
        for (var node = 0; node < windows.Length; node++)
        {
            windows[node] = _weather.For(ctx.Nodes[node].Candidate.Id)
                .Select(penalty => new TimeFitWindow(
                    ToModelMinute(penalty.StartUtc, ctx.Input.StartAtUtc),
                    ToModelMinute(penalty.EndUtc, ctx.Input.StartAtUtc),
                    penalty.Factor))
                .Where(window => window.Close > window.Open && window.Factor < 1.0)
                .ToArray();
            any |= windows[node].Length > 0;
        }

        return any ? new WeatherAdjustedTimeFitProvider(provider, windows) : provider;
    }

    private static int ToModelMinute(DateTimeOffset utc, DateTimeOffset startAtUtc) =>
        (int)Math.Floor((utc - startAtUtc).TotalMinutes);
}
