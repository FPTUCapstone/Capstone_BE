using FluentAssertions;

using TripMate.Application.Features.Traveler.Bookings.Reminders;

namespace TripMate.Application.UnitTests.Features.Traveler.Bookings.Reminders;

public sealed class TripReminderOptionsValidatorTests
{
    private static readonly TripReminderOptionsValidator Validator = new();

    [Fact]
    public void Defaults_AreValidAndDisabled()
    {
        var options = new TripReminderOptions();

        options.Enabled.Should().BeFalse();
        options.SweepInterval.Should().Be(TimeSpan.FromMinutes(15));
        options.BatchSize.Should().Be(100);
        options.DepartureLead.Should().Be(TimeSpan.FromHours(24));
        options.ReviewDelay.Should().Be(TimeSpan.FromHours(24));
        options.ReviewWindow.Should().Be(TimeSpan.FromDays(14));
        Validator.Validate(null, options).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void NonPositiveValues_AreRejected()
    {
        Validator.Validate(null, new TripReminderOptions { SweepInterval = TimeSpan.Zero }).Failed.Should().BeTrue();
        Validator.Validate(null, new TripReminderOptions { BatchSize = 0 }).Failed.Should().BeTrue();
        Validator.Validate(null, new TripReminderOptions { DepartureLead = TimeSpan.Zero }).Failed.Should().BeTrue();
        Validator.Validate(null, new TripReminderOptions { ReviewDelay = TimeSpan.Zero }).Failed.Should().BeTrue();
    }

    [Fact]
    public void ReviewWindow_MustBeLongerThanTheDelay()
    {
        var options = new TripReminderOptions { ReviewDelay = TimeSpan.FromDays(2), ReviewWindow = TimeSpan.FromDays(2) };

        Validator.Validate(null, options).Failed.Should().BeTrue();
    }
}