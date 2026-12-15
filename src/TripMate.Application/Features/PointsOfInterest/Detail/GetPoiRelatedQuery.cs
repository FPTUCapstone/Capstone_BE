using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Tours.Shared;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Detail;

public sealed record RelatedPoiItem(long Id, string Name);
public sealed record PoiRelatedDto(RelatedPoiItem[] Tours, RelatedPoiItem[] Services, bool HasStay);
public sealed record GetPoiRelatedQuery(long Id) : IRequest<Result<PoiRelatedDto>>;

public sealed class GetPoiRelatedQueryHandler(IApplicationDbContext db, IDateTimeProvider clock)
    : IRequestHandler<GetPoiRelatedQuery, Result<PoiRelatedDto>>
{
    private const int Limit = 6;
    public Task<Result<PoiRelatedDto>> Handle(GetPoiRelatedQuery query, CancellationToken ct) =>
        db.ExecuteInSerializableTransactionAsync(async token =>
        {
            var id = query.Id;
            if (!await db.PointsOfInterest.AnyAsync(p => p.Id == id && p.Status == PointOfInterestStatus.Active, token))
                return Result.Failure<PoiRelatedDto>(PoiErrorCodes.NotFound, PoiErrorMessages.NotFound);

            // TM231 fixtures retained in the existing catalogue, excluded from new recommendations.
            if (id is 5709 or 5710 or 5711) return Result.Success(new PoiRelatedDto([], [], false));

            var tours = await db.Tours.AsNoTracking().Where(TourVisibility.PublicTour(clock.UtcNow))
                .Where(t => t.ItineraryItems.Any(item => item.PoiId == id))
                .OrderBy(t => t.Title).ThenBy(t => t.Id).Take(Limit)
                .Select(t => new RelatedPoiItem(t.Id, t.Title)).ToArrayAsync(token);
            var services = await PublicCommercialServiceCatalog.Listed(db)
                .Where(service => service.PoiId == id)
                .OrderBy(s => s.Name).ThenBy(s => s.Id).Take(Limit)
                .Select(s => new RelatedPoiItem(s.Id, s.Name)).ToArrayAsync(token);
            var stay = await db.StayListings.AnyAsync(s => s.PoiId == id && s.Published, token)
                && await PlanningPoiEligibility.AccommodationPoiIds(db).ContainsAsync(id, token);
            return Result.Success(new PoiRelatedDto(tours, services, stay));
        }, ct);
}