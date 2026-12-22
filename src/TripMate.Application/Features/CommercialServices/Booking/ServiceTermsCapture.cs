using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.CommercialServices.Booking;

/// <summary>TM-253 (D3): reads the service's place and freezes the terms the traveler agrees to.</summary>
internal static class ServiceTermsCapture
{
    public static async Task<ServiceTerms> CaptureAsync(IApplicationDbContext db, CommercialService service,
        string paymentPolicy, DateTimeOffset nowUtc, CancellationToken token, bool priceFromOffer = false)
    {
        var place = service.PoiId is not long poiId ? null : await db.PointsOfInterest.AsNoTracking()
            .Where(poi => poi.Id == poiId)
            .Select(poi => new ServicePlace(poi.Address, poi.Latitude, poi.Longitude))
            .SingleOrDefaultAsync(token);
        return ServiceTerms.Capture(service, paymentPolicy, place, nowUtc, priceFromOffer);
    }
}