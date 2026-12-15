using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Guide;

public enum GuideAction { Save, Publish, Restore }

public sealed record PoiGuideCommand(long PoiId, GuideAction Action, DateTimeOffset ExpectedUpdatedAtUtc,
    string? ExpectedVersion, long? RevisionId = null, PoiGuidePayload? Payload = null,
    PoiGuideSource[]? Evidence = null) : IPoiGuideRequest;

public sealed class PoiGuideCommandHandler(IApplicationDbContext db, ICurrentUserService user,
    IDateTimeProvider clock, IPoiDeactivationLock poiLock)
    : IRequestHandler<PoiGuideCommand, Result<GuideState>>
{
    private static Result<GuideState> Conflict() =>
        Result.Failure<GuideState>(PoiErrorCodes.StaleVersion, PoiErrorMessages.StaleVersion);

    public async Task<Result<GuideState>> Handle(PoiGuideCommand request, CancellationToken ct)
    {
        try
        {
            return await db.ExecuteInSerializableResultTransactionAsync(token => Apply(request, token), ct);
        }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
    }

    private async Task<Result<GuideState>> Apply(PoiGuideCommand request, CancellationToken ct)
    {
        // Use the same lock order as master updates and deactivation before reading version tokens.
        await poiLock.AcquireAsync(request.PoiId, ct);
        var publishing = request.Action != GuideAction.Save;
        if (user.UserId is not { } actor || !await db.Users.AnyAsync(u => u.Id == actor
            && u.Status == AccountStatus.Active && (u.Role == UserRole.Administrator ||
                (!publishing && u.Role == UserRole.Staff)), ct))
            return GuideReader.Forbidden();

        var poi = await db.PointsOfInterest.SingleOrDefaultAsync(p => p.Id == request.PoiId, ct);
        if (poi is null) return GuideReader.Missing();
        if (poi.Status != PointOfInterestStatus.Active)
            return Result.Failure<GuideState>(PoiErrorCodes.Inactive, PoiErrorMessages.Inactive);

        var revisions = db.PoiGuideRevisions.Where(r => r.PoiId == poi.Id);
        var current = await revisions.Where(r => r.Status == PoiGuideRevision.Draft ||
                r.Status == PoiGuideRevision.Published)
            .OrderByDescending(r => r.VersionNo).ToListAsync(ct);
        var latest = current.FirstOrDefault();
        if (request.ExpectedUpdatedAtUtc != poi.UpdatedAtUtc || GuideReader.Token(latest) != request.ExpectedVersion)
            return Conflict();

        var payload = request.Payload;
        var evidence = request.Evidence ?? [];
        PoiGuideRevision? original = null;
        if (publishing)
        {
            original = await revisions.Include(r => r.Evidence).SingleOrDefaultAsync(r => r.Id == request.RevisionId, ct);
            if (original is null) return GuideReader.Missing();
            if (request.Action == GuideAction.Publish ? original.Status != PoiGuideRevision.Draft
                : original.PublishedAtUtc is null) return Conflict();
            payload = GuideReader.Payload(original);
            evidence = original.Evidence.Select(GuideReader.Source).ToArray();
        }

        var now = clock.UtcNow;
        var photos = await db.PoiPhotos.Where(p => p.PointOfInterestId == poi.Id).Select(p => p.Id).ToArrayAsync(ct);
        var errors = PoiGuideValidator.Validate(payload, evidence, photos, now, publishing);
        if (payload is null || errors.Length != 0)
            return Result.Failure<GuideState>(ManagedPoiErrors.InvalidQuery, errors.FirstOrDefault() ?? "Invalid guide.");

        var next = request.Action == GuideAction.Publish ? original! :
            PoiGuideRevision.CreateDraft(poi.Id, (latest?.VersionNo ?? 0) + 1, payload.SchemaVersion,
                JsonSerializer.Serialize(payload, GuideReader.Json), actor, now);
        if (request.Action != GuideAction.Publish)
        {
            foreach (var source in evidence)
            {
                var photo = payload.PhotoCredits?.Where((_, i) => source.FieldPath == $"photoCredits[{i}]").FirstOrDefault();
                next.AddEvidence(source.FieldPath, source.Url, source.Publisher, source.CheckedAtUtc,
                    source.ValidUntil, PoiGuideEvidence.Pending, photo?.PhotoId, photo?.License, photo?.Credit);
            }
        }

        // Release filtered unique keys before the insert, within the same transaction.
        foreach (var row in current.Where(r => r != next && (publishing || r.Status == PoiGuideRevision.Draft)))
            row.Archive();
        await db.SaveChangesAsync(ct);
        if (publishing) next.Publish(actor, now);
        if (request.Action != GuideAction.Publish) db.PoiGuideRevisions.Add(next);
        db.AuditLogs.Add(AuditLog.CreatePoiUpdated(actor, poi.Id,
            JsonSerializer.Serialize(new { previousVersion = latest?.VersionNo }),
            JsonSerializer.Serialize(new { action = request.Action.ToString(), next.VersionNo, request.RevisionId }), now));
        await db.SaveChangesAsync(ct);
        return await GuideReader.Read(db, poi.Id, poi.UpdatedAtUtc, ct);
    }
}