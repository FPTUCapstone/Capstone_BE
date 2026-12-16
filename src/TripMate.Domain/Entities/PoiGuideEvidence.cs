namespace TripMate.Domain.Entities;

public sealed class PoiGuideEvidence
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";

    private PoiGuideEvidence() { }

    internal PoiGuideEvidence(
        PoiGuideRevision revision, string fieldPath, string url, string publisher,
        DateTimeOffset checkedAtUtc, DateTimeOffset validUntil, string decision,
        long? photoId, string? rights, string? credit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(publisher);
        if (decision is not (Pending or Approved)) throw new ArgumentOutOfRangeException(nameof(decision));
        if (validUntil <= checkedAtUtc) throw new ArgumentOutOfRangeException(nameof(validUntil));
        Revision = revision;
        FieldPath = fieldPath;
        Url = url;
        Publisher = publisher;
        CheckedAtUtc = checkedAtUtc.ToUniversalTime();
        ValidUntil = validUntil.ToUniversalTime();
        Decision = decision;
        PhotoId = photoId;
        Rights = rights;
        Credit = credit;
    }

    public long Id { get; private set; }
    public long RevisionId { get; private set; }
    public PoiGuideRevision Revision { get; private set; } = null!;
    public string FieldPath { get; private set; } = null!;
    public string Url { get; private set; } = null!;
    public string Publisher { get; private set; } = null!;
    public DateTimeOffset CheckedAtUtc { get; private set; }
    public DateTimeOffset ValidUntil { get; private set; }
    public string Decision { get; private set; } = Pending;
    public long? PhotoId { get; private set; }
    public string? Rights { get; private set; }
    public string? Credit { get; private set; }

    internal void Approve() => Decision = Approved;
}