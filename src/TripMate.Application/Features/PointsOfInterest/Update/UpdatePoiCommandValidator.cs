using FluentValidation;

using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.Update;

public sealed class UpdatePoiCommandValidator : AbstractValidator<UpdatePoiCommand>
{
    /// <summary>Length of a SHA-256 hex digest, the format of the reference snapshot token.</summary>
    public const int ReferenceSnapshotTokenMaxLength = 64;

    public UpdatePoiCommandValidator()
    {
        RuleFor(command => command.PoiId).GreaterThan(0);

        RuleFor(command => command.Name)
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
            .NotNull()
            .GreaterThan(0);

        RuleFor(command => command.HasShelter).NotNull();

        RuleFor(command => command.TagIds)
            .NotNull().WithMessage("Tag IDs are required; send an empty list to clear them.");
        RuleForEach(command => command.TagIds).GreaterThan(0);
        RuleFor(command => command.TagIds)
            .Must(tagIds => tagIds is null || tagIds.Distinct().Count() == tagIds.Count)
            .WithMessage("Tag IDs must be distinct.");

        RuleFor(command => command.OpeningHours)
            .NotNull().WithMessage("Opening hours are required; send an empty list to clear them.");
        RuleForEach(command => command.OpeningHours)
            .NotNull()
            .SetValidator(new CreatePoiOpeningHourInputValidator());
        RuleFor(command => command.OpeningHours)
            .Must(hours =>
                hours is null
                || (hours.All(item => item is not null)
                    && hours.Select(item => item.DayOfWeek).Distinct().Count() == hours.Count))
            .WithMessage("Only one opening-hours entry is allowed per day.");

        RuleFor(command => command.ExpectedUpdatedAtUtc).NotNull();

        RuleFor(command => command.ReferenceSnapshotToken)
            .MaximumLength(ReferenceSnapshotTokenMaxLength);
    }

    private static bool IsWithinTrimmedLength(string? value, int maximumLength) =>
        value is null || value.Trim().Length <= maximumLength;
}