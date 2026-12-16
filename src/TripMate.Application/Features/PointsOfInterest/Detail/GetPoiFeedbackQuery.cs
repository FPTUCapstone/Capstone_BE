using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.TripReviews.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Detail;

public sealed record GetPoiFeedbackQuery(long Id) : IRequest<Result<PoiFeedbackDto>>;
public sealed record PoiCommentDto(string Author, byte Rating, string Title, string Content, DateTimeOffset CreatedAtUtc);
// Index 0 is one star, index 4 is five stars.
public sealed record PoiFeedbackDto(int[] Counts, PoiCommentDto[] Recent);

public sealed class GetPoiFeedbackHandler(IApplicationDbContext db)
    : IRequestHandler<GetPoiFeedbackQuery, Result<PoiFeedbackDto>>
{
    public Task<Result<PoiFeedbackDto>> Handle(GetPoiFeedbackQuery request, CancellationToken ct) =>
        db.ExecuteInSerializableTransactionAsync(async token =>
        {
            if (!await db.PointsOfInterest.AnyAsync(p => p.Id == request.Id &&
                    p.Status == PointOfInterestStatus.Active, token))
                return Result.Failure<PoiFeedbackDto>(PoiErrorCodes.NotFound, PoiErrorMessages.NotFound);

            var groups = await TripReviewAggregateReader.QueryPoiReviews(db)
                .Where(r => r.TargetId == request.Id)
                .GroupBy(r => r.Rating)
                .Select(g => new { Stars = g.Key, Votes = g.Count() })
                .ToListAsync(token);
            var counts = new int[5];
            foreach (var group in groups) counts[group.Stars - 1] = group.Votes;

            // Legacy scores are included in the aggregate but have no text publication flag.
            var recent = await db.TripReviews.AsNoTracking()
                .Where(r => r.PoiId == request.Id && r.PublicationStatus == TripReview.PublishedStatus)
                .OrderByDescending(r => r.CreatedAtUtc).ThenByDescending(r => r.Id)
                .Take(5)
                .Select(r => new PoiCommentDto(
                    r.PublishDisplayName ? r.PublicDisplayName : TripReview.NeutralDisplayName,
                    r.OverallRating, r.Title, r.Content, r.CreatedAtUtc))
                .ToArrayAsync(token);
            return Result.Success(new PoiFeedbackDto(counts, recent));
        }, ct);
}