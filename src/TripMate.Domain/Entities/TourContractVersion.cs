namespace TripMate.Domain.Entities;

public sealed class TourContractVersion
{
    private TourContractVersion() { }

    public long Id { get; private set; }
    public long? TourId { get; private set; }
    public long? OperatorUserId { get; private set; }
    public long UploadedBy { get; private set; }
    public string FileName { get; private set; } = null!;
    public string StorageKey { get; private set; } = null!;
    public string Sha256 { get; private set; } = null!;
    public DateTimeOffset UploadedAt { get; private set; }

    public static TourContractVersion Create(
        long operatorUserId, long uploadedBy, string fileName, string storageKey, string sha256, DateTimeOffset uploadedAt) => new()
        {
            OperatorUserId = operatorUserId,
            UploadedBy = uploadedBy,
            FileName = fileName,
            StorageKey = storageKey,
            Sha256 = sha256,
            UploadedAt = uploadedAt
        };
}
