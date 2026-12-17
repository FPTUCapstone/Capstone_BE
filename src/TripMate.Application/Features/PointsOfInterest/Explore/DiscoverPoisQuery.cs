using MediatR;
using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.PointsOfInterest.Explore;

public sealed record DiscoverPoisQuery(long TravelerId, ExplorePoisQuery Filters, string Feed, string? Style)
    : IRequest<Result<PagedPoiResponseDto>>
{
    public const string FeedPersonalized = "personalized";
    public const string FeedFavorites = "favorites";
    public static readonly string[] Feeds = [FeedPersonalized, FeedFavorites];
    public static readonly string[] Styles = ["nature", "culture", "food", "photo", "relax", "scenic"];
}
