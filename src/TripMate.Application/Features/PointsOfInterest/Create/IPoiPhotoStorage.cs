using TripMate.Application.Common.Media;

namespace TripMate.Application.Features.PointsOfInterest.Create;

public interface IPoiPhotoStorage
{
    Task<Uri?> UploadAsync(string publicId, InspectedTourMediaImage image, CancellationToken cancellationToken);

    Task DeleteAsync(string publicId, CancellationToken cancellationToken);
}