using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

public sealed class StayInquiryTests
{
    [Fact]
    public void Reply_changes_contact_status_only_and_cannot_be_overwritten()
    {
        var inquiry = new StayInquiry(12, 34, null, new DateOnly(2026, 11, 28), new DateOnly(2026, 11, 30),
            2, "Mai", "mai@example.com", null, Guid.NewGuid(), new string('A', 64), DateTimeOffset.UtcNow);

        Assert.Equal(StayInquiry.Sent, inquiry.Status);
        Assert.True(inquiry.TryReply(false, "Vui lòng gọi cho cơ sở."));
        Assert.Equal(StayInquiry.Replied, inquiry.Status);
        Assert.False(inquiry.TryReply(true, "Khác"));
        Assert.Equal("Vui lòng gọi cho cơ sở.", inquiry.Reply);
    }

    [Fact]
    public void Marking_offered_moves_a_sent_inquiry_to_replied_and_keeps_replied_but_never_reopens_a_declined_one()
    {
        var sent = NewInquiry();
        var replied = NewInquiry();
        replied.TryReply(false, "Vui lòng gọi cho cơ sở.");
        var declined = NewInquiry();
        declined.TryReply(true, "Hết phòng.");

        Assert.True(sent.TryMarkOffered());
        Assert.Equal(StayInquiry.Replied, sent.Status);
        Assert.Null(sent.Reply);
        Assert.True(replied.TryMarkOffered());
        Assert.Equal("Vui lòng gọi cho cơ sở.", replied.Reply);
        Assert.False(declined.TryMarkOffered());
        Assert.Equal(StayInquiry.Declined, declined.Status);
    }

    [Fact]
    public void Declining_is_allowed_from_sent_or_replied_but_cannot_overwrite_a_declined_inquiry()
    {
        var sent = NewInquiry();
        var replied = NewInquiry();
        replied.TryReply(false, "Đang kiểm tra phòng.");
        var declined = NewInquiry();
        declined.TryReply(true, "Hết phòng.");

        Assert.True(sent.TryDecline("  Hết phòng ngày khách chọn  "));
        Assert.Equal(StayInquiry.Declined, sent.Status);
        Assert.Equal("Hết phòng ngày khách chọn", sent.Reply);

        Assert.True(replied.TryDecline("Đã kín phòng."));
        Assert.Equal(StayInquiry.Declined, replied.Status);
        Assert.Equal("Đã kín phòng.", replied.Reply);

        Assert.False(declined.TryDecline("Lý do khác"));
        Assert.Equal("Hết phòng.", declined.Reply);
    }

    private static StayInquiry NewInquiry() => new(12, 34, null, new DateOnly(2026, 11, 28), new DateOnly(2026, 11, 30),
        2, "Mai", "mai@example.com", null, Guid.NewGuid(), new string('A', 64), DateTimeOffset.UtcNow);
}