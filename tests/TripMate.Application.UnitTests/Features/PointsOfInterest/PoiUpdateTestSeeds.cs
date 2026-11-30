using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest;

/// <summary>Shared in-memory seeds for the UC-52 Update POI tests.</summary>
internal static class PoiUpdateTestSeeds
{
    public static readonly DateTimeOffset Now = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);

    public static async Task<User> SeedUser(TestDbContext db, UserRole role, AccountStatus status = AccountStatus.Active)
    {
        var user = new User
        {
            Email = $"user_{Guid.NewGuid():N}@tripmate.test",
            FullName = "Test User",
            Role = role,
            Status = status,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
            EmailVerifiedAtUtc = Now,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    public static async Task<PoiCategory> SeedCategory(TestDbContext db, string name)
    {
        var category = PoiCategory.Create(name, null);
        db.PoiCategories.Add(category);
        await db.SaveChangesAsync();
        return category;
    }

    public static async Task<Tag> SeedTag(TestDbContext db, string name)
    {
        var tag = Tag.Create(name);
        db.Tags.Add(tag);
        await db.SaveChangesAsync();
        return tag;
    }

    public static async Task<PointOfInterest> SeedPoi(
        TestDbContext db,
        string name,
        int categoryId,
        IReadOnlyCollection<PoiOpeningHour>? hours = null,
        IReadOnlyCollection<int>? tagIds = null,
        PointOfInterestStatus status = PointOfInterestStatus.Active)
    {
        var category = await db.PoiCategories.FindAsync(categoryId)
            ?? throw new InvalidOperationException($"Category {categoryId} was not seeded.");
        var poi = PointOfInterest.Create(category, name, 16.061234m, 108.247654m, 1, Now);
        foreach (var hour in hours ?? [])
        {
            poi.AddOpeningHour(hour);
        }

        foreach (var tagId in tagIds ?? [])
        {
            poi.AddTag(db.Tags.Single(tag => tag.Id == tagId));
        }

        if (status == PointOfInterestStatus.Inactive)
        {
            poi.TryDeactivate(Now);
        }

        db.PointsOfInterest.Add(poi);
        await db.SaveChangesAsync();
        return poi;
    }

    /// <summary>
    /// Seeds <paramref name="itineraries"/> Active itineraries each visiting the POI, <paramref name="routes"/>
    /// Active routes to fresh Active POIs, and <paramref name="pendingBookings"/> pending bookings on a
    /// commercial service attached to the POI.
    /// </summary>
    public static async Task SeedReferences(
        TestDbContext db,
        long poiId,
        int itineraries,
        int routes,
        int pendingBookings)
    {
        var poi = await db.PointsOfInterest.FindAsync(poiId)
            ?? throw new InvalidOperationException($"POI {poiId} was not seeded.");

        for (var i = 0; i < itineraries; i++)
        {
            var itinerary = Itinerary.CreateManual(1, $"Itinerary {i}", Itinerary.ActiveStatus, Now);
            itinerary.AddItem(ItineraryItem.CreateVisit(
                1, poiId, Now.AddDays(1), Now.AddDays(1).AddHours(1), false, null, null));
            db.Itineraries.Add(itinerary);
        }

        for (var i = 0; i < routes; i++)
        {
            var other = PointOfInterest.Create(poi.Category, $"Route target {i}", 16.1m, 108.1m, 1, Now);
            db.PointsOfInterest.Add(other);
            await db.SaveChangesAsync();
            db.RouteSegments.Add(RouteSegment.Create(
                poi, other, 5.0m, 15, TransportMode.Car, null, 1, Guid.NewGuid(), Now));
        }

        if (pendingBookings > 0)
        {
            var provider = ServiceProvider.Create("Booking provider", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
            var service = NewService(provider, poiId, "Booked service");
            db.ServiceProviders.Add(provider);
            db.CommercialServices.Add(service);
            await db.SaveChangesAsync();

            for (var i = 0; i < pendingBookings; i++)
            {
                db.ServiceBookings.Add(ServiceBooking.CreatePendingRequest(
                    1, service.Id, Now.AddDays(2), null, 1, 100000m, Now));
            }
        }

        await db.SaveChangesAsync();
    }

    public static async Task SeedProviderLink(TestDbContext db, long poiId, int serviceCount)
    {
        var poi = await db.PointsOfInterest.FindAsync(poiId)
            ?? throw new InvalidOperationException($"POI {poiId} was not seeded.");
        var provider = ServiceProvider.Create("Linked provider", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
        db.ServiceProviders.Add(provider);
        db.ProviderPoiLinks.Add(ProviderPoiLink.Create(provider, poi));
        for (var i = 0; i < serviceCount; i++)
        {
            db.CommercialServices.Add(NewService(provider, poiId, $"Linked service {i}"));
        }

        await db.SaveChangesAsync();
    }

    private static CommercialService NewService(ServiceProvider provider, long poiId, string name) =>
        CommercialService.Create(
            provider,
            CommercialService.CategoryHotel,
            name,
            500000m,
            CommercialService.PriceUnitPerNight,
            CommercialService.AvailabilityAvailable,
            "VND",
            true,
            null,
            null,
            null,
            Now,
            poiId: poiId);
}