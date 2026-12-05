using FluentAssertions;

using TripMate.Domain.Constants;

namespace TripMate.Application.UnitTests.Common;

public class PoiCategoryNamesTests
{
    [Theory]
    [InlineData("Bãi biển", PoiCategoryNames.Beach)]
    [InlineData("Biển", PoiCategoryNames.Beach)]
    [InlineData(" Văn hóa ", PoiCategoryNames.Culture)]
    [InlineData("Ẩm thực", PoiCategoryNames.FoodAndDrink)]
    [InlineData("Bảo tàng", PoiCategoryNames.Museum)]
    [InlineData("Thiên nhiên", PoiCategoryNames.Nature)]
    [InlineData("Điểm tham quan thiên nhiên", PoiCategoryNames.NaturalAttraction)]
    [InlineData("Điểm tham quan tự nhiên", PoiCategoryNames.NaturalAttraction)]
    [InlineData("Công viên chủ đề", PoiCategoryNames.ThemePark)]
    [InlineData("CÔNG VIÊN NƯỚC", PoiCategoryNames.WaterPark)]
    public void NormalizeToCanonical_VietnameseDatabaseName_RetainsInternalCategory(string name, string expected)
    {
        PoiCategoryNames.NormalizeToCanonical(name).Should().Be(expected);
        PoiCategoryNames.GetDiversityGroup(name).Should().Be(PoiCategoryNames.GetDiversityGroup(expected));
    }

    [Theory]
    [InlineData("Beach", "Bãi biển")]
    [InlineData("Culture", "Văn hóa")]
    [InlineData("Food & Drink", "Ẩm thực")]
    [InlineData("Museum", "Bảo tàng")]
    [InlineData("Nature", "Thiên nhiên")]
    [InlineData("Natural attraction", "Điểm tham quan thiên nhiên")]
    [InlineData("Theme park", "Công viên chủ đề")]
    [InlineData("Water park", "Công viên nước")]
    public void GetAcceptedNames_ForEitherLanguage_ContainsBothDatabaseNames(string english, string vietnamese)
    {
        PoiCategoryNames.GetAcceptedNames(english).Should().Contain(english).And.Contain(vietnamese);
        PoiCategoryNames.GetAcceptedNames(vietnamese).Should().Contain(english).And.Contain(vietnamese);
    }

    [Fact]
    public void GetAcceptedNames_UnknownCategory_DoesNotBroadenFilter()
    {
        PoiCategoryNames.GetAcceptedNames(" Custom category ").Should().Equal("Custom category");
    }

    [Theory]
    [InlineData("Food & Drink")]
    [InlineData("food & drink")]
    [InlineData("FOOD & DRINK")]
    [InlineData("Food and Drink")]
    [InlineData("Ẩm thực")]
    [InlineData("ẩm thực")]
    [InlineData("Ăn uống")]
    [InlineData("ăn uống")]
    [InlineData("Restaurant")]
    [InlineData("Nhà hàng")]
    [InlineData("Quán ăn")]
    public void IsFoodAndDrink_WhenMatchingSupportedFoodCategories_ReturnsTrue(string categoryName)
    {
        PoiCategoryNames.IsFoodAndDrink(categoryName).Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Theme park")]
    [InlineData("Hotel")]
    [InlineData("Attraction")]
    [InlineData("Natural attraction")]
    public void IsFoodAndDrink_WhenNotFoodCategory_ReturnsFalse(string? categoryName)
    {
        PoiCategoryNames.IsFoodAndDrink(categoryName).Should().BeFalse();
    }
}
