namespace TripMate.Domain.Entities;

public sealed class PoiGuideRevision
{
    public const string Draft = "Draft";
    public const string Published = "Published";
    public const string Archived = "Archived";

    private readonly List<PoiGuideEvidence> _evidence = [];
    private PoiGuideRevision() { }

    public long Id { get; private set; }
    public long PoiId { get; private set; }
    public int VersionNo { get; private set; }
    public int SchemaVersion { get; private set; }
    public string PayloadJson { get; private set; } = null!;
    public string Status { get; private set; } = Draft;
    public long EditorId { get; private set; }
    public long? ReviewerId { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? PublishedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public IReadOnlyCollection<PoiGuideEvidence> Evidence => _evidence.AsReadOnly();

    public static PoiGuideRevision CreateDraft(
        long poiId, int versionNo, int schemaVersion, string payloadJson, long editorId, DateTimeOffset createdAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(poiId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(versionNo);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(schemaVersion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(editorId);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);
        return new PoiGuideRevision
        {
            PoiId = poiId,
            VersionNo = versionNo,
            SchemaVersion = schemaVersion,
            PayloadJson = payloadJson,
            EditorId = editorId,
            CreatedAtUtc = createdAtUtc.ToUniversalTime(),
        };
    }

    public void AddEvidence(
        string fieldPath, string url, string publisher, DateTimeOffset checkedAtUtc, DateTimeOffset validUntil,
        string decision, long? photoId = null, string? rights = null, string? credit = null)
    {
        if (Status != Draft) throw new InvalidOperationException("Only drafts accept evidence.");
        _evidence.Add(new PoiGuideEvidence(this, fieldPath, url, publisher, checkedAtUtc,
            validUntil, decision, photoId, rights, credit));
    }

    public void Publish(long reviewerId, DateTimeOffset publishedAtUtc)
    {
        if (Status != Draft) throw new InvalidOperationException("Only drafts can be published.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reviewerId);
        if (publishedAtUtc < CreatedAtUtc) throw new ArgumentOutOfRangeException(nameof(publishedAtUtc));
        ApproveEvidence();
        ReviewerId = reviewerId;
        PublishedAtUtc = publishedAtUtc.ToUniversalTime();
        Status = Published;
    }

    private void ApproveEvidence()
    {
        foreach (var source in _evidence) source.Approve();
    }

    public void Archive() => Status = Archived;
}