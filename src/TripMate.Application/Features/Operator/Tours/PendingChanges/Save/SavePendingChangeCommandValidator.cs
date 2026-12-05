using FluentValidation;

using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Application.Features.PointsOfInterest.Explore;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Operator.Tours.PendingChanges.Save;

/// <summary>
/// Structural validation only, mirroring CreateTourPackageCommandValidator. BR-61 (capacity vs.
/// sold slots), the schedule-id-ownership check (spec §3 point G6), and BR-22's exemption for
/// past-departure schedules (spec §3 point D) all need the matched live TourSchedule rows, so they
/// are enforced in the handler, not here.
/// </summary>
public sealed class SavePendingChangeCommandValidator : AbstractValidator<SavePendingChangeCommand>
{
    public SavePendingChangeCommandValidator()
    {
        RuleFor(command => command.Title).NotEmpty().Must(value => value.Trim().Length <= Tour.TitleMaxLength);
        RuleFor(command => command.Description).NotEmpty();
        RuleFor(command => command.CategoryId).GreaterThan(0).When(command => command.CategoryId.HasValue);
        RuleFor(command => command.BasePrice).GreaterThan(0m).LessThanOrEqualTo(9_999_999_999.99m)
            .Must(OperatorTourValidation.IsWholeVnd).WithMessage("The price must be a whole VND amount.");
        RuleFor(command => command.DurationDays).InclusiveBetween(1, 365);
        RuleFor(command => command.DestinationIds).NotNull().NotEmpty()
            .Must(OperatorTourValidation.AreValidDestinationIds)
            .WithMessage($"Between 1 and {Tour.MaxDestinations} unique destinations are required.");
        RuleFor(command => command.CancellationPolicyTemplateId).GreaterThan(0);
        RuleFor(command => command.Inclusions).Must(OperatorTourValidation.IsWithinTermsLimit)
            .WithMessage($"At most {Tour.TermsMaxLength} characters are allowed.");
        RuleFor(command => command.Exclusions).Must(OperatorTourValidation.IsWithinTermsLimit)
            .WithMessage($"At most {Tour.TermsMaxLength} characters are allowed.");
        RuleFor(command => command.Highlights).Must(OperatorTourValidation.IsWithinTermsLimit)
            .WithMessage($"At most {Tour.TermsMaxLength} characters are allowed.");
        RuleFor(command => command.TravellerRequirements).Must(OperatorTourValidation.IsWithinTermsLimit)
            .WithMessage($"At most {Tour.TermsMaxLength} characters are allowed.");
        RuleFor(command => command.TimeZoneId).Must(Tour.IsKnownTimeZone)
            .When(command => !string.IsNullOrWhiteSpace(command.TimeZoneId))
            .WithMessage("The time zone must be a valid IANA identifier.");
        RuleFor(command => command.TransportMode).IsInEnum()
            .When(command => command.TransportMode.HasValue)
            .WithMessage("The selected transport mode is invalid.");
        RuleFor(command => command.ItineraryItems).NotNull().NotEmpty();
        RuleFor(command => command.Schedules).NotNull().NotEmpty();
        RuleForEach(command => command.ItineraryItems).ChildRules(item =>
        {
            item.RuleFor(value => value.DayNo).GreaterThan(0);
            item.RuleFor(value => value.SequenceNo).GreaterThan(0);
            item.RuleFor(value => value.PoiId).GreaterThan(0);
            item.RuleFor(value => value.StayDurationMinutes).GreaterThan(0);
            item.RuleFor(value => value.Notes).MaximumLength(TourItineraryItem.NotesMaxLength);
            item.RuleFor(value => value.TransportModeToNext).IsInEnum()
                .When(value => value.TransportModeToNext.HasValue)
                .WithMessage("The selected leg transport mode is invalid.");
        });
        RuleFor(command => command.ItineraryItems).Must(items => items is not null &&
            items.Select(item => (item.DayNo, item.SequenceNo)).Distinct().Count() == items.Count)
            .WithMessage("Each itinerary day and sequence pair must be unique.");
        RuleFor(command => command.ItineraryItems).Must((command, items) =>
            items is not null && items.All(item => item.DayNo <= command.DurationDays))
            .WithMessage("Each itinerary day must be within the tour duration.");
        RuleForEach(command => command.Schedules).ChildRules(schedule =>
        {
            schedule.RuleFor(value => value.EndAtUtc).GreaterThan(value => value.StartAtUtc);
            schedule.RuleFor(value => value.TotalCapacity).InclusiveBetween(1, 10_000);
            schedule.RuleFor(value => value.MinimumCapacity).GreaterThan(0)
                .LessThanOrEqualTo(value => value.TotalCapacity);
            schedule.RuleFor(value => value.RegistrationDeadlineAtUtc)
                .LessThan(value => value.StartAtUtc)
                .When(value => value.RegistrationDeadlineAtUtc.HasValue);
            schedule.RuleFor(value => value.AdultPrice).GreaterThan(0)
                .LessThanOrEqualTo(9_999_999_999.99m)
                .When(value => value.AdultPrice.HasValue);
            schedule.RuleFor(value => value.ChildPrice).GreaterThanOrEqualTo(0)
                .LessThanOrEqualTo(9_999_999_999.99m)
                .When(value => value.ChildPrice.HasValue);
            schedule.RuleFor(value => value.InfantPrice).GreaterThanOrEqualTo(0)
                .LessThanOrEqualTo(9_999_999_999.99m)
                .When(value => value.InfantPrice.HasValue);
            schedule.RuleFor(value => value.AdultPrice).Must(OperatorTourValidation.IsWholeVnd)
                .WithMessage("The price must be a whole VND amount.");
            schedule.RuleFor(value => value.ChildPrice).Must(OperatorTourValidation.IsWholeVnd)
                .WithMessage("The price must be a whole VND amount.");
            schedule.RuleFor(value => value.InfantPrice).Must(OperatorTourValidation.IsWholeVnd)
                .WithMessage("The price must be a whole VND amount.");
            schedule.RuleFor(value => value.MeetingPoint).MaximumLength(TourSchedule.MeetingPointMaxLength);
            schedule.RuleFor(value => value.MeetingLatitude)
                .InclusiveBetween(ExplorePoisQuery.MinLatitude, ExplorePoisQuery.MaxLatitude)
                .When(value => value.MeetingLatitude.HasValue);
            schedule.RuleFor(value => value.MeetingLongitude)
                .InclusiveBetween(ExplorePoisQuery.MinLongitude, ExplorePoisQuery.MaxLongitude)
                .When(value => value.MeetingLongitude.HasValue);
        });
        RuleFor(command => command.Schedules).Must(schedules =>
        {
            var scheduleIds = schedules.Where(s => s.ScheduleId.HasValue).Select(s => s.ScheduleId!.Value).ToList();
            return scheduleIds.Count == scheduleIds.Distinct().Count();
        }).WithMessage("Each schedule id may appear at most once.");
        RuleFor(command => command.Schedules).Must(schedules =>
            schedules.Select(s => s.StartAtUtc).Distinct().Count() == schedules.Count)
            .WithMessage("Each departure's start date and time must be unique.");
    }
}