using FluentValidation;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Trips.Create;

public sealed class CreateTripCommandValidator : AbstractValidator<CreateTripCommand>
{
    public CreateTripCommandValidator(IDateTimeProvider dateTimeProvider)
    {
        RuleFor(command => command.TravelerUserId).GreaterThan(0);
        RuleFor(command => command.IdempotencyKey).NotEqual(Guid.Empty);
        RuleFor(command => command.Title)
            .Must(title => title is null || title.Trim().Length <= Trip.TitleMaxLength)
            .WithMessage($"Title must not exceed {Trip.TitleMaxLength} characters.");
        RuleFor(command => command.TimeZoneId)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .MaximumLength(SchedulingRequest.TimeZoneIdMaxLength)
            .Must(value => TryFindTimeZone(value) is not null)
            .WithMessage("Time zone ID is not supported.");
        RuleFor(command => command.Days)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(days => days.Count is >= Trip.MinDays and <= Trip.MaxDays)
            .WithMessage($"A trip has {Trip.MinDays} to {Trip.MaxDays} days.")
            .Must(days => days.All(HasValidWindow))
            .WithMessage("Each day lasts 1 to 16 hours and ends on the day it starts.");
        // The first day cannot have started already, judged by its own start time, like a single-day trip.
        RuleFor(command => command.StartDate)
            .Must((command, startDate) =>
            {
                if (command.Days is not { Count: > 0 } days || days[0] is null
                    || TryFindTimeZone(command.TimeZoneId) is not { } timeZone)
                {
                    return true;
                }

                var localNow = TimeZoneInfo.ConvertTime(dateTimeProvider.UtcNow, timeZone).DateTime;
                return startDate.ToDateTime(days[0].Start) >= localNow;
            })
            .WithMessage("Start time must not be in the past.");
        RuleFor(command => command.StartDate)
            .LessThanOrEqualTo(DateOnly.MaxValue.AddDays(-Trip.MaxDays));
        RuleFor(command => command.StartLatitude).InclusiveBetween(-90m, 90m);
        RuleFor(command => command.StartLongitude).InclusiveBetween(-180m, 180m);
        RuleFor(command => command.ExplorationLatitude).InclusiveBetween(-90m, 90m);
        RuleFor(command => command.ExplorationLongitude).InclusiveBetween(-180m, 180m);
        RuleFor(command => command.SearchRadiusKm)
            .InclusiveBetween(SchedulingRequest.MinSearchRadiusKm, SchedulingRequest.MaxSearchRadiusKm);
        RuleFor(command => command.BudgetVnd)
            .GreaterThan(0m)
            .LessThanOrEqualTo(9_999_999_999.99m)
            .Must(value => value!.Value == decimal.Round(value.Value, 2))
            .WithMessage("Budget must have at most two decimal places and not exceed 9,999,999,999.99 VND.")
            .When(command => command.BudgetVnd.HasValue);
        RuleFor(command => command.MandatoryPoiIds)
            .Must((command, ids) => ids is null || command.Days is null
                || ids.Count <= CreateTripCommand.MaxChosenPlacesPerDay * command.Days.Count)
            .WithMessage("You can select up to six mandatory locations per day.")
            .Must(ids => ids is null || ids.All(id => id > 0))
            .WithMessage("Mandatory location IDs must be positive.")
            .Must(ids => ids is null || ids.Distinct().Count() == ids.Count)
            .WithMessage("Mandatory locations must be distinct.");
        RuleFor(command => command.EndPoiId).GreaterThan(0).When(command => command.EndPoiId.HasValue);
        RuleFor(command => command.LodgingPoiId).GreaterThan(0).When(command => command.LodgingPoiId.HasValue);
        RuleFor(command => command.TransportMode).IsInEnum();
        RuleFor(command => command.RestPreference).IsInEnum();
        RuleFor(command => command.StartLocationName)
            .Must(name => name is null || name.Trim().Length <= SchedulingRequest.StartLocationNameMaxLength)
            .WithMessage($"Start location name must not exceed {SchedulingRequest.StartLocationNameMaxLength} characters.");
    }

    private static bool HasValidWindow(TripDayHours? hours)
    {
        if (hours is null || hours.End <= hours.Start)
        {
            return false;
        }

        var minutes = (hours.End - hours.Start).TotalMinutes;
        return minutes is >= SchedulingRequest.MinAvailableMinutes and <= SchedulingRequest.MaxNewTripMinutes;
    }

    private static TimeZoneInfo? TryFindTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            return null;
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId.Trim(), out var timeZone) ? timeZone : null;
    }
}