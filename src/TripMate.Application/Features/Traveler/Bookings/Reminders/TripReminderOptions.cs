using Microsoft.Extensions.Options;

namespace TripMate.Application.Features.Traveler.Bookings.Reminders;

/// <summary>
/// TM-247: in-app reminders for tour bookings. Product-approved values (09/12/2026), kept as
/// configuration. <see cref="Enabled"/> is off by default so the job sends nothing until it is
/// switched on deliberately for an environment.
/// </summary>
public sealed class TripReminderOptions
{
    public const string SectionName = "TripReminders";

    public bool Enabled { get; init; }

    public TimeSpan SweepInterval { get; init; } = TimeSpan.FromMinutes(15);

    public int BatchSize { get; init; } = 100;

    /// <summary>A Confirmed booking is reminded once its schedule starts within this lead time.</summary>
    public TimeSpan DepartureLead { get; init; } = TimeSpan.FromHours(24);

    /// <summary>A Completed booking is reminded to review once its schedule ended this long ago.</summary>
    public TimeSpan ReviewDelay { get; init; } = TimeSpan.FromHours(24);

    /// <summary>Stop asking for a review this long after the schedule ended.</summary>
    public TimeSpan ReviewWindow { get; init; } = TimeSpan.FromDays(14);
}

public sealed class TripReminderOptionsValidator : IValidateOptions<TripReminderOptions>
{
    public ValidateOptionsResult Validate(string? name, TripReminderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        if (options.SweepInterval <= TimeSpan.Zero)
            failures.Add($"{nameof(options.SweepInterval)} must be greater than zero.");
        if (options.BatchSize <= 0)
            failures.Add($"{nameof(options.BatchSize)} must be greater than zero.");
        if (options.DepartureLead <= TimeSpan.Zero)
            failures.Add($"{nameof(options.DepartureLead)} must be greater than zero.");
        if (options.ReviewDelay <= TimeSpan.Zero)
            failures.Add($"{nameof(options.ReviewDelay)} must be greater than zero.");
        if (options.ReviewWindow <= options.ReviewDelay)
            failures.Add($"{nameof(options.ReviewWindow)} must be longer than {nameof(options.ReviewDelay)}.");
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}