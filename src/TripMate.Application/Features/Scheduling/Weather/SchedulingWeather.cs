namespace TripMate.Application.Features.Scheduling.Weather;

/// <summary>One forecast hour that lowers the score of a place: [<see cref="StartUtc"/>, <see cref="EndUtc"/>).</summary>
public sealed record WeatherPenalty(DateTimeOffset StartUtc, DateTimeOffset EndUtc, double Factor);

/// <summary>
/// The bad-weather hours of every affected place of one generation, keyed by POI id. Read at generation time and
/// never stored (UC-10 A3, W5).
/// </summary>
public sealed class SchedulingWeather(IReadOnlyDictionary<long, IReadOnlyList<WeatherPenalty>> penaltiesByPoiId)
{
    public static readonly SchedulingWeather None = new(new Dictionary<long, IReadOnlyList<WeatherPenalty>>());

    private readonly IReadOnlyDictionary<long, IReadOnlyList<WeatherPenalty>> _penaltiesByPoiId =
        penaltiesByPoiId ?? throw new ArgumentNullException(nameof(penaltiesByPoiId));

    public bool IsEmpty => _penaltiesByPoiId.Count == 0;

    public IReadOnlyList<WeatherPenalty> For(long poiId) =>
        _penaltiesByPoiId.TryGetValue(poiId, out var penalties) ? penalties : [];
}
