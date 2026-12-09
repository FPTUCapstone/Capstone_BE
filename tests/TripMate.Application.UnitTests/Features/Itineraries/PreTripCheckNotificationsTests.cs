using FluentAssertions;

using TripMate.Application.Features.Itineraries.PreTripCheck;
using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

public sealed class PreTripCheckNotificationsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Warning_BuildsAnInAppAndAPushRowWithTheStopCount()
    {
        var stops = new[]
        {
            new PreTripStopRiskDto(1, 11, "Bãi biển", [PreTripRiskRules.Storm()]),
            new PreTripStopRiskDto(2, 12, "Bảo tàng", [PreTripRiskRules.Storm()]),
        };
        var result = new PreTripCheckResult(55, "2026-12-10", true, stops, [Tip("Mang ô hoặc áo mưa")]);

        var notifications = PreTripCheckNotifications.Create(7, result, Now);

        notifications.Select(item => item.Channel).Should().Equal(NotificationChannel.InApp, NotificationChannel.Push);
        notifications.Should().AllSatisfy(item =>
        {
            item.UserId.Should().Be(7);
            item.Type.Should().Be(Notification.PreTripCheckType);
            item.RelatedEntityType.Should().Be(Notification.ItineraryRelatedEntityType);
            item.RelatedEntityId.Should().Be(55);
            item.Status.Should().Be(NotificationStatus.Pending);
            item.CreatedAtUtc.Should().Be(Now);
            item.Title.Should().Be(PreTripCheckNotifications.WarningTitle);
            item.Body.Should().Be(
                "2 điểm dừng có thể bị ảnh hưởng bởi thời tiết hoặc giờ mở cửa. Mở lịch trình để xem và đổi điểm.");
        });
    }

    [Fact]
    public void InfoOnly_JoinsAtMostThreeTips()
    {
        var tips = new[] { Tip("Mang ô"), Tip("Kem chống nắng"), Tip("Áo khoác"), Tip("Uống đủ nước") };
        var result = new PreTripCheckResult(55, "2026-12-10", true, [], tips);

        var notifications = PreTripCheckNotifications.Create(7, result, Now);

        notifications.Should().HaveCount(2);
        notifications.Should().AllSatisfy(item =>
        {
            item.Title.Should().Be(PreTripCheckNotifications.InfoOnlyTitle);
            item.Body.Should().Be("Mang ô · Kem chống nắng · Áo khoác");
        });
    }

    [Fact]
    public void NoRiskAndWeatherUnavailable_SendNothing()
    {
        PreTripCheckNotifications.Create(7, new PreTripCheckResult(55, "2026-12-10", true, [], []), Now)
            .Should().BeEmpty();
        PreTripCheckNotifications.Create(7, new PreTripCheckResult(55, "2026-12-10", false, [], []), Now)
            .Should().BeEmpty();
    }

    private static WeatherTipDto Tip(string text) => new("weather_tip.x", WeatherTipRules.InfoSeverity, text);
}