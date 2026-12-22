using FluentValidation;

using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.Create;

public sealed class CreatePoiCommandValidator : AbstractValidator<CreatePoiCommand>
{
    public CreatePoiCommandValidator()
    {
        RuleFor(command => command.Name)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(name => IsWithinTrimmedLength(name, PointOfInterest.NameMaxLength))
            .WithMessage(
                $"'{{PropertyName}}' must be {PointOfInterest.NameMaxLength} characters or fewer after trimming.");

        RuleFor(command => command.CategoryId).GreaterThan(0);
        RuleFor(command => command.Latitude)
            .NotNull()
            .InclusiveBetween(-90m, 90m);
        RuleFor(command => command.Longitude)
            .NotNull()
            .InclusiveBetween(-180m, 180m);

        RuleFor(command => command.Address)
            .Must(address => IsWithinTrimmedLength(address, PointOfInterest.AddressMaxLength))
            .WithMessage(
                $"'{{PropertyName}}' must be {PointOfInterest.AddressMaxLength} characters or fewer after trimming.");
        RuleFor(command => command.Description)
            .Must(description =>
                IsWithinTrimmedLength(description, PointOfInterest.DescriptionMaxLength))
            .WithMessage(
                $"'{{PropertyName}}' must be {PointOfInterest.DescriptionMaxLength} characters or fewer after trimming.");

        RuleFor(command => command.IndoorOutdoor)
            .NotNull().WithMessage("Select Indoor, Outdoor, or Mixed after reviewing the POI.")
            .Must(value => value.HasValue && Enum.IsDefined(value.Value))
            .WithMessage("Indoor/outdoor must be Indoor, Outdoor, or Mixed.");

        RuleFor(command => command.OpeningHoursStatus)
            .Must(value => value is null || Enum.IsDefined(value.Value))
            .WithMessage("Opening hours status must be Verified or Estimated.");

        RuleFor(command => command.OpeningBreaks)
            .Must((command, breaks) => PoiOpeningBreakInput.FitHours(breaks, command.OpeningHours))
            .WithMessage(PoiOpeningBreakInput.InvalidMessage);

        RuleFor(command => command.AverageVisitDurationMinutes)
            .InclusiveBetween(1, 1_440)
            .When(command => command.AverageVisitDurationMinutes.HasValue);

        RuleForEach(command => command.TagIds).GreaterThan(0);
        RuleFor(command => command.TagIds)
            .Must(tagIds => tagIds is null || tagIds.Count <= 20)
            .WithMessage("At most 20 tags are allowed.")
            .Must(tagIds => tagIds is null || tagIds.Distinct().Count() == tagIds.Count)
            .WithMessage("Tag IDs must be distinct.");

        RuleForEach(command => command.OpeningHours)
            .NotNull()
            .SetValidator(new CreatePoiOpeningHourInputValidator());
        RuleFor(command => command.OpeningHours)
            .Must(hours =>
                hours is null
                || (hours.All(item => item is not null)
                    && hours.Select(item => item.DayOfWeek).Distinct().Count() == hours.Count))
            .WithMessage("Only one opening-hours entry is allowed per day.");
    }

    private static bool IsWithinTrimmedLength(string? value, int maximumLength) =>
        value is null || value.Trim().Length <= maximumLength;
}

internal sealed class CreatePoiOpeningHourInputValidator
    : AbstractValidator<CreatePoiOpeningHourInput>
{
    public CreatePoiOpeningHourInputValidator()
    {
        RuleFor(hours => hours.DayOfWeek)
            .NotNull()
            .InclusiveBetween(0, 6);

        When(hours => hours.IsClosed, () =>
        {
            RuleFor(hours => hours.OpenTime).Null();
            RuleFor(hours => hours.CloseTime).Null();
        });

        When(hours => !hours.IsClosed, () =>
        {
            RuleFor(hours => hours)
                .Must(hours =>
                    hours.OpenTime.HasValue
                    && hours.CloseTime.HasValue
                    && hours.OpenTime.Value < hours.CloseTime.Value)
                .WithMessage("An open day requires an opening time earlier than its closing time.");
        });
    }
}