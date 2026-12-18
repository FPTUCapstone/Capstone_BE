using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Admin.SystemConfigs.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Create;

/// <summary>
/// The generation options and the routing a new trip is really planned with: the configured options with the
/// algorithm parameters an admin set in SystemConfigs (buffer time, motorbike speed). Creation and the preview both
/// resolve them here, so every offer of the preview is judged with the buffer and the travel times creation uses.
/// </summary>
internal sealed record EffectiveSchedulingSettings(
    SchedulingGenerationOptions Options,
    IRouteDurationProvider RouteDurationProvider)
{
    public static async Task<EffectiveSchedulingSettings> ResolveAsync(
        IApplicationDbContext dbContext,
        SchedulingGenerationOptions configuredOptions,
        IRouteDurationProvider routeDurationProvider,
        TransportMode transportMode,
        CancellationToken cancellationToken)
    {
        var (options, configuredMotorbikeSpeedKmh) =
            await ResolveAlgorithmConfigAsync(dbContext, configuredOptions, cancellationToken);

        IRouteDurationProvider routing = routeDurationProvider;
        if (transportMode == TransportMode.Motorbike
            && configuredMotorbikeSpeedKmh.HasValue
            && Math.Abs(configuredMotorbikeSpeedKmh.Value - AlgorithmParameterDefinitions.DefaultTravelSpeedKmhDefault) > 0.001)
        {
            var scaleFactor = AlgorithmParameterDefinitions.DefaultTravelSpeedKmhDefault / configuredMotorbikeSpeedKmh.Value;
            routing = new SpeedAdjustedRouteDurationProvider(routeDurationProvider, scaleFactor);
        }

        return new EffectiveSchedulingSettings(options, routing);
    }

    private static async Task<(SchedulingGenerationOptions Options, double? MotorbikeSpeedKmh)> ResolveAlgorithmConfigAsync(
        IApplicationDbContext dbContext,
        SchedulingGenerationOptions configuredOptions,
        CancellationToken cancellationToken)
    {
        var rows = await dbContext.SystemConfigs
            .AsNoTracking()
            .Where(c => c.ConfigKey == AlgorithmParameterDefinitions.BufferTimeMinutesKey
                || c.ConfigKey == AlgorithmParameterDefinitions.DefaultTravelSpeedKmhKey)
            .Select(c => new { c.ConfigKey, c.ConfigValue })
            .ToListAsync(cancellationToken);

        if (rows.Count == 0)
        {
            return (configuredOptions, null);
        }

        var bufferRow = rows.FirstOrDefault(r => r.ConfigKey == AlgorithmParameterDefinitions.BufferTimeMinutesKey);
        var speedRow = rows.FirstOrDefault(r => r.ConfigKey == AlgorithmParameterDefinitions.DefaultTravelSpeedKmhKey);

        SchedulingGenerationOptions effectiveOptions = configuredOptions;
        if (bufferRow is not null)
        {
            var configuredBuffer = AlgorithmParameterDefinitions.ParseBufferTimeMinutes(bufferRow.ConfigValue);
            if (configuredBuffer != configuredOptions.TransitionBufferMinutes)
            {
                effectiveOptions = new SchedulingGenerationOptions
                {
                    TransitionBufferMinutes = configuredBuffer,
                    FinalReturnBufferMinutes = configuredOptions.FinalReturnBufferMinutes,
                    MaxMatrixCandidates = configuredOptions.MaxMatrixCandidates,
                    EnableOptionalRouteOptimization = configuredOptions.EnableOptionalRouteOptimization,
                    MaxRouteOptimizationSeeds = configuredOptions.MaxRouteOptimizationSeeds,
                    MaxRouteEvaluations = configuredOptions.MaxRouteEvaluations,
                    SolverMode = configuredOptions.SolverMode,
                    MiniRouting = configuredOptions.MiniRouting,
                    Csp = configuredOptions.Csp,
                    DiversityCaps = configuredOptions.DiversityCaps,
                    FillCorridorKm = configuredOptions.FillCorridorKm,
                };
            }
        }

        double? configuredSpeed = speedRow is not null
            ? AlgorithmParameterDefinitions.ParseTravelSpeed(speedRow.ConfigValue)
            : null;

        return (effectiveOptions, configuredSpeed);
    }

    internal static RouteDurationMatrix ScaleDurations(RouteDurationMatrix matrix, double factor)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        if (!double.IsFinite(factor) || factor <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(factor), "Duration scale factor must be positive.");
        }

        var size = matrix.PointCount;
        var minutes = new int[size, size];
        var unreachable = matrix.HasUnreachablePairs ? new bool[size, size] : null;
        int[,]? meters = null;
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                if (!matrix.IsReachable(row, column))
                {
                    unreachable![row, column] = true;
                    continue;
                }

                var raw = matrix.GetMinutes(row, column);
                minutes[row, column] = row == column || raw <= 0
                    ? raw
                    : Math.Max(1, (int)Math.Round(raw * factor, MidpointRounding.AwayFromZero));

                var rawMeters = matrix.GetMeters(row, column);
                if (rawMeters.HasValue)
                {
                    meters ??= new int[size, size];
                    meters[row, column] = rawMeters.Value;
                }
            }
        }

        return RouteDurationMatrix.Create(minutes, unreachable, meters);
    }

    private sealed class SpeedAdjustedRouteDurationProvider(
        IRouteDurationProvider inner,
        double scaleFactor) : IRouteDurationProvider
    {
        public bool SupportsTransportMode(TransportMode transportMode) => inner.SupportsTransportMode(transportMode);

        public async Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            var matrix = await inner.GetMatrixAsync(points, transportMode, cancellationToken);
            return ScaleDurations(matrix, scaleFactor);
        }
    }
}