using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using Serilog.Events;
using Serilog.Parsing;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.Logging;

namespace TripMate.Api.IntegrationTests.CommercialServices;

/// <summary>TM-231 spec §12.1 N3: the caller's coordinates never reach the request log.</summary>
public sealed class NearbyCoordinatesLogFilterTests
{
    private static readonly NearbyCoordinatesLogFilter Filter = new();

    [Theory]
    [InlineData("Path", "/api/v1/commercial-services/nearby")]
    [InlineData("RequestPath", "/API/V1/Commercial-Services/Nearby")]
    [InlineData("Path", "/api/v1/commercial-services/nearby/")]
    public void IsEnabled_NearbyRequestCarryingQueryString_IsSuppressed(string pathProperty, string path) =>
        Filter.IsEnabled(Event((pathProperty, path), ("QueryString", "?lat=16.05&lng=108.2"))).Should().BeFalse();

    [Fact]
    public void IsEnabled_NearbyEventWithoutQueryString_IsKept() =>
        Filter.IsEnabled(Event(("RequestPath", "/api/v1/commercial-services/nearby"))).Should().BeTrue();

    [Theory]
    [InlineData("/api/v1/commercial-services")]
    [InlineData("/api/v1/commercial-services/12")]
    [InlineData("/api/v1/pois")]
    public void IsEnabled_OtherPaths_AreKept(string path) =>
        Filter.IsEnabled(Event(("Path", path), ("QueryString", "?lat=16&lng=108"))).Should().BeTrue();

    [Theory]
    [InlineData("?lat=16.05&lng=108.2&radiusKm=5")]
    [InlineData("?query=H%E1%BB%99i&LNG=108.2")]
    public void IsEnabled_StayCatalogWithCoordinates_IsSuppressed(string queryString) =>
        Filter.IsEnabled(Event(("RequestPath", "/api/v1/stays/"), ("QueryString", queryString))).Should().BeFalse();

    [Theory]
    [InlineData("/api/v1/stays", "?query=Hoi%20An&beforeId=30")]
    [InlineData("/api/v1/stays", "?latitude_hint=1")]
    [InlineData("/api/v1/stays/12", "?lat=16&lng=108")]
    public void IsEnabled_StayCatalogWithoutCoordinates_IsKept(string path, string queryString) =>
        Filter.IsEnabled(Event(("Path", path), ("QueryString", queryString))).Should().BeTrue();

    [Fact]
    public async Task Api_RegistersTheFilterForSerilog()
    {
        await using var factory = new TripMateApiFactory();

        factory.Services.GetServices<Serilog.Core.ILogEventFilter>()
            .Should().ContainSingle(filter => filter is NearbyCoordinatesLogFilter);
    }

    private static LogEvent Event(params (string Name, string Value)[] properties) =>
        new(DateTimeOffset.UtcNow, LogEventLevel.Information, null,
            new MessageTemplateParser().Parse("Request starting"),
            properties.Select(property => new LogEventProperty(property.Name, new ScalarValue(property.Value))));
}