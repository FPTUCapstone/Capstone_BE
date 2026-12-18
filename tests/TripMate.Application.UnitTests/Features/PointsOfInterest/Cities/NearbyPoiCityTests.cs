using MediatR;

using Moq;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Cities;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Cities;

public sealed class NearbyPoiCityTests
{
    [Fact]
    public async Task ReturnsNearestSupportedCityWithinLimit()
    {
        var sender = new Mock<ISender>();
        var cities = new List<PoiCityDto>
        {
            new("Hanoi", 10, 21.03m, 105.83m),
            new("Da Nang", 5, 16.06m, 108.22m),
        };
        sender.Setup(x => x.Send(It.IsAny<GetPoiCitiesQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success<IReadOnlyList<PoiCityDto>>(cities));
        var handler = new GetNearbyPoiCityQueryHandler(sender.Object);
        var result = await handler.Handle(new GetNearbyPoiCityQuery(21.04m, 105.84m), default);
        Assert.Equal("Hanoi", result.Value?.City);
        var distant = await handler.Handle(new GetNearbyPoiCityQuery(0m, 0m), default);
        Assert.Null(distant.Value);
    }

    [Fact]
    public void RejectsInvalidCoordinates()
    {
        var validator = new GetNearbyPoiCityQueryValidator();
        Assert.False(validator.Validate(new GetNearbyPoiCityQuery(91m, 181m)).IsValid);
        Assert.True(validator.Validate(new GetNearbyPoiCityQuery(90m, -180m)).IsValid);
    }
}