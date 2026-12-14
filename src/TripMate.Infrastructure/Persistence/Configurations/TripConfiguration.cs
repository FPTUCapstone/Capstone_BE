using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class TripConfiguration : IEntityTypeConfiguration<Trip>
{
    public void Configure(EntityTypeBuilder<Trip> builder)
    {
        builder.ToTable("Trips", "planning");
        builder.HasKey(trip => trip.Id);
        builder.Property(trip => trip.Id).HasColumnName("trip_id").ValueGeneratedOnAdd();
        builder.Property(trip => trip.TravelerUserId).HasColumnName("traveler_user_id").IsRequired();
        builder.Property(trip => trip.Title).HasColumnName("title").HasMaxLength(Trip.TitleMaxLength);
        builder.Property(trip => trip.StartDate).HasColumnName("start_date").IsRequired();
        builder.Property(trip => trip.DayCount).HasColumnName("day_count").IsRequired();
        builder.Property(trip => trip.TimeZoneId)
            .HasColumnName("time_zone_id")
            .HasMaxLength(SchedulingRequest.TimeZoneIdMaxLength)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(trip => trip.LodgingPoiId).HasColumnName("lodging_poi_id");
        builder.Property(trip => trip.BudgetVnd).HasColumnName("budget").HasPrecision(12, 2);
        builder.Property(trip => trip.MandatoryPoiIdsJson)
            .HasColumnName("mandatory_poi_ids_json")
            .HasMaxLength(500)
            .IsRequired();
        builder.Property(trip => trip.IdempotencyKey).HasColumnName("idempotency_key").IsRequired();
        builder.Property(trip => trip.RequestHash)
            .HasColumnName("request_hash")
            .HasMaxLength(SchedulingRequest.RequestHashLength)
            .IsFixedLength()
            .IsUnicode(false)
            .IsRequired();
        builder.Property(trip => trip.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(12)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(trip => trip.GenerationOwnerId).HasColumnName("generation_owner_id");
        builder.Property(trip => trip.GenerationLeaseExpiresAtUtc)
            .HasColumnName("generation_lease_expires_at")
            .AsUtcDateTime2();
        builder.Property(trip => trip.GenerationAttempt).HasColumnName("generation_attempt").IsRequired();
        builder.Property(trip => trip.FailureCode)
            .HasColumnName("failure_code")
            .HasMaxLength(100)
            .IsUnicode(false);
        builder.Property(trip => trip.FailureMessage)
            .HasColumnName("failure_message")
            .HasMaxLength(Trip.FailureMessageMaxLength);
        builder.Property(trip => trip.CreatedAtUtc).HasColumnName("created_at").AsUtcDateTime2().IsRequired();
        builder.Property(trip => trip.CompletedAtUtc).HasColumnName("completed_at").AsUtcDateTime2();

        builder.HasIndex(trip => new { trip.TravelerUserId, trip.IdempotencyKey })
            .HasDatabaseName("UQ_Trips_Traveler_Key")
            .IsUnique();
    }
}