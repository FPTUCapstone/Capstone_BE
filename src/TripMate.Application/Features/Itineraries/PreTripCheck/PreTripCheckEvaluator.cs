using System.Globalization;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.PreTripCheck;

public interface IPreTripCheckEvaluator
{
    /// <returns><c>null</c> when the itinerary has no timed Visit stop with a POI.</returns>
    Task<PreTripCheckResult?> EvaluateAsync(long itineraryId, CancellationToken cancellationToken);
}

/// <summary>
/// TM-234 risk evaluation of one itinerary version. Closures are always checked; the weather part needs the
/// feature flag and a forecast for every hour a stop touches, and is otherwise skipped (spec P8). A weather failure
/// never fails the evaluation, and the weather is never guessed.
/// </summary>
public sealed class PreTripCheckEvaluator(
    IApplicationDbContext dbContext,
    IDayForecastProvider forecastProvider,
    IOptions<PreTripCheckOptions> options,
    ILogger<PreTripCheckEvaluator> logger)
    : IPreTripCheckEvaluator
{
    public async Task<PreTripCheckResult?> EvaluateAsync(long itineraryId, CancellationToken cancellationToken)
    {
        var stops = await LoadStopsAsync(itineraryId, cancellationToken);
        if (stops.Count == 0)
        {
            return null;
        }

        var hoursByStop = await LoadWeatherAsync(itineraryId, stops, cancellationToken);
        var weatherAvailable = hoursByStop is not null;

        var flagged = new List<PreTripStopRiskDto>();
        foreach (var stop in stops)
        {
            var risks = new List<PreTripRiskDto>();
            if (PreTripRiskRules.Closure(
                    stop.Status,
                    stop.OpeningHours,
                    stop.ArrivalUtc,
                    stop.DepartureUtc,
                    stop.OpeningBreaks,
                    stop.OpeningExceptions) is { } closure)
            {
                risks.Add(closure);
            }

            if (hoursByStop is not null
                && stop.IndoorOutdoor == IndoorOutdoorType.Outdoor
                && PreTripRiskRules.IsStorm(hoursByStop[stop.ItemId]))
            {
                risks.Add(PreTripRiskRules.Storm());
            }

            if (risks.Count > 0)
            {
                flagged.Add(new PreTripStopRiskDto(stop.ItemId, stop.PoiId, stop.Name, risks));
            }
        }

        IReadOnlyList<WeatherTipDto> tips = [];
        if (hoursByStop is not null)
        {
            // A storm is reported per outdoor stop above, so only the Info tips are kept for the day.
            var allHours = hoursByStop.Values.SelectMany(hours => hours).Distinct().ToArray();
            tips = WeatherTipRules.Evaluate(allHours).Tips
                .Where(tip => tip.Severity == WeatherTipRules.InfoSeverity)
                .ToArray();
        }

        var date = stops.Min(stop => stop.ArrivalUtc)
            .ToOffset(PreTripRiskRules.LocalOffset)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new PreTripCheckResult(itineraryId, date, weatherAvailable, flagged, tips);
    }

    private async Task<List<Stop>> LoadStopsAsync(long itineraryId, CancellationToken cancellationToken)
    {
        var items = await dbContext.ItineraryItems
            .AsNoTracking()
            .Include(item => item.PointOfInterest!)
            .ThenInclude(poi => poi.OpeningHours)
            .Include(item => item.PointOfInterest!)
            .ThenInclude(poi => poi.OpeningBreaks)
            .Include(item => item.PointOfInterest!)
            .ThenInclude(poi => poi.OpeningExceptions.Where(
                exception => exception.Date >= TripMate.Application.Features.Scheduling.Common.RecentSpecialDays.Cutoff()))
            .Where(item => item.ItineraryId == itineraryId
                && item.Kind == ItineraryItemKind.Visit
                && item.PlannedArrivalUtc != null
                && item.PlannedDepartureUtc != null
                && item.PointOfInterest != null)
            .OrderBy(item => item.SequenceNo)
            .ToListAsync(cancellationToken);

        return items
            .Select(item => new Stop(
                item.Id,
                item.PointOfInterest!.Id,
                item.PointOfInterest.Name,
                item.PlannedArrivalUtc!.Value,
                item.PlannedDepartureUtc!.Value,
                item.PointOfInterest.Status,
                item.PointOfInterest.IndoorOutdoor,
                item.PointOfInterest.OpeningHours.ToArray(),
                Cell.Of(item.PointOfInterest.Latitude, item.PointOfInterest.Longitude),
                item.PointOfInterest.OpeningBreaks.ToArray(),
                item.PointOfInterest.OpeningExceptions.ToArray()))
            .ToList();
    }

    /// <summary>The forecast hours each stop touches, or <c>null</c> when the weather part cannot be judged.</summary>
    private async Task<Dictionary<long, IReadOnlyList<HourlyForecast>>?> LoadWeatherAsync(
        long itineraryId,
        IReadOnlyList<Stop> stops,
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return null;
        }

        var cells = stops.Select(stop => stop.Cell).Distinct().ToArray();
        if (cells.Length > PreTripCheckOptions.MaxLocationCells)
        {
            return Unavailable(itineraryId, "too-many-locations");
        }

        IReadOnlyList<HourlyForecast>?[] series;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.ForecastTimeoutSeconds));
        try
        {
            series = await Task.WhenAll(cells.Select(cell =>
                forecastProvider.GetHourlyAsync(cell.Latitude, cell.Longitude, timeout.Token)));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unavailable(itineraryId, "timeout");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
                "Pre-trip check for itinerary {ItineraryId}: provider-error ({ExceptionType})",
                itineraryId, exception.GetType().Name);
            return null;
        }

        if (series.Any(hours => hours is null))
        {
            return Unavailable(itineraryId, "no-forecast");
        }

        var byCell = cells
            .Zip(series, (cell, hours) => (cell, hours: hours!
                .GroupBy(hour => hour.StartUtc)
                .ToDictionary(group => group.Key, group => group.First())))
            .ToDictionary(entry => entry.cell, entry => entry.hours);

        var result = new Dictionary<long, IReadOnlyList<HourlyForecast>>();
        foreach (var stop in stops)
        {
            var hours = new List<HourlyForecast>();
            foreach (var hourStart in WeatherTipRules.HourStartsCovering(stop.ArrivalUtc, stop.DepartureUtc))
            {
                if (!byCell[stop.Cell].TryGetValue(hourStart, out var hour))
                {
                    return Unavailable(itineraryId, "out-of-range");
                }

                hours.Add(hour);
            }

            result[stop.ItemId] = hours;
        }

        return result;
    }

    private Dictionary<long, IReadOnlyList<HourlyForecast>>? Unavailable(long itineraryId, string reason)
    {
        logger.LogInformation("Pre-trip check for itinerary {ItineraryId}: weather {Reason}", itineraryId, reason);
        return null;
    }

    private sealed record Stop(
        long ItemId,
        long PoiId,
        string Name,
        DateTimeOffset ArrivalUtc,
        DateTimeOffset DepartureUtc,
        PointOfInterestStatus Status,
        IndoorOutdoorType IndoorOutdoor,
        IReadOnlyCollection<PoiOpeningHour> OpeningHours,
        Cell Cell,
        IReadOnlyCollection<PoiOpeningBreak> OpeningBreaks,
        IReadOnlyCollection<PoiOpeningException> OpeningExceptions);

    /// <summary>About 11 km wide, the same cell as <c>weather-tips</c>, so both share the provider cache.</summary>
    private readonly record struct Cell(decimal Latitude, decimal Longitude)
    {
        public static Cell Of(decimal latitude, decimal longitude) => new(
            Math.Round(latitude, 1, MidpointRounding.AwayFromZero),
            Math.Round(longitude, 1, MidpointRounding.AwayFromZero));
    }
}