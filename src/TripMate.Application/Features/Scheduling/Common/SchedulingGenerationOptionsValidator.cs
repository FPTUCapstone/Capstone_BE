using Microsoft.Extensions.Options;

namespace TripMate.Application.Features.Scheduling.Common;

public sealed class SchedulingGenerationOptionsValidator : IValidateOptions<SchedulingGenerationOptions>
{
    public ValidateOptionsResult Validate(string? name, SchedulingGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.TransitionBufferMinutes < 0)
        {
            failures.Add($"{nameof(options.TransitionBufferMinutes)} must be non-negative.");
        }

        if (options.FinalReturnBufferMinutes < 0)
        {
            failures.Add($"{nameof(options.FinalReturnBufferMinutes)} must be non-negative.");
        }

        if (options.WalkingBufferMinutes < 0)
        {
            failures.Add($"{nameof(options.WalkingBufferMinutes)} must be non-negative.");
        }

        if (options.CarParkingExtraMinutes < 0)
        {
            failures.Add($"{nameof(options.CarParkingExtraMinutes)} must be non-negative.");
        }

        ValidateTraffic(failures, options.Traffic);

        if (options.MaxMatrixCandidates < SchedulingGenerationOptions.MinimumMaxMatrixCandidates)
        {
            failures.Add($"{nameof(options.MaxMatrixCandidates)} must be at least {SchedulingGenerationOptions.MinimumMaxMatrixCandidates}.");
        }

        if (options.MaxRouteOptimizationSeeds is < SchedulingGenerationOptions.MinRouteOptimizationSeeds or > SchedulingGenerationOptions.MaxAllowedRouteOptimizationSeeds)
        {
            failures.Add($"{nameof(options.MaxRouteOptimizationSeeds)} must be between {SchedulingGenerationOptions.MinRouteOptimizationSeeds} and {SchedulingGenerationOptions.MaxAllowedRouteOptimizationSeeds}.");
        }

        if (options.MaxRouteEvaluations is < SchedulingGenerationOptions.MinRouteEvaluations or > SchedulingGenerationOptions.MaxAllowedRouteEvaluations)
        {
            failures.Add($"{nameof(options.MaxRouteEvaluations)} must be between {SchedulingGenerationOptions.MinRouteEvaluations} and {SchedulingGenerationOptions.MaxAllowedRouteEvaluations}.");
        }

        if (!Enum.IsDefined(options.SolverMode))
        {
            failures.Add($"{nameof(options.SolverMode)} must be one of {string.Join(", ", Enum.GetNames<SchedulingSolverMode>())}.");
        }

        const string csp = nameof(SchedulingGenerationOptions.Csp);
        AddIfNotPositive(failures, csp, nameof(options.Csp.MaxNodes), options.Csp.MaxNodes);
        AddIfNotPositive(failures, csp, nameof(options.Csp.TimeLimitMilliseconds), options.Csp.TimeLimitMilliseconds);
        AddIfNotPositive(failures, csp, nameof(options.Csp.MaxOptionalDomainSize), options.Csp.MaxOptionalDomainSize);
        AddIfNotPositive(failures, csp, nameof(options.Csp.MaxStops), options.Csp.MaxStops);
        AddIfNotPositive(failures, csp, nameof(options.Csp.FinalCandidatesToValidate), options.Csp.FinalCandidatesToValidate);
        AddIfNotPositive(failures, csp, nameof(options.Csp.WeightedMaxNodes), options.Csp.WeightedMaxNodes);

        // MiniRouting dùng cho cả SolverMode.MiniRouting lẫn mức phạt bỏ điểm và bước polish của CSP.
        const string miniRouting = nameof(SchedulingGenerationOptions.MiniRouting);
        var routing = options.MiniRouting;
        AddIfNotPositive(failures, miniRouting, nameof(routing.MaxSkipPenaltyMinutes), routing.MaxSkipPenaltyMinutes);
        AddIfNotPositive(failures, miniRouting, nameof(routing.MaxGlsIterations), routing.MaxGlsIterations);
        AddIfNotPositive(failures, miniRouting, nameof(routing.TimeLimitMilliseconds), routing.TimeLimitMilliseconds);
        AddIfNotPositive(failures, miniRouting, nameof(routing.MaxOrOptSegmentLength), routing.MaxOrOptSegmentLength);
        AddIfNotPositive(failures, miniRouting, nameof(routing.FinalCandidatesToValidate), routing.FinalCandidatesToValidate);
        if (!double.IsFinite(routing.GlsLambdaFactor) || routing.GlsLambdaFactor < 0)
        {
            failures.Add($"{miniRouting}.{nameof(routing.GlsLambdaFactor)} must be a finite, non-negative number.");
        }

        const string diversityCaps = nameof(SchedulingGenerationOptions.DiversityCaps);
        var caps = options.DiversityCaps;
        if (caps is null)
        {
            failures.Add($"{diversityCaps} must not be null.");
        }
        else
        {
            AddIfNotPositive(failures, diversityCaps, nameof(caps.DefaultLoved), caps.DefaultLoved);
            AddIfNotPositive(failures, diversityCaps, nameof(caps.DefaultOther), caps.DefaultOther);

            if (caps.GroupOverrides is not null)
            {
                foreach (var (groupName, limit) in caps.GroupOverrides)
                {
                    if (string.IsNullOrWhiteSpace(groupName))
                    {
                        failures.Add($"{diversityCaps}.{nameof(caps.GroupOverrides)} contains a null or empty group name.");
                        continue;
                    }

                    if (limit is null)
                    {
                        failures.Add($"{diversityCaps}.{nameof(caps.GroupOverrides)}[{groupName}] must not be null.");
                        continue;
                    }

                    if (limit.Loved is null && limit.Other is null)
                    {
                        failures.Add($"{diversityCaps}.{nameof(caps.GroupOverrides)}[{groupName}] must specify at least Loved or Other.");
                        continue;
                    }

                    AddIfNotPositive(failures, $"{diversityCaps}.{nameof(caps.GroupOverrides)}[{groupName}]", nameof(limit.Loved), limit.Loved);
                    AddIfNotPositive(failures, $"{diversityCaps}.{nameof(caps.GroupOverrides)}[{groupName}]", nameof(limit.Other), limit.Other);
                }
            }
        }

        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;
    }

    private static void ValidateTraffic(List<string> failures, TrafficOptions? traffic)
    {
        const string section = nameof(SchedulingGenerationOptions.Traffic);
        if (traffic is null)
        {
            failures.Add($"{section} must not be null.");
            return;
        }

        for (var index = 0; index < traffic.Periods.Length; index++)
        {
            var period = traffic.Periods[index];
            var name = $"{section}.{nameof(traffic.Periods)}[{index}]";
            if (period is null)
            {
                failures.Add($"{name} must not be null.");
                continue;
            }

            if (period.Factor is < TrafficOptions.MinFactor or > TrafficOptions.MaxFactor)
            {
                failures.Add($"{name}.{nameof(period.Factor)} must be between {TrafficOptions.MinFactor} and {TrafficOptions.MaxFactor}.");
            }

            if (period.From >= period.To)
            {
                failures.Add($"{name}.{nameof(period.From)} must be earlier than {nameof(period.To)}.");
            }

            if (period.Days.Length == 0 || period.Days.Any(day => day is < 0 or > 6))
            {
                failures.Add($"{name}.{nameof(period.Days)} must list days from 0 (Sunday) to 6 (Saturday).");
            }
        }
    }

    /// <summary>Null là hợp lệ (giới hạn không đặt); khi đặt thì phải dương.</summary>
    private static void AddIfNotPositive(List<string> failures, string section, string option, int? value)
    {
        if (value <= 0)
        {
            failures.Add($"{section}.{option} must be greater than zero.");
        }
    }
}