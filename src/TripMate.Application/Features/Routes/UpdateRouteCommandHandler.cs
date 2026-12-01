using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Routes;

public sealed class UpdateRouteCommandHandler(IApplicationDbContext dbContext,
    ICurrentUserService currentUserService, IDateTimeProvider dateTimeProvider,
    ILogger<UpdateRouteCommandHandler>? logger = null)
    : IRequestHandler<UpdateRouteCommand, Result<RouteDto>>
{
    private static readonly JsonSerializerOptions AuditJson = new(JsonSerializerDefaults.Web);

    public async Task<Result<RouteDto>> Handle(UpdateRouteCommand request, CancellationToken cancellationToken)
        => await HandleAttempt(request, cancellationToken, 0);

    private async Task<Result<RouteDto>> HandleAttempt(UpdateRouteCommand request,
        CancellationToken cancellationToken, int attempt)
    {
        if (currentUserService.UserId is not long userId || currentUserService.Role != nameof(UserRole.Staff))
            return Result.Failure<RouteDto>(RouteErrors.Msg126, RouteErrors.Forbidden);
        var validation = await new UpdateRouteCommandValidator().ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return Result.Failure<RouteDto>(validation.Errors[0].ErrorCode, validation.Errors[0].ErrorMessage,
                new Dictionary<string, object?>
                {
                    ["errors"] = validation.Errors.GroupBy(error => error.PropertyName)
                    .ToDictionary(group => JsonNamingPolicy.CamelCase.ConvertName(group.Key), group => group.Select(error => error.ErrorMessage).ToArray())
                });
        try
        {
            return await dbContext.ExecuteInSerializableTransactionAsync(async ct =>
            {
                // Authoritative reads run under SERIALIZABLE: the staff account, the route and the
                // endpoint POIs cannot change until the route and its audit row commit together.
                var activeStaff = await dbContext.Users.AnyAsync(user => user.Id == userId
                    && user.Role == UserRole.Staff && user.Status == AccountStatus.Active, ct);
                if (!activeStaff) return Result.Failure<RouteDto>(RouteErrors.Msg126, RouteErrors.Forbidden);
                var route = await dbContext.RouteSegments.Include(item => item.FromPoi).Include(item => item.ToPoi)
                    .SingleOrDefaultAsync(item => item.Id == request.Id, ct);
                if (route is null)
                    return Result.Failure<RouteDto>(RouteErrors.NotFound, "The route was not found.");
                if (!string.Equals(request.ConcurrencyToken, RouteConcurrencyToken.Compute(route), StringComparison.Ordinal))
                    return Result.Failure<RouteDto>(RouteErrors.StaleVersion, "The route was changed by someone else. Reload it and try again.");

                var from = await ResolveEndpoint(route.FromPoi, request.FromPoiId!.Value, ct);
                var to = await ResolveEndpoint(route.ToPoi, request.ToPoiId!.Value, ct);
                if (from is null || to is null)
                    return Result.Failure<RouteDto>(RouteErrors.Msg141, RouteErrors.InvalidEndpoints);
                var endpointsActive = from.Status == PointOfInterestStatus.Active && to.Status == PointOfInterestStatus.Active;
                if (route.Status == RouteStatus.Active && !endpointsActive)
                    return Result.Failure<RouteDto>(RouteErrors.Msg141, RouteErrors.InvalidEndpoints,
                        new Dictionary<string, object?> { ["canDeactivate"] = true });

                var mode = Enum.Parse<TransportMode>(request.TransportMode!);
                var note = string.IsNullOrWhiteSpace(request.RouteNote) ? null : request.RouteNote.Trim();
                var tripleChanged = from.Id != route.FromPoiId || to.Id != route.ToPoiId || mode != route.TransportMode;
                if (tripleChanged && await dbContext.RouteSegments.AnyAsync(other => other.Id != route.Id
                    && other.FromPoiId == from.Id && other.ToPoiId == to.Id && other.TransportMode == mode, ct))
                    return Result.Failure<RouteDto>(RouteErrors.DuplicateRoute, "A route with these endpoints and transport mode already exists.");

                var before = Snapshot(route.FromPoiId, route.ToPoiId, route.DistanceKm, route.EstimatedDurationMinutes,
                    route.TransportMode, route.RouteNote, route.RequiresReview);
                var after = Snapshot(from.Id, to.Id, request.DistanceKm!.Value, request.EstimatedDurationMinutes!.Value,
                    mode, note, route.RequiresReview && !endpointsActive);
                var changedFields = after.Keys.Where(key => !Equals(before[key], after[key]))
                    .OrderBy(key => key, StringComparer.Ordinal).ToArray();
                if (changedFields.Length == 0) return Result.Success(Present(route, changedFields));

                var now = dateTimeProvider.UtcNow;
                route.Update(from, to, request.DistanceKm!.Value, request.EstimatedDurationMinutes!.Value, mode, note);
                // Route change and audit row are saved in one SaveChanges: atomic by construction.
                dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(userId, AuditActionTypes.RouteUpdate,
                    AuditEntityTypes.RouteSegment, route.Id, now, AuditOutcome.Success,
                    beforeData: JsonSerializer.Serialize(new { changes = changedFields.ToDictionary(key => key, key => before[key]) }, AuditJson),
                    afterData: JsonSerializer.Serialize(new { changedFields, changes = changedFields.ToDictionary(key => key, key => after[key]) }, AuditJson)));
                await dbContext.SaveChangesAsync(ct);
                return Result.Success(Present(route, changedFields));
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (attempt < 2 && dbContext.IsDeadlock(exception))
        {
            dbContext.ClearTrackedEntities();
            return await HandleAttempt(request, cancellationToken, attempt + 1);
        }
        catch (Exception exception)
        {
            // Transaction disposal rolls back route and audit on every persistence failure.
            dbContext.ClearTrackedEntities();
            logger?.LogError(exception, "Route update failed; route and audit transaction was not confirmed.");
            return Result.Failure<RouteDto>(RouteErrors.Msg127, RouteErrors.Unavailable);
        }
    }

    /// <summary>An unchanged endpoint keeps the stored POI whatever its status; a changed one must be an Active POI.</summary>
    private async Task<PointOfInterest?> ResolveEndpoint(PointOfInterest current, long requestedId, CancellationToken ct) =>
        requestedId == current.Id
            ? current
            : await dbContext.PointsOfInterest.SingleOrDefaultAsync(poi => poi.Id == requestedId
                && poi.Status == PointOfInterestStatus.Active, ct);

    private static RouteDto Present(RouteSegment route, IReadOnlyList<string> changedFields) =>
        RouteDto.From(route) with
        {
            MessageCode = RouteErrors.Msg140,
            Message = RouteErrors.Updated,
            ConcurrencyToken = RouteConcurrencyToken.Compute(route),
            ChangedFields = changedFields,
        };

    private static Dictionary<string, object?> Snapshot(long fromPoiId, long toPoiId, decimal distanceKm,
        int durationMinutes, TransportMode mode, string? note, bool requiresReview) => new()
        {
            ["fromPoiId"] = fromPoiId,
            ["toPoiId"] = toPoiId,
            ["distanceKm"] = distanceKm,
            ["estimatedDurationMinutes"] = durationMinutes,
            ["transportMode"] = mode.ToString(),
            ["routeNote"] = note,
            ["requiresReview"] = requiresReview,
        };
}
