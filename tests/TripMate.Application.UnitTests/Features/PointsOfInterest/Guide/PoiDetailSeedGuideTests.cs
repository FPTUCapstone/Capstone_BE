using System.Text.Json;

using FluentAssertions;

using TripMate.Application.Features.PointsOfInterest.Guide;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Guide;

/// <summary>
/// POI-DETAIL-SEED: every guide the seed migration publishes must survive the public projection unchanged,
/// so no curated item is silently dropped for a missing or malformed citation.
/// </summary>
public sealed class PoiDetailSeedGuideTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static TheoryData<int> SeededPoiIds()
    {
        var data = new TheoryData<int>();
        foreach (var poi in Document().RootElement.GetProperty("pois").EnumerateArray())
        {
            data.Add(poi.GetProperty("id").GetInt32());
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SeededPoiIds))]
    public void SeededGuide_IsPublishableAndKeepsEveryItem(int poiId)
    {
        var (payload, sources, checkedAt) = Load(poiId);
        var now = checkedAt.AddHours(12);

        PoiGuideValidator.Validate(payload, sources, [], now, publish: true).Should().BeEmpty();
        var result = PoiGuideValidator.ToPublic(payload, sources, [], now, 1, now);

        result.Should().NotBeNull();
        Count(result!).Should().Be(Count(payload));
        result!.Sources.Should().HaveCount(sources.Length);
    }

    [Theory]
    [MemberData(nameof(SeededPoiIds))]
    public void SeededGuide_HidesPricesAfterThirtyDaysButKeepsHighlights(int poiId)
    {
        var (payload, sources, checkedAt) = Load(poiId);
        var later = checkedAt.AddDays(31);

        var result = PoiGuideValidator.ToPublic(payload, sources, [], later, 1, checkedAt);

        (result?.Prices ?? []).Should().BeEmpty();
        (result?.BestTimes ?? []).Should().BeEmpty();
        (result?.Highlights ?? []).Should().HaveCount(payload.Highlights?.Length ?? 0);
    }

    private static int Count(PoiGuidePayload payload) =>
        (payload.Highlights?.Length ?? 0) + (payload.Activities?.Length ?? 0) + (payload.BestTimes?.Length ?? 0) +
        (payload.Amenities?.Length ?? 0) + (payload.Audiences?.Length ?? 0) + (payload.Prices?.Length ?? 0) +
        (payload.Access?.Length ?? 0) + (payload.Rules?.Length ?? 0) + (payload.Faq?.Length ?? 0) +
        (payload.PhotoCredits?.Length ?? 0);

    private static (PoiGuidePayload Payload, PoiGuideSource[] Sources, DateTimeOffset CheckedAt) Load(int poiId)
    {
        using var document = Document();
        var root = document.RootElement;
        var checkedAt = DateTimeOffset.Parse(root.GetProperty("checkedAtUtc").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        var validUntil = DateTimeOffset.Parse(root.GetProperty("evidenceValidUntilUtc").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        var poi = root.GetProperty("pois").EnumerateArray().Single(item => item.GetProperty("id").GetInt32() == poiId);
        var payload = poi.GetProperty("payload").Deserialize<PoiGuidePayload>(Web)!;
        var sources = poi.GetProperty("evidence").EnumerateArray()
            .Select(item => new PoiGuideSource(
                item.GetProperty("fieldPath").GetString()!,
                item.GetProperty("url").GetString()!,
                item.GetProperty("publisher").GetString()!,
                checkedAt,
                validUntil))
            .ToArray();
        return (payload, sources, checkedAt);
    }

    private static JsonDocument Document()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TripMate.slnx")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the test runs inside the repository");
        var path = Path.Combine(directory!.FullName, "database", "poi-enrichment", "poi-detail-seed", "generated", "guides.json");
        return JsonDocument.Parse(File.ReadAllText(path));
    }
}