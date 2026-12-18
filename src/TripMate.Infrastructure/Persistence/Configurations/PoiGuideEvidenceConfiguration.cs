using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class PoiGuideEvidenceConfiguration : IEntityTypeConfiguration<PoiGuideEvidence>
{
    public void Configure(EntityTypeBuilder<PoiGuideEvidence> builder)
    {
        builder.ToTable("PoiGuideEvidence", "catalog");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("evidence_id");
        builder.Property(e => e.RevisionId).HasColumnName("revision_id");
        builder.Property(e => e.FieldPath).HasColumnName("field_path").HasMaxLength(200);
        builder.Property(e => e.Url).HasColumnName("source_url").HasMaxLength(2048);
        builder.Property(e => e.Publisher).HasColumnName("publisher").HasMaxLength(300);
        builder.Property(e => e.CheckedAtUtc).HasColumnName("checked_at").AsUtcDateTime2();
        builder.Property(e => e.ValidUntil).HasColumnName("valid_until").AsUtcDateTime2();
        builder.Property(e => e.Decision).HasColumnName("decision").IsUnicode(false).HasMaxLength(12);
        builder.Property(e => e.PhotoId).HasColumnName("photo_id");
        builder.Property(e => e.Rights).HasColumnName("rights").HasMaxLength(500);
        builder.Property(e => e.Credit).HasColumnName("credit").HasMaxLength(500);
        builder.HasOne(e => e.Revision).WithMany(r => r.Evidence).HasForeignKey(e => e.RevisionId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(e => new { e.RevisionId, e.FieldPath }).HasDatabaseName("IX_PoiGuideEvidence_Field");
        builder.HasIndex(e => e.ValidUntil).HasDatabaseName("IX_PoiGuideEvidence_Expiry");
    }
}