using FluentValidation;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.Warnings;

public sealed record EvaluateTourItineraryStopRequest(
    int DayNo,
    int SequenceNo,
    long PoiId,
    TimeOnly? PlannedTime,
    int StayDurationMinutes,
    TransportMode? TransportModeToNext = null);

public sealed record EvaluateTourItineraryWarningsCommand(
    IReadOnlyList<EvaluateTourItineraryStopRequest> ItineraryItems,
    TransportMode? TransportMode = null,
    string? TimeZoneId = null,
    DateTimeOffset? FirstDepartureStartAtUtc = null,
    int DurationDays = 1)
    : IRequest<Result<EvaluateTourItineraryWarningsResponse>>;

public sealed record EvaluateTourItineraryWarningsResponse(
    IReadOnlyList<OperatorTourWarningDto> Warnings,
    IReadOnlyList<TourItineraryLegDto>? Legs = null);

public sealed class EvaluateTourItineraryWarningsCommandValidator
    : AbstractValidator<EvaluateTourItineraryWarningsCommand>
{
    public const int MaxItineraryItems = 100;

    public EvaluateTourItineraryWarningsCommandValidator()
    {
        RuleFor(command => command.DurationDays).GreaterThan(0);
        RuleFor(command => command.TimeZoneId).Must(Tour.IsKnownTimeZone)
            .When(command => !string.IsNullOrWhiteSpace(command.TimeZoneId))
            .WithMessage("The time zone must be a valid IANA identifier.");
        RuleFor(command => command.TransportMode).IsInEnum()
            .When(command => command.TransportMode.HasValue)
            .WithMessage("The selected transport mode is invalid.");
        RuleFor(command => command.ItineraryItems).Cascade(CascadeMode.Stop).NotNull()
            .Must(items => items.Count <= MaxItineraryItems)
            .WithMessage($"At most {MaxItineraryItems} itinerary stops can be evaluated per request.");
        RuleForEach(command => command.ItineraryItems).NotNull().ChildRules(item =>
        {
            item.RuleFor(value => value.DayNo).GreaterThan(0);
            item.RuleFor(value => value.SequenceNo).GreaterThan(0);
            item.RuleFor(value => value.PoiId).GreaterThan(0);
            item.RuleFor(value => value.StayDurationMinutes).GreaterThan(0);
            item.RuleFor(value => value.TransportModeToNext).IsInEnum()
                .When(value => value.TransportModeToNext.HasValue)
                .WithMessage("The selected leg transport mode is invalid.");
        });
        RuleFor(command => command.ItineraryItems)
            .Must(items => items.Select(item => (item.DayNo, item.SequenceNo)).Distinct().Count() == items.Count)
            .WithMessage("Each itinerary day and sequence pair must be unique.")
            .When(command => command.ItineraryItems is not null && command.ItineraryItems.All(item => item is not null));
        RuleFor(command => command.ItineraryItems)
            .Must((command, items) => items.All(item => item.DayNo <= command.DurationDays))
            .WithMessage("Each itinerary day must be within the tour duration.")
            .When(command => command.ItineraryItems is not null && command.ItineraryItems.All(item => item is not null));
    }
}

public sealed class EvaluateTourItineraryWarningsCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    TourItineraryWarningService? warningService = null)
    : IRequestHandler<EvaluateTourItineraryWarningsCommand, Result<EvaluateTourItineraryWarningsResponse>>
{
    public async Task<Result<EvaluateTourItineraryWarningsResponse>> Handle(
        EvaluateTourItineraryWarningsCommand request,
        CancellationToken cancellationToken)
    {
        if (!currentUser.UserId.HasValue)
        {
            return AccessDenied();
        }

        long operatorId = currentUser.UserId.Value;
        bool eligible = await dbContext.OperatorProfiles.AsNoTracking().AnyAsync(profile =>
            profile.UserId == operatorId &&
            profile.ApprovalStatus == OperatorApprovalStatus.Approved &&
            profile.User.Role == UserRole.TourOperator &&
            profile.User.Status == AccountStatus.Active,
            cancellationToken);
        if (!eligible)
        {
            return AccessDenied();
        }

        if (request.ItineraryItems.Count == 0)
        {
            return Result.Success(new EvaluateTourItineraryWarningsResponse([], []));
        }

        DateOnly? firstLocalDate = request.FirstDepartureStartAtUtc.HasValue
            ? TourItineraryWarningService.ResolveFirstDepartureLocalDate(
                [(nameof(TourScheduleStatus.Scheduled), request.FirstDepartureStartAtUtc.Value)],
                request.TimeZoneId)
            : null;

        var evaluator = warningService ?? new TourItineraryWarningService(dbContext);
        var evaluation = await evaluator.EvaluateWithLegsAsync(
            request.ItineraryItems
                .Select(item => new TourItineraryItemFact(
                    item.DayNo,
                    item.SequenceNo,
                    item.PoiId,
                    item.PlannedTime,
                    item.StayDurationMinutes,
                    item.TransportModeToNext))
                .ToList(),
            firstLocalDate,
            request.TransportMode,
            cancellationToken);

        return Result.Success(new EvaluateTourItineraryWarningsResponse(evaluation.Warnings, evaluation.Legs));
    }

    private static Result<EvaluateTourItineraryWarningsResponse> AccessDenied() =>
        Result.Failure<EvaluateTourItineraryWarningsResponse>(
            OperatorTourErrorCodes.AccessRequired,
            "An active approved Tour Operator account is required.");
}