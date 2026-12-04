using FluentAssertions;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.LocationShares;

public sealed class LocationShareAndPushTests
{
    [Fact]
    public void ConversationLocationSession_SupportsAllKindsAndClearsPositionOnDisable()
    {
        var now = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
        var session = ConversationLocationSession.Create(ConversationLocationSession.Direct, 42, 7, true, now);

        session.SessionVersion.Should().NotBeNullOrEmpty();
        session.PublishPosition(16.0544m, 108.2022m, now.AddSeconds(5));
        session.Latitude.Should().Be(16.0544m);
        session.Longitude.Should().Be(108.2022m);

        session.SetEnabled(false, now.AddMinutes(1));
        session.Enabled.Should().BeFalse();
        session.SessionVersion.Should().BeNull();
        session.Latitude.Should().BeNull();
        session.Longitude.Should().BeNull();
        session.RecordedAtUtc.Should().BeNull();
    }

    [Fact]
    public void LocationShare_RejectsInvalidKindOrCoordinates()
    {
        var now = DateTimeOffset.UtcNow;
        var invalidKind = () => new LocationShare(
            Guid.NewGuid(), 1, Guid.NewGuid(), "unknown", 10, 20, "An", 16.0m, 108.0m, now);
        var invalidLat = () => new LocationShare(
            Guid.NewGuid(), 1, Guid.NewGuid(), LocationShare.Direct, 10, 20, "An", 95.0m, 108.0m, now);

        invalidKind.Should().Throw<ArgumentException>();
        invalidLat.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ChatPushMessageFormatter_TranslatesMarkersAndTruncatesLongMessages()
    {
        var shareGuid = Guid.NewGuid().ToString("D");

        ChatPushMessageFormatter.FormatPreview($"{ItineraryShare.MessagePrefix}{shareGuid}")
            .Should().Be("Đã chia sẻ một lịch trình");
        ChatPushMessageFormatter.FormatPreview($"{LocationShare.MessagePrefix}{shareGuid}")
            .Should().Be("Đã chia sẻ vị trí trực tiếp");
        ChatPushMessageFormatter.FormatPreview($"Xin chào {LocationShare.MessagePrefix}{shareGuid}")
            .Should().StartWith("Xin chào ");

        var longText = new string('a', 150);
        var preview = ChatPushMessageFormatter.FormatPreview(longText);
        preview.Length.Should().Be(ChatPushMessageFormatter.MaxPreviewLength);
        preview.Should().EndWith("…");
    }

    [Fact]
    public void ChatPushMessageFormatter_BuildsDirectAndGroupTitleBody()
    {
        var direct = new ChatPushNotificationPayload(
            ItineraryShare.Direct, 5, 10, 1, "Linh", "", "Hẹn 8h nhé", [2]);
        var (directTitle, directBody) = ChatPushMessageFormatter.BuildTitleAndBody(direct);
        directTitle.Should().Be("Linh");
        directBody.Should().Be("Hẹn 8h nhé");

        var group = new ChatPushNotificationPayload(
            ItineraryShare.TravelGroup, 9, 11, 1, "Linh", "Đà Nẵng 3N2Đ", $"{LocationShare.MessagePrefix}{Guid.NewGuid():D}", [2, 3]);
        var (groupTitle, groupBody) = ChatPushMessageFormatter.BuildTitleAndBody(group);
        groupTitle.Should().Be("Đà Nẵng 3N2Đ");
        groupBody.Should().Be("Linh: Đã chia sẻ vị trí trực tiếp");
    }
}
