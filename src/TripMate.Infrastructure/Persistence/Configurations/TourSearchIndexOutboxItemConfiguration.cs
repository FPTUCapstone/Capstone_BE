using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class TourSearchIndexOutboxItemConfiguration
    : IEntityTypeConfiguration<TourSearchIndexOutboxItem>
{
    public void Configure(EntityTypeBuilder<TourSearchIndexOutboxItem> builder)
    {
        builder.ToTable(
            "TourSearchIndexOutbox",
            "commerce",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_TourSearchIndexOutbox_Status",
                    "sync_status IN ('Pending','InProgress','Completed','Exhausted')");
                table.HasCheckConstraint(
                    "CK_TourSearchIndexOutbox_Attempts",
                    "max_attempts BETWEEN 1 AND 100 AND attempt_count BETWEEN 0 AND max_attempts");
                table.HasCheckConstraint(
                    "CK_TourSearchIndexOutbox_State",
                    "(sync_status = 'Pending' AND lease_token IS NULL " +
                    "AND lease_expires_at IS NULL AND completed_at IS NULL) OR " +
                    "(sync_status = 'InProgress' AND lease_token IS NOT NULL " +
                    "AND lease_expires_at IS NOT NULL AND completed_at IS NULL " +
                    "AND attempt_count BETWEEN 1 AND max_attempts) OR " +
                    "(sync_status = 'Completed' AND lease_token IS NULL " +
                    "AND lease_expires_at IS NULL AND completed_at IS NOT NULL) OR " +
                    "(sync_status = 'Exhausted' AND lease_token IS NULL " +
                    "AND lease_expires_at IS NULL AND completed_at IS NOT NULL " +
                    "AND attempt_count BETWEEN 1 AND max_attempts)");
            });

        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id)
            .HasColumnName("index_outbox_id")
            .ValueGeneratedOnAdd();
        builder.Property(item => item.TourId)
            .HasColumnName("tour_id")
            .IsRequired();
        builder.Property(item => item.Status)
            .HasColumnName("sync_status")
            .HasConversion<string>()
            .HasMaxLength(TourSearchIndexOutboxItem.StatusMaxLength)
            .IsUnicode(false)
            .HasDefaultValueSql("'Pending'")
            .IsRequired();
        builder.Property(item => item.NotBeforeAtUtc)
            .HasColumnName("not_before_at")
            .AsUtcDateTime2()
            .IsRequired();
        builder.Property(item => item.AttemptCount)
            .HasColumnName("attempt_count")
            .HasDefaultValue(0)
            .IsRequired();
        builder.Property(item => item.MaxAttempts)
            .HasColumnName("max_attempts")
            .HasDefaultValue(TourSearchIndexOutboxItem.DefaultMaxAttempts)
            .IsRequired();
        builder.Property(item => item.LeaseToken)
            .HasColumnName("lease_token");
        builder.Property(item => item.LeaseExpiresAtUtc)
            .HasColumnName("lease_expires_at")
            .AsUtcDateTime2();
        builder.Property(item => item.LastErrorCode)
            .HasColumnName("last_error_code")
            .HasMaxLength(TourSearchIndexOutboxItem.LastErrorCodeMaxLength);
        builder.Property(item => item.CreatedAtUtc)
            .HasColumnName("created_at")
            .HasDefaultValueSql("SYSUTCDATETIME()")
            .AsUtcDateTime2()
            .IsRequired();
        builder.Property(item => item.UpdatedAtUtc)
            .HasColumnName("updated_at")
            .HasDefaultValueSql("SYSUTCDATETIME()")
            .AsUtcDateTime2()
            .IsRequired();
        builder.Property(item => item.CompletedAtUtc)
            .HasColumnName("completed_at")
            .AsUtcDateTime2();

        builder.HasIndex(item => new
        {
            item.Status,
            item.NotBeforeAtUtc,
            item.LeaseExpiresAtUtc,
            item.Id,
        })
            .HasDatabaseName("IX_TourSearchIndexOutbox_Due");

        builder.HasIndex(item => new { item.TourId, item.Status })
            .HasDatabaseName("IX_TourSearchIndexOutbox_Tour");
    }
}