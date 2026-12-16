using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.AdminDetail;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.Guide;

public interface IPoiGuideRequest : IRequest<Result<GuideState>>;
public sealed record GetPoiGuideQuery(long PoiId) : IPoiGuideRequest;
public sealed record GuideRevisionView(long RevisionId, int Version, PoiGuidePayload? Payload, PoiGuideSource[] Evidence);
public sealed record GuideHistory(long RevisionId, int Version, string Status, DateTimeOffset? PublishedAtUtc);
public sealed record GuideState(DateTimeOffset ExpectedUpdatedAtUtc, string? ExpectedVersion,
    GuideRevisionView? Draft, GuideRevisionView? Published, GuideHistory[] History);

internal static class GuideReader
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static PoiGuidePayload? Payload(PoiGuideRevision revision)
    {
        try { return JsonSerializer.Deserialize<PoiGuidePayload>(revision.PayloadJson, Json); }
        catch (JsonException) { return null; }
    }

    internal static PoiGuideSource Source(PoiGuideEvidence item) =>
        new(item.FieldPath, item.Url, item.Publisher, item.CheckedAtUtc, item.ValidUntil);

    internal static string? Token(PoiGuideRevision? row) =>
        row is null ? null : Convert.ToBase64String(row.RowVersion);

    internal static Result<GuideState> Forbidden() =>
        Result.Failure<GuideState>(ManagedPoiErrors.AccessRequired, PoiDeactivationErrors.Msg126Message);

    internal static Result<GuideState> Missing() =>
        Result.Failure<GuideState>(PoiErrorCodes.NotFound, PoiErrorMessages.NotFound);

    internal static async Task<Result<GuideState>> Read(IApplicationDbContext db, long id, DateTimeOffset updated, CancellationToken ct)
    {
        var query = db.PoiGuideRevisions.AsNoTracking().Where(r => r.PoiId == id);
        var rows = await query.Include(r => r.Evidence)
            .Where(r => r.Status == PoiGuideRevision.Published || r.Status == PoiGuideRevision.Draft)
            .OrderByDescending(r => r.VersionNo).ToListAsync(ct);
        var history = await query.OrderByDescending(r => r.VersionNo)
            .Select(r => new GuideHistory(r.Id, r.VersionNo, r.Status, r.PublishedAtUtc)).ToArrayAsync(ct);
        GuideRevisionView? View(string status) => rows.SingleOrDefault(r => r.Status == status) is { } r
            ? new(r.Id, r.VersionNo, Payload(r), r.Evidence.Select(Source).ToArray()) : null;
        return Result.Success(new GuideState(updated, Token(rows.FirstOrDefault()), View(PoiGuideRevision.Draft),
            View(PoiGuideRevision.Published), history));
    }
}

public sealed class GetPoiGuideHandler(IApplicationDbContext db, ICurrentUserService user)
    : IRequestHandler<GetPoiGuideQuery, Result<GuideState>>
{
    public async Task<Result<GuideState>> Handle(GetPoiGuideQuery request, CancellationToken ct)
    {
        if (user.UserId is not { } actor || !await PoiManagementActor.IsActiveStaffOrAdministratorAsync(db, actor, ct))
            return GuideReader.Forbidden();
        var poi = await db.PointsOfInterest.AsNoTracking().Where(p => p.Id == request.PoiId)
            .Select(p => new { p.Id, p.UpdatedAtUtc }).SingleOrDefaultAsync(ct);
        return poi is null ? GuideReader.Missing() : await GuideReader.Read(db, poi.Id, poi.UpdatedAtUtc, ct);
    }
}