using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.CommercialServices.Common;

/// <summary>
/// The single definition of "a commercial service a traveler may see in the public catalog",
/// shared by Explore (UC-30) and Nearby (TM-231) so the two lists can never disagree.
/// </summary>
public static class PublicCommercialServiceCatalog
{
    public static IQueryable<CommercialService> Listed(IApplicationDbContext dbContext) =>
        dbContext.CommercialServices
            .AsNoTracking()
            .Where(service =>
                service.AvailabilityStatus == CommercialService.AvailabilityAvailable
                && service.Provider.Status == ServiceProvider.StatusActive
                // TM-77 finding P1-TM77-1: a direct-provider service (linked to a POI, same join
                // the booking path applies in CommercialServiceBookingHandler.Services()) must not
                // surface on the catalog once its owning account is locked or forced to change
                // password — otherwise the traveler sees it here and only hits 404/MSG75 when
                // booking it. A service with no PoiId isn't reached through that account-linked
                // path at all, so it's exempt — a Provider is allowed to have no User yet (not
                // onboarded) and still sell services this way.
                && (!service.PoiId.HasValue
                    || (service.Provider.User != null
                        && service.Provider.User.Role == UserRole.ServiceProvider
                        && service.Provider.User.Status == AccountStatus.Active
                        && !service.Provider.User.MustChangePassword))
                && (!service.PoiId.HasValue || dbContext.PointsOfInterest.Any(p => p.Id == service.PoiId.Value && p.Status == PointOfInterestStatus.Active)));
}