using FluentAssertions;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Domain;

public sealed class ItineraryPreTripCheckTests
{
    private static readonly DateTimeOffset CheckedAt = new(2026, 12, 9, 13, 0, 0, TimeSpan.FromHours(7));
    private static readonly DateOnly Tomorrow = new(2026, 12, 10);

    [Fact]
    public void ChainKey_UsesTheSchedulingRequestWhenThereIsOne()
    {
        ItineraryPreTripCheck.ChainKeyFor(schedulingRequestId: 42, itineraryId: 7).Should().Be("SR:42");
        ItineraryPreTripCheck.ChainKeyFor(schedulingRequestId: null, itineraryId: 7).Should().Be("IT:7");
    }

    [Fact]
    public void Create_KeepsTheCheckAndStoresUtc()
    {
        var notification = new Notification { UserId = 3, Channel = NotificationChannel.InApp, Type = "PreTripCheck" };

        var check = ItineraryPreTripCheck.Create(
            3, "SR:42", 7, Tomorrow, ItineraryPreTripCheck.WarningOutcome, 2, CheckedAt, notification);

        check.TravelerUserId.Should().Be(3);
        check.ChainKey.Should().Be("SR:42");
        check.ItineraryId.Should().Be(7);
        check.LocalDate.Should().Be(Tomorrow);
        check.Outcome.Should().Be(ItineraryPreTripCheck.WarningOutcome);
        check.WarningCount.Should().Be(2);
        check.CheckedAtUtc.Should().Be(CheckedAt);
        check.CheckedAtUtc.Offset.Should().Be(TimeSpan.Zero);
        // Navigation, not the scalar key: the notification is inserted in the same SaveChanges.
        check.Notification.Should().BeSameAs(notification);
    }

    [Fact]
    public void Create_WithoutNotification_IsAllowedForSilentOutcomes()
    {
        var check = ItineraryPreTripCheck.Create(
            3, "IT:7", 7, Tomorrow, ItineraryPreTripCheck.NoRiskOutcome, 0, CheckedAt, null);

        check.Notification.Should().BeNull();
        check.NotificationId.Should().BeNull();
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("")]
    public void Create_RejectsAnUnknownOutcome(string outcome)
    {
        var act = () => ItineraryPreTripCheck.Create(3, "IT:7", 7, Tomorrow, outcome, 0, CheckedAt, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Create_RejectsInvalidValues()
    {
        var act = () => ItineraryPreTripCheck.Create(0, "IT:7", 7, Tomorrow, ItineraryPreTripCheck.NoRiskOutcome, 0, CheckedAt, null);
        act.Should().Throw<ArgumentOutOfRangeException>();

        var negative = () => ItineraryPreTripCheck.Create(3, "IT:7", 7, Tomorrow, ItineraryPreTripCheck.NoRiskOutcome, -1, CheckedAt, null);
        negative.Should().Throw<ArgumentOutOfRangeException>();

        var blank = () => ItineraryPreTripCheck.Create(3, " ", 7, Tomorrow, ItineraryPreTripCheck.NoRiskOutcome, 0, CheckedAt, null);
        blank.Should().Throw<ArgumentException>();
    }
}