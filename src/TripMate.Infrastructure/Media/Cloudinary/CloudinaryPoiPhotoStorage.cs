using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Media;
using TripMate.Application.Features.PointsOfInterest.Create;

namespace TripMate.Infrastructure.Media.Cloudinary;

internal sealed class CloudinaryPoiPhotoStorage(ICloudinaryClient client, ILogger<CloudinaryPoiPhotoStorage> logger)
    : IPoiPhotoStorage
{
    public async Task<Uri?> UploadAsync(
        string publicId, InspectedTourMediaImage image, CancellationToken cancellationToken)
    {
        var response = await client.UploadAsync(new CloudinaryUploadRequest(
            publicId, image.ContentType, image.Bytes,
            Overwrite: false, UseFilename: false, UniqueFilename: false, DiscardOriginalFilename: true), cancellationToken);
        return response.Outcome == CloudinaryUploadOutcome.Succeeded
            && response.PublicId == publicId
            && response.SecureUrl is { IsAbsoluteUri: true, Scheme: "https" } uri
            && uri.AbsoluteUri.Length <= TripMate.Domain.Entities.PoiPhoto.UrlMaxLength
            ? uri : null;
    }

    public async Task DeleteAsync(string publicId, CancellationToken cancellationToken)
    {
        var outcome = await client.DestroyAsync(new CloudinaryDeleteRequest(publicId, Invalidate: true), cancellationToken);
        if (outcome is not (CloudinaryDeleteOutcome.Deleted or CloudinaryDeleteOutcome.AlreadyAbsent))
            logger.LogWarning("Failed to remove uncommitted POI photo {PublicId}", publicId);
    }
}