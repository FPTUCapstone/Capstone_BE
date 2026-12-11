using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Scheduling.Create;

namespace TripMate.Application.Features.Scheduling.Preview;

/// <summary>
/// Whether the places the traveler chose fit the request, and which changes would make them fit, without saving
/// anything. It takes what creating the trip takes; the idempotency key is not used.
/// </summary>
public sealed record PreviewSchedulingRequestQuery(CreateSchedulingRequestCommand Request)
    : IRequest<Result<PlanFeasibility>>;