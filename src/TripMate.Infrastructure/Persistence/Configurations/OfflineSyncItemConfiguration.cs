using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class OfflineSyncItemConfiguration : IEntityTypeConfiguration<OfflineSyncItem>
{
    public const string ClientRecordIndexName = "UX_OfflineSyncItems_Traveler_ClientRecord";

    public void Configure(EntityTypeBuilder<OfflineSyncItem> builder)
    {
        builder.ToTable("OfflineSyncItems", "trip");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("item_id").ValueGeneratedOnAdd();
        builder.Property(item => item.BatchId).HasColumnName("batch_id").IsRequired();
        builder.Property(item => item.TravelerUserId).HasColumnName("traveler_user_id");
        builder.Property(item => item.ClientRecordId).HasColumnName("client_record_id").HasMaxLength(OfflineSyncItem.ClientRecordIdMaxLength);
        builder.Property(item => item.DataType).HasColumnName("data_type").HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(item => item.RecordType).HasColumnName("record_type").HasMaxLength(OfflineSyncItem.RecordTypeMaxLength).IsUnicode(false);
        builder.Property(item => item.Payload).HasColumnName("payload").IsRequired();
        builder.Property(item => item.ClientTimestampUtc).HasColumnName("client_timestamp").AsUtcDateTime2();
        builder.Property(item => item.SyncStatus).HasColumnName("sync_status").HasMaxLength(10).IsUnicode(false).IsRequired();
        builder.Property(item => item.Outcome).HasColumnName("outcome").HasMaxLength(10).IsUnicode(false);
        builder.Property(item => item.ErrorMessage).HasColumnName("error_message").HasMaxLength(1000);
        builder.Property(item => item.LocalVersion).HasColumnName("local_version");
        builder.Property(item => item.ConflictField).HasColumnName("conflict_field").HasMaxLength(OfflineSyncItem.RecordTypeMaxLength).IsUnicode(false);
        builder.Property(item => item.LocalValue).HasColumnName("local_value").HasMaxLength(OfflineSyncItem.ConflictValueMaxLength);
        builder.Property(item => item.ServerValue).HasColumnName("server_value").HasMaxLength(OfflineSyncItem.ConflictValueMaxLength);
        builder.Property(item => item.AppliedValue).HasColumnName("applied_value").HasMaxLength(OfflineSyncItem.ConflictValueMaxLength);
        builder.Property(item => item.ResolvedAtUtc).HasColumnName("resolved_at").AsUtcDateTime2();
        builder.Property(item => item.AcknowledgedAtUtc).HasColumnName("acknowledged_at").AsUtcDateTime2();
        builder.Property(item => item.SyncedAtUtc).HasColumnName("synced_at").AsUtcDateTime2();
        builder.Ignore(item => item.IsConflict);
        builder.HasOne<User>().WithMany().HasForeignKey(item => item.TravelerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(item => item.Batch)
            .WithMany(batch => batch.Items)
            .HasForeignKey(item => item.BatchId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(item => new { item.TravelerUserId, item.ClientRecordId })
            .IsUnique()
            .HasFilter("[traveler_user_id] IS NOT NULL AND [client_record_id] IS NOT NULL")
            .HasDatabaseName(ClientRecordIndexName);
    }
}