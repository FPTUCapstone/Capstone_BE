using TripMate.Domain.Constants;

namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>
/// Giới hạn số điểm dừng tự chọn tối đa cho từng nhóm đa dạng (UC-10 C7, ADR-003).
/// </summary>
public sealed class DiversityCapOptions
{
    public const string SectionName = "SchedulingGeneration:DiversityCaps";

    /// <summary>Mặc định khi nhóm nằm trong sở thích du khách.</summary>
    public int DefaultLoved { get; init; } = 2;

    /// <summary>Mặc định khi nhóm không nằm trong sở thích du khách.</summary>
    public int DefaultOther { get; init; } = 1;

    /// <summary>
    /// Ghi đè giới hạn theo tên nhóm đa dạng (hoặc tên danh mục chuẩn thuộc nhóm đó).
    /// Mặc định: Heritage, Beach, Relaxation và Culture &amp; Museum (bảo tàng) bị chặn ở 1 ngay cả khi nằm trong sở thích.
    /// </summary>
    public Dictionary<string, DiversityGroupCapLimit> GroupOverrides { get; init; } = CreateDefaultOverrides();

    public static DiversityCapOptions Default { get; } = new();

    public static Dictionary<string, DiversityGroupCapLimit> CreateDefaultOverrides() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            [PoiCategoryNames.Heritage] = new() { Loved = 1, Other = 1 },
            [PoiCategoryNames.Beach] = new() { Loved = 1, Other = 1 },
            [PoiCategoryNames.Relaxation] = new() { Loved = 1, Other = 1 },
            [PoiCategoryNames.CulturalGroup] = new() { Loved = 1, Other = 1 },
        };

    /// <summary>Trả về giới hạn cơ bản (chưa cộng nới lỏng) cho <paramref name="diversityGroupName"/>.</summary>
    public int GetBaseCap(string diversityGroupName, bool isLoved)
    {
        if (GroupOverrides is not null && !string.IsNullOrWhiteSpace(diversityGroupName))
        {
            if (GroupOverrides.TryGetValue(diversityGroupName, out var exact) && exact is not null)
            {
                return Resolve(exact, isLoved);
            }

            foreach (var (key, value) in GroupOverrides)
            {
                if (value is null || string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                if (string.Equals(PoiCategoryNames.GetDiversityGroup(key), diversityGroupName, StringComparison.OrdinalIgnoreCase))
                {
                    return Resolve(value, isLoved);
                }
            }
        }

        return isLoved ? DefaultLoved : DefaultOther;
    }

    private int Resolve(DiversityGroupCapLimit limit, bool isLoved) =>
        isLoved
            ? limit.Loved ?? DefaultLoved
            : limit.Other ?? DefaultOther;
}

/// <summary>Giới hạn ghi đè cho một nhóm đa dạng trong <see cref="DiversityCapOptions.GroupOverrides"/>.</summary>
public sealed class DiversityGroupCapLimit
{
    public int? Loved { get; init; }

    public int? Other { get; init; }
}