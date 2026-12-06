namespace TripMate.Domain.Constants;

/// <summary>
/// Vietnamese interest/tag names (as stored in <c>catalog.Tags</c> and in older traveler profiles) mapped to the
/// English interest keys the scheduler and <c>TagToCategory</c> use. Unknown names return null.
/// </summary>
public static class InterestTagAliases
{
    private static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [PoiCategoryNames.Fold("Biển")] = "beach",
        [PoiCategoryNames.Fold("Thiên nhiên")] = "nature",
        [PoiCategoryNames.Fold("Kiến trúc")] = "architecture",
        [PoiCategoryNames.Fold("Lịch sử")] = "history",
        [PoiCategoryNames.Fold("Văn hóa")] = "culture",
        [PoiCategoryNames.Fold("Di sản")] = "heritage",
        [PoiCategoryNames.Fold("Bảo tàng")] = "museum",
        [PoiCategoryNames.Fold("Mua sắm")] = "shopping",
        [PoiCategoryNames.Fold("Thư giãn")] = "relaxation",
        [PoiCategoryNames.Fold("Chụp ảnh")] = "photography",
        [PoiCategoryNames.Fold("Chụp ảnh đẹp")] = "photography",
        [PoiCategoryNames.Fold("Phiêu lưu")] = "adventure",
        [PoiCategoryNames.Fold("Ẩm thực")] = "culinary",
        [PoiCategoryNames.Fold("Ngắm bình minh")] = "sunrise",
        [PoiCategoryNames.Fold("Về đêm")] = "nightlife",
        [PoiCategoryNames.Fold("Đêm")] = "nightlife",
    };

    /// <summary>Returns the English interest key for a Vietnamese name, or null when the name is not aliased.</summary>
    public static string? ToKey(string? name) =>
        Aliases.TryGetValue(PoiCategoryNames.Fold(name), out var key) ? key : null;
}