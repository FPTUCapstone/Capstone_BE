using System.Globalization;
using System.Text;

namespace TripMate.Domain.Constants;

public static class PoiCategoryNames
{
    public const string Adventure = "Adventure";
    public const string Architecture = "Architecture";
    public const string Beach = "Beach";
    public const string Culture = "Culture";
    public const string FoodAndDrink = "Food & Drink";
    public const string General = "General";
    public const string Heritage = "Heritage";
    public const string History = "History";
    public const string Museum = "Museum";
    public const string NaturalAttraction = "Natural attraction";
    public const string Nature = "Nature";
    public const string Relaxation = "Relaxation";
    public const string Shopping = "Shopping";
    public const string ThemePark = "Theme park";
    public const string WaterPark = "Water park";
    public const string Accommodation = "Accommodation";

    public const string AdventureGroup = "Adventure";
    public const string CulturalGroup = "Culture & Museum";
    public const string NatureGroup = "Nature & Natural attraction";

    private static readonly IReadOnlyDictionary<string, string> VietnameseDisplayAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Bãi biển"] = Beach,
            ["Biển"] = Beach,
            ["Thiên nhiên"] = Nature,
            ["Điểm tham quan thiên nhiên"] = NaturalAttraction,
            ["Điểm tham quan tự nhiên"] = NaturalAttraction,
            ["Thư giãn"] = Relaxation,
            ["Danh lam & Di sản"] = Heritage,
            ["Lịch sử"] = History,
            ["Bảo tàng"] = Museum,
            ["Kiến trúc"] = Architecture,
            ["Mua sắm"] = Shopping,
            ["Giải trí"] = Adventure,
            ["Công viên chủ đề"] = ThemePark,
            ["Công viên nước"] = WaterPark,
            ["Văn hóa"] = Culture,
        };

    /// <summary>
    /// Vietnamese names stored in <c>catalog.POICategories</c> mapped to canonical names, keyed by <see cref="Fold"/>
    /// so accents and case do not matter. "Lưu trú" (accommodation) is intentionally absent: it is not a visit category.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> VietnameseAliases =
        VietnameseDisplayAliases
            .GroupBy(entry => Fold(entry.Key), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> AllCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Adventure,
        Architecture,
        Beach,
        Culture,
        FoodAndDrink,
        Heritage,
        History,
        Museum,
        NaturalAttraction,
        Nature,
        Relaxation,
        Shopping,
        ThemePark,
        WaterPark,
    };

    public static readonly string[] FoodAndDrinkAliases =
    [
        FoodAndDrink,
        "Food and Drink",
        "Ẩm thực",
        "Ăn uống",
        "Restaurant",
        "Nhà hàng",
        "Quán ăn",
        "Café",
        "Cafe",
        "Coffee",
    ];

    public static readonly string[] AccommodationAliases =
    [
        "Hotel",
        "Khách sạn",
        "Lưu trú",
        "Accommodation",
        "Resort",
        "Homestay",
    ];

    public static readonly string[] VehicleRentalAliases =
    [
        "Vehicle",
        "Vehicle Rental",
        "VehicleRental",
        "Thuê xe",
        "Thuê phương tiện",
    ];

    /// <summary>
    /// Places that are not sightseeing (universities, stations, rentals, sports grounds, hospitals, public offices),
    /// keyed by <see cref="Fold"/>. A traveler may still choose or add one; the system never suggests one.
    /// </summary>
    private static readonly HashSet<string> NonSightseeingFolded =
        new[]
        {
            "Giáo dục", "Education",
            "Giao thông", "Transport", "Transportation",
            "Thể thao", "Sports",
            "Y tế", "Healthcare", "Medical",
            "Dịch vụ công cộng", "Public Service", "Public Services",
        }
        .Concat(VehicleRentalAliases)
        .Select(Fold)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>Recognizes non-sightseeing categories in either language, ignoring case and accents.</summary>
    public static bool IsNonSightseeing(string? categoryName) =>
        NonSightseeingFolded.Contains(Fold(categoryName));

    /// <summary>Recognizes restaurant and café category aliases used by planning and cost rules.</summary>
    public static bool IsFoodAndDrink(string? categoryName) =>
        MatchesAnyAlias(categoryName, FoodAndDrinkAliases);

    public static bool IsAccommodation(string? categoryName) =>
        MatchesAnyAlias(categoryName, AccommodationAliases);

    /// <summary>Recognizes commercial POI categories (food &amp; drink, accommodation, vehicle rental).</summary>
    public static bool IsCommercialCategory(string? categoryName) =>
        IsFoodAndDrink(categoryName)
        || IsAccommodation(categoryName)
        || MatchesAnyAlias(categoryName, VehicleRentalAliases);

    private static bool MatchesAnyAlias(string? categoryName, string[] aliases)
    {
        if (string.IsNullOrWhiteSpace(categoryName))
        {
            return false;
        }

        var trimmed = categoryName.Trim();
        foreach (var alias in aliases)
        {
            if (string.Equals(trimmed, alias, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// Ánh xạ tên danh mục về khóa chuẩn hóa trong PoiCategoryNames.AllCanonical.
    /// Nếu danh mục là null hoặc rỗng, trả về "General".
    /// </summary>
    public static string NormalizeToCanonical(string? categoryName)
    {
        if (string.IsNullOrWhiteSpace(categoryName))
        {
            return General;
        }

        var trimmed = categoryName.Trim();
        if (VietnameseDisplayAliases.TryGetValue(trimmed, out var translated))
        {
            return translated;
        }
        foreach (var canonical in AllCanonical)
        {
            if (string.Equals(trimmed, canonical, StringComparison.OrdinalIgnoreCase))
            {
                return canonical;
            }
        }

        if (IsFoodAndDrink(trimmed))
        {
            return FoodAndDrink;
        }

        if (string.Equals(trimmed, "NaturalAttraction", StringComparison.OrdinalIgnoreCase))
        {
            return NaturalAttraction;
        }

        if (TryGetVietnameseCanonical(trimmed, out var vietnameseCanonical))
        {
            return vietnameseCanonical;
        }

        return trimmed;
    }

    /// <summary>Names usable in SQL predicates while English and Vietnamese rows coexist.</summary>
    public static string[] GetAcceptedNames(string categoryName)
    {
        var canonical = NormalizeToCanonical(categoryName);
        if (canonical == FoodAndDrink) return FoodAndDrinkAliases.ToArray();
        return VietnameseDisplayAliases.Where(alias => alias.Value == canonical)
            .Select(alias => alias.Key)
            .Prepend(canonical)
            .Append(categoryName.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Maps a Vietnamese category name (accent/case-insensitive) to its canonical name.</summary>
    public static bool TryGetVietnameseCanonical(string? categoryName, out string canonical)
    {
        if (VietnameseAliases.TryGetValue(Fold(categoryName), out var found))
        {
            canonical = found;
            return true;
        }

        canonical = string.Empty;
        return false;
    }

    /// <summary>Lower-cases, trims and strips Vietnamese diacritics (including đ → d) for alias lookups.</summary>
    public static string Fold(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var decomposed = value.Trim().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            builder.Append(character is 'đ' or 'Đ' ? 'd' : character);
        }

        return builder.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// Returns the diversity group name for the given POI category.
    /// Diminishing marginal utility discount (gamma) and C7 caps are shared across categories in the same group:
    /// - Legacy Culture and Museum share "Culture &amp; Museum" (Heritage, History, Architecture stay independent).
    /// - Nature and Natural attraction share "Nature &amp; Natural attraction".
    /// - Adventure, Theme park and Water park share "Adventure".
    /// - Every other category (Beach, Heritage, History, Architecture, Relaxation, Shopping, Food &amp; Drink) is independent.
    /// Null/whitespace category resolves to "General" (exempt from discount and C7).
    /// </summary>
    public static string GetDiversityGroup(string? categoryName)
    {
        var canonical = NormalizeToCanonical(categoryName);
        if (string.Equals(canonical, Culture, StringComparison.OrdinalIgnoreCase)
            || string.Equals(canonical, Museum, StringComparison.OrdinalIgnoreCase))
        {
            return CulturalGroup;
        }

        if (string.Equals(canonical, Nature, StringComparison.OrdinalIgnoreCase)
            || string.Equals(canonical, NaturalAttraction, StringComparison.OrdinalIgnoreCase))
        {
            return NatureGroup;
        }

        if (string.Equals(canonical, Adventure, StringComparison.OrdinalIgnoreCase)
            || string.Equals(canonical, ThemePark, StringComparison.OrdinalIgnoreCase)
            || string.Equals(canonical, WaterPark, StringComparison.OrdinalIgnoreCase))
        {
            return AdventureGroup;
        }

        return canonical;
    }

    /// <summary>
    /// Returns true when any canonical category belonging to <paramref name="diversityGroupName"/>
    /// is present in <paramref name="lovedCategories"/> (case-insensitive).
    /// </summary>
    public static bool IsDiversityGroupLoved(string diversityGroupName, IReadOnlySet<string>? lovedCategories)
    {
        if (string.IsNullOrWhiteSpace(diversityGroupName) || lovedCategories is null || lovedCategories.Count == 0)
        {
            return false;
        }

        foreach (var raw in lovedCategories)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (string.Equals(GetDiversityGroup(raw), diversityGroupName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}