using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.RecommendationFeedback.Favorites;
using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.RecommendationFeedback;

public sealed class PoiFavoriteStatusesTests
{
    [Fact]
    public async Task ReturnsOnlyRequestedFavoritesOwnedByTraveler()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.PoiFavorites.AddRange(
            PoiFavorite.Create(11, 1, DateTimeOffset.UtcNow),
            PoiFavorite.Create(11, 2, DateTimeOffset.UtcNow),
            PoiFavorite.Create(12, 3, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();

        var result = await new GetPoiFavoriteStatusesQueryHandler(db)
            .Handle(new GetPoiFavoriteStatusesQuery(11, [1, 3]), default);

        Assert.Equal(new long[] { 1 }, result.Value);
    }

    [Fact]
    public void ValidatesIdCountAndValues()
    {
        var validator = new GetPoiFavoriteStatusesQueryValidator();
        var max = GetPoiFavoriteStatusesQuery.MaxIds;
        Assert.True(validator.Validate(new GetPoiFavoriteStatusesQuery(11, Enumerable.Range(1, max).Select(x => (long)x).ToArray())).IsValid);
        Assert.False(validator.Validate(new GetPoiFavoriteStatusesQuery(11, Enumerable.Range(1, max + 1).Select(x => (long)x).ToArray())).IsValid);
        Assert.False(validator.Validate(new GetPoiFavoriteStatusesQuery(11, [0])).IsValid);
        Assert.False(validator.Validate(new GetPoiFavoriteStatusesQuery(11, null!)).IsValid);
    }
}