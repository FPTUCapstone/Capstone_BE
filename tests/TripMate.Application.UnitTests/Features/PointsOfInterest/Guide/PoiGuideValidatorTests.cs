using System.Text.Json;

using FluentAssertions;

using TripMate.Application.Features.PointsOfInterest.Guide;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Guide;

public sealed class PoiGuideValidatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
    private const string Website = "https://example.org/guide";
    private static PoiGuideSource Source(string path, int age = 1) =>
        new(path, Website, "Tourism Office", Now.AddDays(-age), Now.AddYears(2));

    [Fact]
    public void MissingGuideAndUnsupportedSchema_AreNotPublished()
    {
        PoiGuideValidator.ToPublic(null, [], [], Now, 1, Now).Should().BeNull();
        var unsupported = new PoiGuidePayload(2, Highlights: ["Example"]);
        PoiGuideValidator.Validate(unsupported, [], [], Now).Should().NotBeEmpty();
        PoiGuideValidator.ToPublic(unsupported, [Source("highlights[0]")], [], Now, 1, Now).Should().BeNull();
        var draft = unsupported with { SchemaVersion = 1 };
        PoiGuideValidator.Validate(draft, null, [], Now).Should().BeEmpty();
        PoiGuideValidator.Validate(draft, null, [], Now, true).Should().NotBeEmpty();
        PoiGuideValidator.ToPublic(draft, null, [], Now, 1, Now).Should().BeNull();
    }

    [Fact]
    public void FullGuide_HasPublicSourcesAndIndependentVerificationTime()
    {
        var data = new PoiGuidePayload(1, Highlights: ["View"], BestTimes: ["Morning"],
            Activities: [new("Walk", 15, "Bring shoes")], Amenities: [new("parking", "unknown")],
            Audiences: ["Visitors"], Access: ["Entrance"], Rules: ["Keep quiet"],
            Prices: [new("Locker", 0, 10000, "day", "VND", Now.AddDays(10))],
            Faq: [new("Where?", "Here")], PhotoCredits: [new(7, "Sand", "Author", "CC BY", Website)]);
        var sources = new[] { "highlights", "activities", "prices", "amenities", "audiences", "access",
            "rules", "faq", "photoCredits", "bestTimes" }.Select(path => Source(path + "[0]")).ToArray();
        PoiGuideValidator.Validate(data, sources, [7], Now, true).Should().BeEmpty();
        var result = PoiGuideValidator.ToPublic(data, sources, [7], Now, 3, Now)!;
        result.ContentCheckedAtUtc.Should().Be(Now.AddDays(-1));
        result.PublishedAtUtc.Should().Be(Now);
        result.Version.Should().Be(3);
        result.Sources.Should().HaveCount(10);
        result.Prices!.Single().ValidUntil.Should().Be(Now.AddDays(10));
        var json = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
        json.Should().Contain("\"schemaVersion\":1").And.Contain("\"photoCredits\"");
        PoiGuideValidator.ToPublic(data, sources, [], Now, 3, Now)!.PhotoCredits.Should().BeEmpty();
        PoiGuideValidator.Validate(data, sources, [], Now).Should().NotBeEmpty();
    }

    [Fact]
    public void Filtering_UsesOriginalPathsThenReindexesAndCapsDeadlines()
    {
        var data = new PoiGuidePayload(1, Access: ["Old", "Current"],
            Prices: [new("Fee", 2, null, "person", "VND", Now.AddDays(7))],
            Activities: [new("Walk", Notes: "Use path")]);
        PoiGuideSource[] sources = [Source("access[0]", 90), Source("access[1]", 4), Source("prices[0]", 30),
            Source("activities[0].title"), Source("activities[0].notes") with { ValidUntil = Now }];
        PoiGuideValidator.Validate(data, sources, [], Now, true).Should().NotBeEmpty();
        var result = PoiGuideValidator.ToPublic(data, sources, [], Now, 1, Now)!;
        result.Access.Should().Equal("Current");
        result.Prices.Should().BeEmpty();
        result.Activities.Should().BeEmpty();
        result.Sources.Should().ContainSingle().Which.Should().Be(
            sources[1] with { FieldPath = "access[0]", ValidUntil = Now.AddDays(86) });
        result.ContentCheckedAtUtc.Should().Be(Now.AddDays(-4));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user:pass@example.org")]
    [InlineData("https://localhost")]
    [InlineData("https://10.0.0.1/path")]
    [InlineData("https://[::1]/")]
    [InlineData("https://test.local/")]
    [InlineData("https://example.org/path?token=secret")]
    public void UnsafeSources_AreNeverPublished(string url)
    {
        var data = new PoiGuidePayload(1, Highlights: ["Example"]);
        var source = Source("highlights[0]") with { Url = url };
        PoiGuideValidator.Validate(data, [source], [], Now).Should().NotBeEmpty();
        PoiGuideValidator.ToPublic(data, [source], [], Now, 1, Now).Should().BeNull();
    }

    [Fact]
    public void MissingPriceAmount_IsNotInterpretedAsFree()
    {
        const string json = """{"schemaVersion":1,"prices":[{"label":"Locker","unit":"day","currency":"VND","validUntil":"2027-01-01T00:00:00Z"}]}""";
        FluentActions.Invoking(() => JsonSerializer.Deserialize<PoiGuidePayload>(json, JsonSerializerOptions.Web))
            .Should().Throw<JsonException>();
    }

    [Fact]
    public void SourceDeadline_CapsPriceAndRemovesItAtExpiry()
    {
        var data = new PoiGuidePayload(1, Prices: [new("Ticket", 0, null, "adult", "VND", Now.AddYears(1))]);
        var citation = Source("prices[0]");
        var result = PoiGuideValidator.ToPublic(data, [citation], [], Now, 1, Now)!;
        result.Prices!.Single().ValidUntil.Should().Be(Now.AddDays(29));
        PoiGuideValidator.ToPublic(data, [citation], [], Now.AddDays(29), 1, Now).Should().BeNull();
    }

    [Fact]
    public void InvalidFields_AreRejectedEvenInDrafts()
    {
        PoiGuidePayload[] invalid = [
            new(1, Highlights: ["<script>"]),
            new(1, Highlights: [new string('a', 100_000)]),
            new(1, Activities: [new("Walk", 0)]),
            new(1, Activities: [null!]),
            new(1, Amenities: [new("invented", "yes")]),
            new(1, Amenities: [new("shade", "maybe")]),
            new(1, Prices: [new("Fee", 3, 2, "day", "VND", Now.AddDays(1))]),
            new(1, Prices: [new("Fee", -1, null, "day", "VND", Now.AddDays(1))]),
            new(1, Prices: [new("Fee", 0, null, "day", "USD", Now.AddDays(1))]),
            new(1, PhotoCredits: [new(1, "Caption", "Name", "", Website)])
        ];
        foreach (var data in invalid)
            PoiGuideValidator.Validate(data, [], [1], Now).Should().NotBeEmpty();

        var valid = new PoiGuidePayload(1, Highlights: ["Text"]);
        PoiGuideValidator.Validate(valid, [Source("highlights[1]")], [], Now).Should().NotBeEmpty();
        PoiGuideValidator.Validate(valid, [Source("highlights[0]", -1)], [], Now).Should().NotBeEmpty();
    }
}