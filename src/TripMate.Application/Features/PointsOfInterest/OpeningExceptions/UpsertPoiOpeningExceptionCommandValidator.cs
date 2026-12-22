using FluentValidation;

using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.OpeningExceptions;

public sealed class UpsertPoiOpeningExceptionCommandValidator : AbstractValidator<UpsertPoiOpeningExceptionCommand>
{
    public const string HoursMessage =
        "A closed day has no times; an open day needs an opening time earlier than its closing time.";

    public UpsertPoiOpeningExceptionCommandValidator()
    {
        RuleFor(command => command.OpenTime)
            .Must((command, _) => command.IsClosed
                ? command.OpenTime is null && command.CloseTime is null
                : command.OpenTime is { } open && command.CloseTime is { } close && open < close)
            .WithMessage(HoursMessage);

        RuleFor(command => command.Note)
            .MaximumLength(PoiOpeningException.NoteMaxLength)
            .WithMessage($"The note has at most {PoiOpeningException.NoteMaxLength} characters.");
    }
}