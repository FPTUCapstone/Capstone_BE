using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class PoiGuideRevisionConfiguration : IEntityTypeConfiguration<PoiGuideRevision>
{
    public void Configure(EntityTypeBuilder<PoiGuideRevision> builder)
    {
        builder.ToTable("PoiGuideRevisions", "catalog");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("revision_id");
        builder.Property(r => r.PoiId).HasColumnName("poi_id");
        builder.Property(r => r.VersionNo).HasColumnName("version_no");
        builder.Property(r => r.SchemaVersion).HasColumnName("schema_version");
        builder.Property(r => r.PayloadJson).HasColumnName("payload_json");
        builder.Property(r => r.Status).HasColumnName("status").IsUnicode(false).HasMaxLength(12);
        builder.Property(r => r.EditorId).HasColumnName("editor_id");
        builder.Property(r => r.ReviewerId).HasColumnName("reviewer_id");
        builder.Property(r => r.CreatedAtUtc).HasColumnName("created_at").AsUtcDateTime2();
        builder.Property(r => r.PublishedAtUtc).HasColumnName("published_at").AsUtcDateTime2();
        builder.Property(r => r.RowVersion).HasColumnName("row_version").IsRowVersion();
        builder.HasOne<PointOfInterest>().WithMany().HasForeignKey(r => r.PoiId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.EditorId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.ReviewerId).OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(r => new { r.PoiId, r.VersionNo }).IsUnique().HasDatabaseName("UX_PoiGuideRevisions_Version");
        builder.HasIndex(r => r.PoiId, "UX_PoiGuideRevisions_Draft").IsUnique()
            .HasFilter("[status] = 'Draft'");
        builder.HasIndex(r => r.PoiId, "UX_PoiGuideRevisions_Published").IsUnique()
            .HasFilter("[status] = 'Published'");
    }
}