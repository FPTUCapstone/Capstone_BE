using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Domain;

public class PointOfInterestUpdateTests
{
    private static readonly DateTimeOffset CreatedAtUtc =
        new(2026, 10, 1, 1, 30, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset UpdatedAtUtc =
        new(2026, 11, 28, 9, 15, 30, TimeSpan.FromHours(7));

    private static PoiOpeningHourValue Open(byte day, int openHour = 8, int closeHour = 18) =>
        new(day, new TimeOnly(openHour, 0), new TimeOnly(closeHour, 0), false);

    private static PoiMasterData Data(
        string name = "Cham Museum",
        int categoryId = 1,
        decimal latitude = 16.060537m,
        decimal longitude = 108.223203m,
        string? address = "02 2 Thang 9",
        string? description = "Museum of Cham sculpture",
        IndoorOutdoorType indoorOutdoor = IndoorOutdoorType.Indoor,
        int duration = 90,
        bool hasShelter = true,
        IEnumerable<PoiOpeningHourValue>? hours = null,
        IEnumerable<int>? tagIds = null) =>
        PoiMasterData.Normalize(
            name,
            categoryId,
            latitude,
            longitude,
            address,
            description,
            indoorOutdoor,
            duration,
            hasShelter,
            hours ?? [Open(1)],
            tagIds ?? []);

    private static async Task<(TestDbContext Db, PoiCategory Category, Tag[] Tags)> SeedLookupsAsync(
        int tagCount = 4)
    {
        var db = new TestDbContext(
            new DbContextOptionsBuilder<TestDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        var category = PoiCategory.Create("Museum", "Cultural collection");
        var tags = Enumerable.Range(1, tagCount).Select(i => Tag.Create($"Tag {i}")).ToArray();
        db.PoiCategories.Add(category);
        db.Tags.AddRange(tags);
        await db.SaveChangesAsync();
        return (db, category, tags);
    }

    private static PointOfInterest CreatePoi(PoiCategory category) =>
        PointOfInterest.Create(
            category,
            "Cham Museum",
            16.060537m,
            108.223203m,
            42,
            CreatedAtUtc,
            "02 2 Thang 9",
            "Museum of Cham sculpture",
            IndoorOutdoorType.Indoor,
            90,
            true);

    [Fact]
    public void Normalize_TrimsRoundsAndSorts()
    {
        var data = PoiMasterData.Normalize(
            "  A  ",
            1,
            16.0612344m,
            108.2476545m,
            "   ",
            "  desc ",
            IndoorOutdoorType.Outdoor,
            60,
            false,
            [Open(3), Open(1)],
            [4, 1, 4]);

        data.Name.Should().Be("A");
        data.Address.Should().BeNull();
        data.Description.Should().Be("desc");
        data.Latitude.Should().Be(16.061234m);
        data.Longitude.Should().Be(108.247655m);
        data.OpeningHours.Select(h => h.DayOfWeek).Should().Equal((byte)1, (byte)3);
        data.TagIds.Should().Equal(1, 4);
    }

    [Fact]
    public void Normalize_InvalidInput_Throws()
    {
        var invalid = new List<Func<PoiMasterData>>
        {
            () => Data(latitude: 91m),
            () => Data(longitude: -181m),
            () => Data(name: "   "),
            () => Data(name: new string('x', PointOfInterest.NameMaxLength + 1)),
            () => Data(duration: 0),
            () => Data(indoorOutdoor: (IndoorOutdoorType)99),
            () => Data(hours: [Open(7)]),
            () => Data(hours: [new PoiOpeningHourValue(1, new TimeOnly(8, 0), null, true)]),
            () => Data(hours: [new PoiOpeningHourValue(1, new TimeOnly(18, 0), new TimeOnly(8, 0), false)]),
            () => Data(hours: [new PoiOpeningHourValue(1, new TimeOnly(8, 0), new TimeOnly(8, 0), false)]),
            () => Data(hours: [Open(2), Open(2, 9, 17)]),
        };

        foreach (var build in invalid)
        {
            build.Should().Throw<ArgumentException>();
        }
    }

    [Fact]
    public void ChangedFields_ReportsWholeFieldsSortedOrdinal()
    {
        var stored = Data(hours: [Open(1)], tagIds: [1, 2]);

        stored.ChangedFields(Data(latitude: 16.07m, hours: [Open(1, 9, 18)], tagIds: [1, 2]))
            .Should().Equal(PoiMasterDataFields.Latitude, PoiMasterDataFields.OpeningHours);
        stored.ChangedFields(Data(hours: [Open(1)], tagIds: [1, 2])).Should().BeEmpty();
        stored.ChangedFields(Data(hours: [Open(1)], tagIds: [2, 1, 2])).Should().BeEmpty();

        var everything = Data(
            name: "Other",
            categoryId: 2,
            latitude: 1m,
            longitude: 2m,
            address: "Elsewhere",
            description: "Different",
            indoorOutdoor: IndoorOutdoorType.Outdoor,
            duration: 30,
            hasShelter: false,
            hours: [Open(2)],
            tagIds: [3]);
        var changed = stored.ChangedFields(everything);
        changed.Should().HaveCount(11);
        changed.Should().BeInAscendingOrder(StringComparer.Ordinal);
        changed.Should().BeEquivalentTo(
        [
            "name", "categoryId", "latitude", "longitude", "address", "description",
            "indoorOutdoor", "averageVisitDurationMinutes", "hasShelter", "openingHours", "tagIds",
        ]);
    }

    [Fact]
    public void IsPlanningAffecting_TrueOnlyForLatLngHoursCategory()
    {
        var stored = Data(hours: [Open(1)], tagIds: [1]);

        stored.IsPlanningAffecting(Data(latitude: 16.07m, hours: [Open(1)], tagIds: [1])).Should().BeTrue();
        stored.IsPlanningAffecting(Data(longitude: 108.3m, hours: [Open(1)], tagIds: [1])).Should().BeTrue();
        stored.IsPlanningAffecting(Data(hours: [Open(1, 9, 18)], tagIds: [1])).Should().BeTrue();
        stored.IsPlanningAffecting(Data(categoryId: 2, hours: [Open(1)], tagIds: [1])).Should().BeTrue();

        stored.IsPlanningAffecting(Data(name: "Renamed", hours: [Open(1)], tagIds: [1])).Should().BeFalse();
        stored.IsPlanningAffecting(Data(description: "New", hours: [Open(1)], tagIds: [1])).Should().BeFalse();
        stored.IsPlanningAffecting(Data(hours: [Open(1)], tagIds: [1, 2])).Should().BeFalse();
        stored.IsPlanningAffecting(Data(hasShelter: false, hours: [Open(1)], tagIds: [1])).Should().BeFalse();
        stored.IsPlanningAffecting(Data(hours: [Open(1)], tagIds: [1])).Should().BeFalse();
    }

    [Fact]
    public async Task ToMasterData_RoundTripsCreatedPoi()
    {
        var (db, category, tags) = await SeedLookupsAsync();
        await using var _ = db;
        var poi = CreatePoi(category);
        poi.AddOpeningHour(PoiOpeningHour.Create(3, new TimeOnly(9, 0), new TimeOnly(17, 0), false));
        poi.AddOpeningHour(PoiOpeningHour.Create(1, null, null, true));
        poi.AddTag(tags[2]);
        poi.AddTag(tags[0]);

        var data = poi.ToMasterData();

        data.Name.Should().Be("Cham Museum");
        data.CategoryId.Should().Be(category.Id);
        data.Latitude.Should().Be(16.060537m);
        data.Longitude.Should().Be(108.223203m);
        data.Address.Should().Be("02 2 Thang 9");
        data.Description.Should().Be("Museum of Cham sculpture");
        data.IndoorOutdoor.Should().Be(IndoorOutdoorType.Indoor);
        data.AverageVisitDurationMinutes.Should().Be(90);
        data.HasShelter.Should().BeTrue();
        data.OpeningHours.Should().Equal(
            new PoiOpeningHourValue(1, null, null, true),
            new PoiOpeningHourValue(3, new TimeOnly(9, 0), new TimeOnly(17, 0), false));
        data.TagIds.Should().Equal(tags[0].Id, tags[2].Id);
    }

    [Fact]
    public async Task ApplyMasterData_UpdatesFieldsAndBumpsUpdatedAt()
    {
        var (db, category, tags) = await SeedLookupsAsync();
        await using var _ = db;
        var other = PoiCategory.Create("Beach", null);
        db.PoiCategories.Add(other);
        await db.SaveChangesAsync();
        var poi = CreatePoi(category);

        var data = Data(
            name: "  My Khe  ",
            categoryId: other.Id,
            latitude: 16.0612344m,
            longitude: 108.247654m,
            address: null,
            description: "  Sandy  ",
            indoorOutdoor: IndoorOutdoorType.Outdoor,
            duration: 45,
            hasShelter: false,
            hours: [Open(2)],
            tagIds: [tags[1].Id]);

        poi.ApplyMasterData(data, other, [tags[1]], UpdatedAtUtc);

        poi.Name.Should().Be("My Khe");
        poi.Category.Should().BeSameAs(other);
        poi.CategoryId.Should().Be(other.Id);
        poi.Latitude.Should().Be(16.061234m);
        poi.Longitude.Should().Be(108.247654m);
        poi.Address.Should().BeNull();
        poi.Description.Should().Be("Sandy");
        poi.IndoorOutdoor.Should().Be(IndoorOutdoorType.Outdoor);
        poi.AverageVisitDurationMinutes.Should().Be(45);
        poi.HasShelter.Should().BeFalse();
        poi.UpdatedAtUtc.Should().Be(UpdatedAtUtc.ToUniversalTime());
        poi.UpdatedAtUtc.Offset.Should().Be(TimeSpan.Zero);
        poi.Status.Should().Be(PointOfInterestStatus.Active);
        poi.CreatedAtUtc.Should().Be(CreatedAtUtc);
        poi.ToMasterData().ChangedFields(data).Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyMasterData_KeepsReviewTimestampWhenIndoorOutdoorUnchanged()
    {
        var (db, category, _) = await SeedLookupsAsync();
        await using var _ = db;
        var poi = CreatePoi(category);
        var reviewed = new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
        poi.ReviewIndoorOutdoor(IndoorOutdoorType.Indoor, reviewed);

        poi.ApplyMasterData(
            Data(categoryId: category.Id, name: "Renamed"),
            category,
            [],
            UpdatedAtUtc);

        poi.IndoorOutdoorReviewedAtUtc.Should().Be(reviewed);
        poi.UpdatedAtUtc.Should().Be(UpdatedAtUtc.ToUniversalTime());
    }

    [Fact]
    public async Task ApplyMasterData_SetsReviewTimestampWhenChanged()
    {
        var (db, category, _) = await SeedLookupsAsync();
        await using var _ = db;
        var poi = CreatePoi(category);

        poi.ApplyMasterData(
            Data(categoryId: category.Id, indoorOutdoor: IndoorOutdoorType.Mixed),
            category,
            [],
            UpdatedAtUtc);

        poi.IndoorOutdoor.Should().Be(IndoorOutdoorType.Mixed);
        poi.IndoorOutdoorReviewedAtUtc.Should().Be(UpdatedAtUtc.ToUniversalTime());
        poi.UpdatedAtUtc.Should().Be(UpdatedAtUtc.ToUniversalTime());
    }

    [Fact]
    public async Task ApplyMasterData_ReconcilesChildrenInPlace()
    {
        var (db, category, tags) = await SeedLookupsAsync();
        await using var _ = db;
        var poi = CreatePoi(category);
        poi.AddOpeningHour(PoiOpeningHour.Create(0, new TimeOnly(8, 0), new TimeOnly(12, 0), false));
        poi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(8, 0), new TimeOnly(12, 0), false));
        poi.AddTag(tags[0]);
        poi.AddTag(tags[1]);
        var dayOne = poi.OpeningHours.Single(h => h.DayOfWeek == 1);
        var tagTwo = poi.PoiTags.Single(t => ReferenceEquals(t.Tag, tags[1]));

        poi.ApplyMasterData(
            Data(
                categoryId: category.Id,
                hours: [Open(1, 9, 20), Open(2)],
                tagIds: [tags[1].Id, tags[2].Id]),
            category,
            [tags[1], tags[2]],
            UpdatedAtUtc);

        poi.OpeningHours.Select(h => h.DayOfWeek).Should().BeEquivalentTo(new byte[] { 1, 2 });
        poi.OpeningHours.Single(h => h.DayOfWeek == 1).Should().BeSameAs(dayOne);
        dayOne.OpenTime.Should().Be(new TimeOnly(9, 0));
        dayOne.CloseTime.Should().Be(new TimeOnly(20, 0));
        poi.PoiTags.Select(t => t.Tag.Id).Should().BeEquivalentTo([tags[1].Id, tags[2].Id]);
        poi.PoiTags.Should().Contain(tagTwo);

        var stable = poi.ToMasterData();
        poi.ApplyMasterData(stable, category, [tags[1], tags[2]], UpdatedAtUtc);
        poi.ToMasterData().Should().BeEquivalentTo(stable);
        poi.OpeningHours.Should().HaveCount(2);
        poi.PoiTags.Should().HaveCount(2);

        poi.ApplyMasterData(
            Data(categoryId: category.Id, hours: [], tagIds: []),
            category,
            [],
            UpdatedAtUtc);

        poi.OpeningHours.Should().BeEmpty();
        poi.PoiTags.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyMasterData_OnInactivePoi_ThrowsInvalidOperationException_AndStatusStays()
    {
        var (db, category, _) = await SeedLookupsAsync();
        await using var _ = db;
        var poi = CreatePoi(category);
        poi.TryDeactivate(CreatedAtUtc.AddDays(1));
        var deactivatedAt = poi.UpdatedAtUtc;

        var act = () => poi.ApplyMasterData(
            Data(categoryId: category.Id, name: "Renamed"),
            category,
            [],
            UpdatedAtUtc);

        act.Should().Throw<InvalidOperationException>();
        poi.Status.Should().Be(PointOfInterestStatus.Inactive);
        poi.Name.Should().Be("Cham Museum");
        poi.UpdatedAtUtc.Should().Be(deactivatedAt);
    }

    [Fact]
    public async Task ApplyMasterData_CategoryMismatch_Throws()
    {
        var (db, category, _) = await SeedLookupsAsync();
        await using var _ = db;
        var poi = CreatePoi(category);

        var act = () => poi.ApplyMasterData(
            Data(categoryId: category.Id + 1, name: "Renamed"),
            category,
            [],
            UpdatedAtUtc);

        act.Should().Throw<ArgumentException>();
        poi.Name.Should().Be("Cham Museum");
    }

    [Fact]
    public async Task ApplyMasterData_TagsDoNotMatchTagIds_Throws()
    {
        var (db, category, tags) = await SeedLookupsAsync();
        await using var _ = db;
        var poi = CreatePoi(category);

        var act = () => poi.ApplyMasterData(
            Data(categoryId: category.Id, tagIds: [tags[0].Id, tags[1].Id]),
            category,
            [tags[0]],
            UpdatedAtUtc);

        act.Should().Throw<ArgumentException>();
        poi.PoiTags.Should().BeEmpty();
    }

    [Fact]
    public void CreatePoiUpdated_SetsAuditShape()
    {
        var audit = AuditLog.CreatePoiUpdated(7, 42, "{\"changes\":{}}", "{\"changedFields\":[]}", UpdatedAtUtc);

        audit.ActionType.Should().Be(AuditActionTypes.PoiUpdate);
        AuditActionTypes.PoiUpdate.Should().Be("POI_UPDATE");
        audit.AffectedEntity.Should().Be(AuditEntityTypes.PointOfInterest);
        audit.AffectedEntityId.Should().Be(42);
        audit.ActorUserId.Should().Be(7);
        audit.Result.Should().Be(AuditOutcome.Success);
        audit.BeforeData.Should().Be("{\"changes\":{}}");
        audit.AfterData.Should().Be("{\"changedFields\":[]}");
    }

    [Fact]
    public void CreatePoiUpdated_InvalidArguments_Throw()
    {
        var before = () => AuditLog.CreatePoiUpdated(7, 42, " ", "{}", UpdatedAtUtc);
        var after = () => AuditLog.CreatePoiUpdated(7, 42, "{}", "", UpdatedAtUtc);
        var actor = () => AuditLog.CreatePoiUpdated(0, 42, "{}", "{}", UpdatedAtUtc);
        var poi = () => AuditLog.CreatePoiUpdated(7, 0, "{}", "{}", UpdatedAtUtc);

        before.Should().Throw<ArgumentException>();
        after.Should().Throw<ArgumentException>();
        actor.Should().Throw<ArgumentOutOfRangeException>();
        poi.Should().Throw<ArgumentOutOfRangeException>();
    }
}