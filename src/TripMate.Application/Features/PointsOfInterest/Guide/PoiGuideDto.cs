using System.Text.Json.Serialization;

namespace TripMate.Application.Features.PointsOfInterest.Guide;

public sealed record PoiGuideActivity(string Title, int? Minutes = null, string? Notes = null);
public sealed record PoiGuideAmenity(string Code, string State);
public sealed record PoiGuideFaq(string Question, string Answer);
public sealed record PoiGuidePrice(
    string Label, [property: JsonRequired] decimal AmountMin, decimal? AmountMax,
    string Unit, string Currency, DateTimeOffset ValidUntil);
public sealed record PoiGuidePhotoCredit(long PhotoId, string Alt, string Credit, string License, string Url);
public sealed record PoiGuideSource(
    string FieldPath, string Url, string Publisher, DateTimeOffset CheckedAtUtc, DateTimeOffset ValidUntil);

public record PoiGuidePayload(
    int SchemaVersion,
    string[]? Highlights = null,
    PoiGuideActivity[]? Activities = null,
    string[]? BestTimes = null,
    PoiGuideAmenity[]? Amenities = null,
    string[]? Audiences = null,
    PoiGuidePrice[]? Prices = null,
    string[]? Access = null,
    string[]? Rules = null,
    PoiGuideFaq[]? Faq = null,
    PoiGuidePhotoCredit[]? PhotoCredits = null);

public sealed record PoiGuideDto : PoiGuidePayload
{
    public int Version { get; }
    public DateTimeOffset PublishedAtUtc { get; }
    public DateTimeOffset ContentCheckedAtUtc { get; }
    public PoiGuideSource[] Sources { get; }

    internal PoiGuideDto(PoiGuidePayload filtered, int version, DateTimeOffset publishedAtUtc,
        PoiGuideSource[] sources) : base(filtered)
    {
        Version = version;
        PublishedAtUtc = publishedAtUtc;
        ContentCheckedAtUtc = sources.Min(source => source.CheckedAtUtc);
        Sources = sources;
    }
}