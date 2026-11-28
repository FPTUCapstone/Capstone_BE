using System.Text.Json;

using FluentAssertions;

using TripMate.Application.Features.PointsOfInterest.Update;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Update;

public class PoiUpdateAuditPayloadTests
{
    [Fact]
    public void Build_UsesOnlyChangedFieldsInBeforeAndAfter()
    {
        var before = Master();
        var after = before with { Name = "Renamed", CategoryId = 9 };
        var changed = before.ChangedFields(after);

        var (beforeData, afterData) = PoiUpdateAuditPayload.Build(before, after, changed, null);

        using var beforeJson = JsonDocument.Parse(beforeData);
        using var afterJson = JsonDocument.Parse(afterData);
        var beforeChanges = beforeJson.RootElement.GetProperty("changes");
        var afterChanges = afterJson.RootElement.GetProperty("changes");
        beforeChanges.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("categoryId", "name");
        afterChanges.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("categoryId", "name");
        beforeChanges.GetProperty("name").GetString().Should().Be("Old name");
        beforeChanges.GetProperty("categoryId").GetInt32().Should().Be(3);
        afterChanges.GetProperty("name").GetString().Should().Be("Renamed");
        afterChanges.GetProperty("categoryId").GetInt32().Should().Be(9);
        beforeJson.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("changes");
    }

    [Fact]
    public void Build_AfterDataHasChangedFieldsChangesAndNullAcknowledgedReferences()
    {
        var before = Master();
        var after = before with { Name = "Renamed" };

        var (_, afterData) = PoiUpdateAuditPayload.Build(before, after, before.ChangedFields(after), null);

        using var json = JsonDocument.Parse(afterData);
        json.RootElement.EnumerateObject().Select(p => p.Name)
            .Should().Equal("changedFields", "changes", "acknowledgedReferences");
        json.RootElement.GetProperty("changedFields").EnumerateArray().Select(e => e.GetString())
            .Should().Equal("name");
        json.RootElement.GetProperty("acknowledgedReferences").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void Build_AfterDataIncludesAcknowledgedReferencesWhenGiven()
    {
        var before = Master();
        var after = before with { Latitude = 16.5m };
        var acknowledgement = new PoiReferenceAcknowledgement(2, 3, 4, "token-abc");

        var (_, afterData) = PoiUpdateAuditPayload.Build(
            before, after, before.ChangedFields(after), acknowledgement);

        using var json = JsonDocument.Parse(afterData);
        var references = json.RootElement.GetProperty("acknowledgedReferences");
        references.GetProperty("activeItinerariesCount").GetInt32().Should().Be(2);
        references.GetProperty("activeRoutesCount").GetInt32().Should().Be(3);
        references.GetProperty("openCommercialBookingsCount").GetInt32().Should().Be(4);
        references.GetProperty("referenceSnapshotToken").GetString().Should().Be("token-abc");
        json.RootElement.GetProperty("changes").GetProperty("latitude").GetDecimal().Should().Be(16.5m);
    }

    [Fact]
    public void Build_SerializesOpeningHoursWithIntegerDayAndTimeStrings()
    {
        var before = Master();
        var after = before with
        {
            OpeningHours =
            [
                new PoiOpeningHourValue(1, new TimeOnly(8, 0), new TimeOnly(17, 30), false),
                new PoiOpeningHourValue(2, null, null, true),
            ],
        };

        var (beforeData, afterData) = PoiUpdateAuditPayload.Build(
            before, after, before.ChangedFields(after), null);

        afterData.Should().Contain("\"dayOfWeek\":1");
        afterData.Should().Contain("\"openTime\":\"08:00:00\"");
        afterData.Should().Contain("\"closeTime\":\"17:30:00\"");
        using var json = JsonDocument.Parse(afterData);
        var hours = json.RootElement.GetProperty("changes").GetProperty("openingHours");
        hours.GetArrayLength().Should().Be(2);
        hours[0].GetProperty("dayOfWeek").ValueKind.Should().Be(JsonValueKind.Number);
        hours[0].GetProperty("isClosed").GetBoolean().Should().BeFalse();
        hours[1].GetProperty("openTime").ValueKind.Should().Be(JsonValueKind.Null);
        hours[1].GetProperty("closeTime").ValueKind.Should().Be(JsonValueKind.Null);
        hours[1].GetProperty("isClosed").GetBoolean().Should().BeTrue();
        using var beforeJson = JsonDocument.Parse(beforeData);
        beforeJson.RootElement.GetProperty("changes").GetProperty("openingHours").GetArrayLength()
            .Should().Be(0);
    }

    [Fact]
    public void Build_SerializesTagIdsAsSortedIntegerArray()
    {
        var before = Master();
        var after = before with { TagIds = [2, 5, 9] };

        var (_, afterData) = PoiUpdateAuditPayload.Build(before, after, before.ChangedFields(after), null);

        using var json = JsonDocument.Parse(afterData);
        json.RootElement.GetProperty("changes").GetProperty("tagIds").EnumerateArray()
            .Select(e => e.GetInt32()).Should().Equal(2, 5, 9);
    }

    [Fact]
    public void Build_SerializesIndoorOutdoorAsName()
    {
        var before = Master();
        var after = before with { IndoorOutdoor = IndoorOutdoorType.Mixed };

        var (beforeData, afterData) = PoiUpdateAuditPayload.Build(
            before, after, before.ChangedFields(after), null);

        using var beforeJson = JsonDocument.Parse(beforeData);
        using var afterJson = JsonDocument.Parse(afterData);
        beforeJson.RootElement.GetProperty("changes").GetProperty("indoorOutdoor").GetString()
            .Should().Be("Outdoor");
        afterJson.RootElement.GetProperty("changes").GetProperty("indoorOutdoor").GetString()
            .Should().Be("Mixed");
    }

    [Fact]
    public void Build_SerializesEveryFieldWithCamelCaseNames()
    {
        var before = Master();
        var after = new PoiMasterData(
            "New", 4, 17m, 109m, "New addr", null, IndoorOutdoorType.Indoor, 45, true,
            [new PoiOpeningHourValue(3, new TimeOnly(9, 0), new TimeOnly(10, 0), false)], [8]);
        var changed = before.ChangedFields(after);

        var (beforeData, afterData) = PoiUpdateAuditPayload.Build(before, after, changed, null);

        changed.Should().HaveCount(11);
        using var json = JsonDocument.Parse(afterData);
        json.RootElement.GetProperty("changes").EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo(
                "name", "categoryId", "latitude", "longitude", "address", "description",
                "indoorOutdoor", "averageVisitDurationMinutes", "hasShelter", "openingHours", "tagIds");
        json.RootElement.GetProperty("changes").GetProperty("description").ValueKind
            .Should().Be(JsonValueKind.Null);
        json.RootElement.GetProperty("changes").GetProperty("averageVisitDurationMinutes").GetInt32()
            .Should().Be(45);
        json.RootElement.GetProperty("changes").GetProperty("hasShelter").GetBoolean().Should().BeTrue();
        beforeData.Should().NotContain("\"Name\"").And.NotContain("\"CategoryId\"");
    }

    [Fact]
    public void Build_WithUnknownChangedField_Throws()
    {
        var before = Master();

        var act = () => PoiUpdateAuditPayload.Build(before, before, ["bogus"], null);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    private static PoiMasterData Master() =>
        new(
            "Old name", 3, 16.061234m, 108.247654m, "Old address", "Old description",
            IndoorOutdoorType.Outdoor, 90, false, [], [1]);
}