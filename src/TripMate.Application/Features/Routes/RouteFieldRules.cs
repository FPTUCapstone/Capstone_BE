using FluentValidation;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Routes;

/// <summary>Field rules shared by Create (UC-54) and Update (UC-55). Rule order is part of the contract: the first error wins.</summary>
internal static class RouteFieldRules
{
    private const int MaximumDurationMinutes = 14_400;

    internal static void AddRequiredRules<T>(this AbstractValidator<T> validator) where T : IRouteFields
    {
        validator.RuleFor(command => command.FromPoiId).NotNull().WithMessage(RouteErrors.Required).WithErrorCode(RouteErrors.Msg01);
        validator.RuleFor(command => command.ToPoiId).NotNull().WithMessage(RouteErrors.Required).WithErrorCode(RouteErrors.Msg01);
        validator.RuleFor(command => command.DistanceKm).NotNull().WithMessage(RouteErrors.Required).WithErrorCode(RouteErrors.Msg01);
        validator.RuleFor(command => command.EstimatedDurationMinutes).NotNull().WithMessage(RouteErrors.Required).WithErrorCode(RouteErrors.Msg01);
        validator.RuleFor(command => command.TransportMode).NotEmpty().WithMessage(RouteErrors.Required).WithErrorCode(RouteErrors.Msg01);
    }

    internal static void AddValueRules<T>(this AbstractValidator<T> validator) where T : IRouteFields
    {
        validator.RuleFor(command => command.FromPoiId).GreaterThan(0).When(command => command.FromPoiId.HasValue)
            .WithMessage(RouteErrors.InvalidEndpoints).WithErrorCode(RouteErrors.Msg141);
        validator.RuleFor(command => command.ToPoiId).GreaterThan(0).When(command => command.ToPoiId.HasValue)
            .WithMessage(RouteErrors.InvalidEndpoints).WithErrorCode(RouteErrors.Msg141);
        validator.RuleFor(command => command.ToPoiId).NotEqual(command => command.FromPoiId)
            .When(command => command.FromPoiId.HasValue && command.ToPoiId.HasValue)
            .WithMessage(RouteErrors.InvalidEndpoints).WithErrorCode(RouteErrors.Msg141);
        validator.RuleFor(command => command.DistanceKm).GreaterThan(0).When(command => command.DistanceKm.HasValue)
            .WithMessage(RouteErrors.InvalidNumbers).WithErrorCode(RouteErrors.Msg143);
        validator.RuleFor(command => command.EstimatedDurationMinutes).GreaterThan(0).When(command => command.EstimatedDurationMinutes.HasValue)
            .WithMessage(RouteErrors.InvalidNumbers).WithErrorCode(RouteErrors.Msg143);
        validator.RuleFor(command => command.EstimatedDurationMinutes).LessThanOrEqualTo(MaximumDurationMinutes).When(command => command.EstimatedDurationMinutes > 0)
            .WithMessage($"Estimated duration must be at most {MaximumDurationMinutes:N0} minutes.").WithErrorCode(RouteErrors.InvalidInput);
        validator.RuleFor(command => command.DistanceKm)
            .Must(value => value <= RouteSegment.MaximumDistanceKm && decimal.Round(value!.Value, 2) == value)
            .When(command => command.DistanceKm > 0)
            .WithMessage($"Distance must fit the supported range up to {RouteSegment.MaximumDistanceKm} km with at most two decimal places.")
            .WithErrorCode(RouteErrors.InvalidInput);
        validator.RuleFor(command => command.TransportMode)
            .Must(value => Enum.GetNames<TransportMode>().Contains(value, StringComparer.Ordinal))
            .When(command => !string.IsNullOrWhiteSpace(command.TransportMode))
            .WithMessage("Select a supported transport mode.").WithErrorCode(RouteErrors.InvalidInput);
        validator.RuleFor(command => command.RouteNote).Must(value => value is null || value.Trim().Length <= RouteSegment.NoteMaxLength)
            .WithMessage($"Route note must contain at most {RouteSegment.NoteMaxLength} characters.").WithErrorCode(RouteErrors.InvalidInput);
    }
}