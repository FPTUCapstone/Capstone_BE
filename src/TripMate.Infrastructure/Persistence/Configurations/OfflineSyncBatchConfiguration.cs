using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class OfflineSyncBatchConfiguration : IEntityTypeConfiguration<OfflineSyncBatch>
{
    public const string BatchUuidIndexName = "UQ_OfflineSyncBatches_BatchUuid";

    public void Configure(EntityTypeBuilder<OfflineSyncBatch> builder)
    {
        builder.ToTable("OfflineSyncBatches", "trip");
        builder.HasKey(batch => batch.Id);
        builder.Property(batch => batch.Id).HasColumnName("batch_id").ValueGeneratedOnAdd();
        builder.Property(batch => batch.TravelerUserId).HasColumnName("user_id").IsRequired();
        builder.Property(batch => batch.SessionId).HasColumnName("session_id");
        builder.Property(batch => batch.DeviceId).HasColumnName("device_id").HasMaxLength(OfflineSyncBatch.DeviceIdMaxLength).IsRequired();
        builder.Property(batch => batch.BatchId)
            .HasColumnName("batch_uuid")
            .HasMaxLength(100)
            .HasConversion(new ValueConverter<Guid, string>(
                value => value.ToString("D"),
                value => Guid.Parse(value)))
            .IsRequired();
        builder.Property(batch => batch.TotalItems).HasColumnName("total_items").IsRequired();
        builder.Property(batch => batch.SuccessItems).HasColumnName("success_items").IsRequired();
        builder.Property(batch => batch.FailedItems).HasColumnName("failed_items").IsRequired();
        builder.Property(batch => batch.Status).HasColumnName("status").HasMaxLength(10).IsUnicode(false).IsRequired();
        builder.Property(batch => batch.CreatedAtUtc).HasColumnName("created_at").AsUtcDateTime2().IsRequired();
        builder.Property(batch => batch.SyncedAtUtc).HasColumnName("synced_at").AsUtcDateTime2();
        builder.HasOne<User>().WithMany().HasForeignKey(batch => batch.TravelerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(batch => batch.Session)
            .WithMany()
            .HasForeignKey(batch => batch.SessionId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(batch => batch.BatchId).IsUnique().HasDatabaseName(BatchUuidIndexName);
        builder.Navigation(batch => batch.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}