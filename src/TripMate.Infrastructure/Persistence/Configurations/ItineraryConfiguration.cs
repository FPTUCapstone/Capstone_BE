using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

/**
 * [UC-17] Itinerary EF Core Configuration
 * Maps planning.Itineraries in database/tripmate_schema_v7.sql.
 */
public class ItineraryConfiguration : IEntityTypeConfiguration<Itinerary>
{
    public const string SourceBookingIndexName = "IX_Itineraries_SourceBookingId";

    public void Configure(EntityTypeBuilder<Itinerary> builder)
    {
        builder.ToTable("Itineraries", "planning");

        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).HasColumnName("itinerary_id").ValueGeneratedOnAdd();

        builder.Property(i => i.TravelerUserId).HasColumnName("traveler_user_id").IsRequired();
        builder.Property(i => i.SourceType).HasColumnName("source_type").HasMaxLength(14).IsRequired();
        builder.Property(i => i.Title).HasColumnName("title").HasMaxLength(200);
        builder.Property(i => i.Status).HasColumnName("status").HasMaxLength(10).IsRequired();
        builder.Property(i => i.SchedulingRequestId).HasColumnName("scheduling_request_id");
        builder.Property(i => i.SourceTourId).HasColumnName("source_tour_id");
        builder.Property(i => i.SourceBookingId).HasColumnName("source_booking_id");
        builder.Property(i => i.ValidFromUtc).HasColumnName("valid_from").AsUtcDateTime2();
        builder.Property(i => i.ValidToUtc).HasColumnName("valid_to").AsUtcDateTime2();
        builder.Property(i => i.CreatedAtUtc).HasColumnName("created_at").AsUtcDateTime2().IsRequired();
        builder.Property(i => i.UpdatedAtUtc).HasColumnName("updated_at").AsUtcDateTime2().IsRequired();
        builder.Property(i => i.Version).HasColumnName("version").IsRequired();
        builder.Property(i => i.SolverOutcome)
            .HasColumnName("solver_outcome")
            .HasMaxLength(Itinerary.SolverOutcomeMaxLength)
            .IsUnicode(false);
        builder.Property(i => i.ObjectiveMode)
            .HasColumnName("objective_mode")
            .HasMaxLength(Itinerary.ObjectiveModeMaxLength)
            .IsUnicode(false);
        builder.Property(i => i.SearchCompleted).HasColumnName("search_completed");
        builder.Property(i => i.TimeOfDayRefined).HasColumnName("time_of_day_refined");
        builder.Property(i => i.InitialTravelDurationMinutes).HasColumnName("initial_travel_duration_minutes");
        builder.Property(i => i.InitialTravelDistanceMeters).HasColumnName("initial_travel_distance_meters");
        builder.Property(i => i.ReturnTravelDurationMinutes).HasColumnName("return_travel_duration_minutes");
        builder.Property(i => i.ReturnTravelDistanceMeters).HasColumnName("return_travel_distance_meters");

        builder.HasOne(i => i.TravelerUser)
            .WithMany()
            .HasForeignKey(i => i.TravelerUserId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(i => i.SchedulingRequest)
            .WithMany()
            .HasForeignKey(i => i.SchedulingRequestId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(i => i.SourceTour)
            .WithMany()
            .HasForeignKey(i => i.SourceTourId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(i => i.SourceBooking)
            .WithMany()
            .HasForeignKey(i => i.SourceBookingId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(i => i.SourceBookingId)
            .HasDatabaseName(SourceBookingIndexName)
            .HasFilter("[source_booking_id] IS NOT NULL")
            .IsUnique();

        builder.Navigation(i => i.TravelGroups)
            .UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(i => i.Items)
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}