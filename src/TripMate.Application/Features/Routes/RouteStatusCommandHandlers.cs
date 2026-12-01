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

public sealed class DeactivateRouteCommandHandler(IApplicationDbContext dbContext,
    ICurrentUserService currentUserService, IDateTimeProvider dateTimeProvider,
    ILogger<DeactivateRouteCommandHandler>? logger = null)
    : IRequestHandler<DeactivateRouteCommand, Result<RouteDto>>
{
    public Task<Result<RouteDto>> Handle(DeactivateRouteCommand request, CancellationToken cancellationToken) =>
        new RouteStatusTransition(dbContext, currentUserService, dateTimeProvider, logger).RunAsync(
            request.Id, request.ConcurrencyToken, AuditActionTypes.RouteDeactivate,
            route => route.Status == RouteStatus.Inactive
                ? Result.Failure<RouteDto>(RouteErrors.AlreadyInactive, "The route is already Inactive.")
                : null,
            route => route.Deactivate(), cancellationToken);
}

public sealed class ActivateRouteCommandHandler(IApplicationDbContext dbContext,
    ICurrentUserService currentUserService, IDateTimeProvider dateTimeProvider,
    ILogger<ActivateRouteCommandHandler>? logger = null)
    : IRequestHandler<ActivateRouteCommand, Result<RouteDto>>
{
    public Task<Result<RouteDto>> Handle(ActivateRouteCommand request, CancellationToken cancellationToken) =>
        new RouteStatusTransition(dbContext, currentUserService, dateTimeProvider, logger).RunAsync(
            request.Id, request.ConcurrencyToken, AuditActionTypes.RouteActivate,
            route => route.Status == RouteStatus.Active
                ? Result.Failure<RouteDto>(RouteErrors.AlreadyActive, "The route is already Active.")
                : route.FromPoi.Status != PointOfInterestStatus.Active || route.ToPoi.Status != PointOfInterestStatus.Active
                    ? Result.Failure<RouteDto>(RouteErrors.Msg141, RouteErrors.InvalidEndpoints)
                    : null,
            route => route.Activate(), cancellationToken);
}

/// <summary>Shared flow of Deactivate and Activate (UC-55): same auth, token, transaction and audit rules as Update.</summary>
internal sealed class RouteStatusTransition(IApplicationDbContext dbContext,
    ICurrentUserService currentUserService, IDateTimeProvider dateTimeProvider, ILogger? logger)
{
    private static readonly JsonSerializerOptions AuditJson = new(JsonSerializerDefaults.Web);

    public async Task<Result<RouteDto>> RunAsync(long id, string? concurrencyToken, string auditAction,
        Func<RouteSegment, Result<RouteDto>?> precheck, Action<RouteSegment> apply, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not long userId || currentUserService.Role != nameof(UserRole.Staff))
            return Result.Failure<RouteDto>(RouteErrors.Msg126, RouteErrors.Forbidden);
        if (string.IsNullOrWhiteSpace(concurrencyToken))
            return Result.Failure<RouteDto>(RouteErrors.Msg01, RouteErrors.Required);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await dbContext.ExecuteInSerializableTransactionAsync(async ct =>
                {
                    var activeStaff = await dbContext.Users.AnyAsync(user => user.Id == userId
                        && user.Role == UserRole.Staff && user.Status == AccountStatus.Active, ct);
                    if (!activeStaff) return Result.Failure<RouteDto>(RouteErrors.Msg126, RouteErrors.Forbidden);
                    var route = await dbContext.RouteSegments.Include(item => item.FromPoi).Include(item => item.ToPoi)
                        .SingleOrDefaultAsync(item => item.Id == id, ct);
                    if (route is null) return Result.Failure<RouteDto>(RouteErrors.NotFound, "The route was not found.");
                    if (!string.Equals(concurrencyToken, RouteConcurrencyToken.Compute(route), StringComparison.Ordinal))
                        return Result.Failure<RouteDto>(RouteErrors.StaleVersion, "The route was changed by someone else. Reload it and try again.");
                    if (precheck(route) is { } rejected) return rejected;

                    var statusBefore = route.Status;
                    var flagBefore = route.RequiresReview;
                    apply(route);
                    var before = new Dictionary<string, object?> { ["status"] = statusBefore.ToString() };
                    var after = new Dictionary<string, object?> { ["status"] = route.Status.ToString() };
                    if (flagBefore != route.RequiresReview)
                    {
                        before["requiresReview"] = flagBefore;
                        after["requiresReview"] = route.RequiresReview;
                    }
                    var changedFields = after.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
                    // Status change and audit row are saved in one SaveChanges: atomic by construction.
                    dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(userId, auditAction,
                        AuditEntityTypes.RouteSegment, route.Id, dateTimeProvider.UtcNow, AuditOutcome.Success,
                        beforeData: JsonSerializer.Serialize(new { changes = before }, AuditJson),
                        afterData: JsonSerializer.Serialize(new { changedFields, changes = after }, AuditJson)));
                    await dbContext.SaveChangesAsync(ct);
                    return Result.Success(RouteDto.From(route) with
                    {
                        MessageCode = RouteErrors.Msg140,
                        Message = RouteErrors.Updated,
                        ConcurrencyToken = RouteConcurrencyToken.Compute(route),
                        ChangedFields = changedFields,
                    });
                }, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception) when (attempt < 2 && dbContext.IsDeadlock(exception))
            {
                dbContext.ClearTrackedEntities();
            }
            catch (Exception exception)
            {
                dbContext.ClearTrackedEntities();
                logger?.LogError(exception, "Route status change failed; route and audit transaction was not confirmed.");
                return Result.Failure<RouteDto>(RouteErrors.Msg127, RouteErrors.Unavailable);
            }
        }
    }
}
