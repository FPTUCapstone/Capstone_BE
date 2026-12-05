using System.Globalization;

using Microsoft.Extensions.Options;

using TripMate.Domain.Constants;

namespace TripMate.Application.Features.Scheduling.TimeOfDay;

public sealed class TimeFitWindowRule
{
    public string? Start { get; init; }

    public string? End { get; init; }

    public double Factor { get; init; }

    public bool TryGetRange(out TimeOnly start, out TimeOnly end)
    {
        if (TryParseTime(Start, out start) && TryParseTime(End, out end) && end > start)
        {
            return true;
        }

        start = default;
        end = default;
        return false;
    }

    public static bool TryParseTime(string? value, out TimeOnly time)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            time = default;
            return false;
        }

        return TimeOnly.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }
}

public sealed class CategoryTimeFitProfile
{
    public List<TimeFitWindowRule> GoodWindows { get; init; } = [];

    public List<TimeFitWindowRule> AvoidWindows { get; init; } = [];
}

public sealed class TimeFitOptions
{
    public const string SectionName = "SchedulingGeneration:TimeFit";

    public static IReadOnlyDictionary<string, CategoryTimeFitProfile> DefaultCategoryProfiles { get; } =
        CreateDefaultCategoryProfiles();

    /// <summary>Phiên bản cấu hình tham số TimeFit.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>R1: Hệ số thưởng cơ bản bình minh (f = 1 + SunriseBonusFactor * SunriseFactor).</summary>
    public double SunriseBonusFactor { get; init; } = 0.3;

    /// <summary>R1: Số phút trước bình minh.</summary>
    public int SunriseBeforeMinutes { get; init; } = 45;

    /// <summary>R1: Số phút sau bình minh.</summary>
    public int SunriseAfterMinutes { get; init; } = 60;

    /// <summary>R2: Hệ số sáng mát cho địa điểm ngoài trời hoặc thiên nhiên.</summary>
    public double CoolMorningFactor { get; init; } = 1.10;

    /// <summary>R2: Giờ bắt đầu sáng mát.</summary>
    public TimeOnly CoolMorningStart { get; init; } = new(6, 0);

    /// <summary>R2: Giờ kết thúc sáng mát.</summary>
    public TimeOnly CoolMorningEnd { get; init; } = new(9, 30);

    /// <summary>R3: Hệ số phạt trưa nắng cho điểm ngoài trời không mái che.</summary>
    public double MiddayOutdoorFactor { get; init; } = 0.70;

    /// <summary>R3: Hệ số phạt trưa nắng cho điểm hỗn hợp (Mixed).</summary>
    public double MiddayMixedFactor { get; init; } = 0.85;

    /// <summary>R3: Giờ bắt đầu trưa nắng.</summary>
    public TimeOnly MiddayStart { get; init; } = new(11, 0);

    /// <summary>R3: Giờ kết thúc trưa nắng.</summary>
    public TimeOnly MiddayEnd { get; init; } = new(16, 0);

    /// <summary>R4: Hệ số thưởng hoàng hôn cho bãi biển hoặc điểm có ScenicScore >= 8.</summary>
    public double SunsetFactor { get; init; } = 1.20;

    /// <summary>R4: Số phút trước hoàng hôn.</summary>
    public int SunsetBeforeMinutes { get; init; } = 90;

    /// <summary>R4: Số phút sau hoàng hôn.</summary>
    public int SunsetAfterMinutes { get; init; } = 15;

    /// <summary>R6: Hệ số phạt tối cho điểm thiên nhiên ngoài trời.</summary>
    public double NightNatureFactor { get; init; } = 0.30;

    /// <summary>R6: Số phút sau hoàng hôn để bắt đầu khung giờ tối.</summary>
    public int NightAfterSunsetMinutes { get; init; } = 30;

    /// <summary>
    /// Khung giờ ưu tiên/tránh theo danh mục chuẩn cho điểm ngoài trời (Outdoor).
    /// Null dùng bảng mặc định <see cref="DefaultCategoryProfiles"/> để tránh trùng lặp phần tử khi bind từ cấu hình.
    /// </summary>
    public Dictionary<string, CategoryTimeFitProfile>? CategoryProfiles { get; init; }

    public IReadOnlyDictionary<string, CategoryTimeFitProfile> EffectiveCategoryProfiles =>
        CategoryProfiles ?? DefaultCategoryProfiles;

    public bool TryGetCategoryProfile(string? categoryName, out CategoryTimeFitProfile profile)
    {
        if (string.IsNullOrWhiteSpace(categoryName))
        {
            profile = null!;
            return false;
        }

        var profiles = EffectiveCategoryProfiles;
        if (profiles.Count == 0)
        {
            profile = null!;
            return false;
        }

        var canonical = PoiCategoryNames.NormalizeToCanonical(categoryName);
        if (profiles.TryGetValue(canonical, out var exact) && exact is not null)
        {
            profile = exact;
            return true;
        }

        foreach (var (key, value) in profiles)
        {
            if (value is not null
                && !string.IsNullOrWhiteSpace(key)
                && string.Equals(PoiCategoryNames.NormalizeToCanonical(key), canonical, StringComparison.OrdinalIgnoreCase))
            {
                profile = value;
                return true;
            }
        }

        profile = null!;
        return false;
    }

    public static Dictionary<string, CategoryTimeFitProfile> CreateDefaultCategoryProfiles() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            [PoiCategoryNames.Beach] = new()
            {
                GoodWindows =
                [
                    new() { Start = "05:00:00", End = "08:30:00", Factor = 1.15 },
                    new() { Start = "15:30:00", End = "18:00:00", Factor = 1.15 },
                ],
                AvoidWindows =
                [
                    new() { Start = "09:00:00", End = "15:00:00", Factor = 0.30 },
                ],
            },
            [PoiCategoryNames.Nature] = CreateNatureProfile(),
            [PoiCategoryNames.NaturalAttraction] = CreateNatureProfile(),
            [PoiCategoryNames.Relaxation] = new()
            {
                GoodWindows =
                [
                    new() { Start = "06:00:00", End = "09:00:00", Factor = 1.15 },
                    new() { Start = "16:00:00", End = "21:00:00", Factor = 1.15 },
                ],
                AvoidWindows =
                [
                    new() { Start = "11:00:00", End = "15:00:00", Factor = 0.70 },
                ],
            },
            [PoiCategoryNames.Architecture] = new()
            {
                GoodWindows =
                [
                    new() { Start = "06:00:00", End = "09:00:00", Factor = 1.15 },
                    new() { Start = "18:00:00", End = "22:00:00", Factor = 1.15 },
                ],
                AvoidWindows =
                [
                    new() { Start = "11:00:00", End = "15:00:00", Factor = 0.70 },
                ],
            },
        };

    private static CategoryTimeFitProfile CreateNatureProfile() =>
        new()
        {
            GoodWindows =
            [
                new() { Start = "06:00:00", End = "10:00:00", Factor = 1.15 },
                new() { Start = "15:00:00", End = "17:30:00", Factor = 1.15 },
            ],
            AvoidWindows =
            [
                new() { Start = "11:00:00", End = "15:00:00", Factor = 0.70 },
            ],
        };
}

public sealed class TimeFitOptionsValidator : IValidateOptions<TimeFitOptions>
{
    public ValidateOptionsResult Validate(string? name, TimeFitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.Version))
        {
            failures.Add($"{nameof(options.Version)} must not be null or empty.");
        }

        if (options.SunriseBonusFactor < 0)
        {
            failures.Add($"{nameof(options.SunriseBonusFactor)} must be non-negative.");
        }

        if (options.SunriseBeforeMinutes < 0)
        {
            failures.Add($"{nameof(options.SunriseBeforeMinutes)} must be non-negative.");
        }

        if (options.SunriseAfterMinutes < 0)
        {
            failures.Add($"{nameof(options.SunriseAfterMinutes)} must be non-negative.");
        }

        if (options.CoolMorningFactor <= 0)
        {
            failures.Add($"{nameof(options.CoolMorningFactor)} must be positive.");
        }

        if (options.CoolMorningEnd <= options.CoolMorningStart)
        {
            failures.Add($"{nameof(options.CoolMorningEnd)} must be greater than {nameof(options.CoolMorningStart)}.");
        }

        if (options.MiddayOutdoorFactor <= 0)
        {
            failures.Add($"{nameof(options.MiddayOutdoorFactor)} must be positive.");
        }

        if (options.MiddayMixedFactor <= 0)
        {
            failures.Add($"{nameof(options.MiddayMixedFactor)} must be positive.");
        }

        if (options.MiddayEnd <= options.MiddayStart)
        {
            failures.Add($"{nameof(options.MiddayEnd)} must be greater than {nameof(options.MiddayStart)}.");
        }

        if (options.SunsetFactor <= 0)
        {
            failures.Add($"{nameof(options.SunsetFactor)} must be positive.");
        }

        if (options.SunsetBeforeMinutes < 0)
        {
            failures.Add($"{nameof(options.SunsetBeforeMinutes)} must be non-negative.");
        }

        if (options.SunsetAfterMinutes < 0)
        {
            failures.Add($"{nameof(options.SunsetAfterMinutes)} must be non-negative.");
        }

        if (options.NightNatureFactor <= 0)
        {
            failures.Add($"{nameof(options.NightNatureFactor)} must be positive.");
        }

        if (options.NightAfterSunsetMinutes < 0)
        {
            failures.Add($"{nameof(options.NightAfterSunsetMinutes)} must be non-negative.");
        }

        if (options.CategoryProfiles is not null)
        {
            foreach (var (category, profile) in options.CategoryProfiles)
            {
                if (string.IsNullOrWhiteSpace(category))
                {
                    failures.Add($"{nameof(options.CategoryProfiles)} contains an empty category key.");
                    continue;
                }

                if (profile is null)
                {
                    failures.Add($"{nameof(options.CategoryProfiles)}['{category}'] must not be null.");
                    continue;
                }

                ValidateWindowList(failures, category, nameof(profile.GoodWindows), profile.GoodWindows);
                ValidateWindowList(failures, category, nameof(profile.AvoidWindows), profile.AvoidWindows);
            }
        }

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }

    private static void ValidateWindowList(
        List<string> failures,
        string category,
        string listName,
        List<TimeFitWindowRule>? windows)
    {
        if (windows is null)
        {
            return;
        }

        for (var i = 0; i < windows.Count; i++)
        {
            var window = windows[i];
            var prefix = $"{nameof(TimeFitOptions.CategoryProfiles)}['{category}'].{listName}[{i}]";
            if (window is null)
            {
                failures.Add($"{prefix} must not be null.");
                continue;
            }

            var startValid = TimeFitWindowRule.TryParseTime(window.Start, out var start);
            if (!startValid)
            {
                failures.Add($"{prefix}.{nameof(window.Start)} ('{window.Start}') must be a valid time.");
            }

            var endValid = TimeFitWindowRule.TryParseTime(window.End, out var end);
            if (!endValid)
            {
                failures.Add($"{prefix}.{nameof(window.End)} ('{window.End}') must be a valid time.");
            }

            if (startValid && endValid && end <= start)
            {
                failures.Add($"{prefix}.{nameof(window.End)} ({end}) must be greater than {nameof(window.Start)} ({start}).");
            }

            if (!double.IsFinite(window.Factor) || window.Factor <= 0)
            {
                failures.Add($"{prefix}.{nameof(window.Factor)} must be finite and positive.");
            }
        }
    }
}