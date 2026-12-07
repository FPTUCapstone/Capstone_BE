using FluentAssertions;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Infrastructure.UnitTests.Persistence;

public class BoundaryLegsModelMappingTests
{
    [Fact]
    public async Task Model_MapsStartLocationNameAndFourBoundaryLegColumnsToExpectedSqlNames()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(new SqlConnection())
            .Options;
        await using var context = new ApplicationDbContext(options);

        var requestEntity = context.Model.FindEntityType(typeof(SchedulingRequest))!;
        var requestTable = StoreObjectIdentifier.Table(
            requestEntity.GetTableName()!,
            requestEntity.GetSchema());
        var startNameProperty = requestEntity.FindProperty(nameof(SchedulingRequest.StartLocationName));
        startNameProperty.Should().NotBeNull();
        startNameProperty!.GetColumnName(requestTable).Should().Be("start_location_name");
        startNameProperty.GetMaxLength().Should().Be(SchedulingRequest.StartLocationNameMaxLength);
        startNameProperty.IsNullable.Should().BeTrue();
        startNameProperty.IsUnicode().Should().NotBe(false);

        var itineraryEntity = context.Model.FindEntityType(typeof(Itinerary))!;
        var itineraryTable = StoreObjectIdentifier.Table(
            itineraryEntity.GetTableName()!,
            itineraryEntity.GetSchema());

        AssertNullableIntColumn(itineraryEntity, itineraryTable, nameof(Itinerary.InitialTravelDurationMinutes), "initial_travel_duration_minutes");
        AssertNullableIntColumn(itineraryEntity, itineraryTable, nameof(Itinerary.InitialTravelDistanceMeters), "initial_travel_distance_meters");
        AssertNullableIntColumn(itineraryEntity, itineraryTable, nameof(Itinerary.ReturnTravelDurationMinutes), "return_travel_duration_minutes");
        AssertNullableIntColumn(itineraryEntity, itineraryTable, nameof(Itinerary.ReturnTravelDistanceMeters), "return_travel_distance_meters");
    }

    private static void AssertNullableIntColumn(
        IEntityType entityType,
        StoreObjectIdentifier table,
        string propertyName,
        string expectedColumnName)
    {
        var property = entityType.FindProperty(propertyName);
        property.Should().NotBeNull($"expected property {propertyName} to be mapped on {entityType.Name}");
        property!.GetColumnName(table).Should().Be(expectedColumnName);
        property.IsNullable.Should().BeTrue();
    }
}