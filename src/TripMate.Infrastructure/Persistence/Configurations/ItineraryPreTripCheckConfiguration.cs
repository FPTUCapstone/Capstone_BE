using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class ItineraryPreTripCheckConfiguration : IEntityTypeConfiguration<ItineraryPreTripCheck>
{
    /// <summary>Created by database/migrations/20261209_tm234_pre_trip_checks.sql.</summary>
    public const string ChainDateIndexName = "UQ_PreTripChecks_Chain_Date";

    public void Configure(EntityTypeBuilder<ItineraryPreTripCheck> builder)
    {
        builder.ToTable("PreTripChecks", "trip");
        builder.HasKey(check => check.Id);
        builder.Property(check => check.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(check => check.TravelerUserId).HasColumnName("traveler_user_id").IsRequired();
        builder.Property(check => check.ChainKey).HasColumnName("chain_key").HasMaxLength(ItineraryPreTripCheck.ChainKeyMaxLength)
            .IsUnicode(false).IsRequired();
        builder.Property(check => check.ItineraryId).HasColumnName("itinerary_id").IsRequired();
        builder.Property(check => check.LocalDate).HasColumnName("local_date").HasColumnType("date").IsRequired();
        builder.Property(check => check.Outcome).HasColumnName("outcome").HasMaxLength(ItineraryPreTripCheck.OutcomeMaxLength)
            .IsUnicode(false).IsRequired();
        builder.Property(check => check.WarningCount).HasColumnName("warning_count").IsRequired();
        builder.Property(check => check.CheckedAtUtc).HasColumnName("checked_at").AsUtcDateTime2().IsRequired();
        builder.Property(check => check.NotificationId).HasColumnName("notification_id");

        builder.HasOne<User>().WithMany()
            .HasForeignKey(check => check.TravelerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Itinerary>().WithMany()
            .HasForeignKey(check => check.ItineraryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(check => check.Notification).WithMany()
            .HasForeignKey(check => check.NotificationId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(check => new { check.ChainKey, check.LocalDate }, ChainDateIndexName).IsUnique();
    }
}