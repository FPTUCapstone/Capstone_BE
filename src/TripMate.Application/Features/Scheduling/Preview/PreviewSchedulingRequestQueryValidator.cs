using FluentValidation;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Create;

namespace TripMate.Application.Features.Scheduling.Preview;

/// <summary>
/// The rules of creation, so that a request the preview accepts is not refused for its shape when it is created. They
/// include the six chosen places and the 60 to 960 minute window, which the analysis relies on.
/// </summary>
public sealed class PreviewSchedulingRequestQueryValidator : AbstractValidator<PreviewSchedulingRequestQuery>
{
    public PreviewSchedulingRequestQueryValidator(IDateTimeProvider dateTimeProvider)
    {
        // The errors keep the property names creation gives, not "Request.StartAt".
        RuleFor(query => query.Request)
            .SetValidator(new CreateSchedulingRequestCommandValidator(dateTimeProvider))
            .OverridePropertyName(string.Empty);
    }
}