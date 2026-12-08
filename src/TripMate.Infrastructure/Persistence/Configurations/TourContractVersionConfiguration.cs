using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class TourContractVersionConfiguration : IEntityTypeConfiguration<TourContractVersion>
{
    public void Configure(EntityTypeBuilder<TourContractVersion> builder)
    {
        builder.ToTable("TourContractVersions", "commerce");
        builder.HasKey(version => version.Id);
        builder.Property(version => version.Id).HasColumnName("contract_version_id").ValueGeneratedOnAdd();
        builder.Property(version => version.TourId).HasColumnName("tour_id");
        builder.Property(version => version.OperatorUserId).HasColumnName("tour_operator_user_id");
        builder.Property(version => version.UploadedBy).HasColumnName("uploaded_by");
        builder.Property(version => version.FileName).HasColumnName("file_name").HasMaxLength(255);
        builder.Property(version => version.StorageKey).HasColumnName("storage_key").HasMaxLength(400);
        builder.Property(version => version.Sha256).HasColumnName("sha256").HasColumnType("char(64)");
        builder.Property(version => version.UploadedAt).HasColumnName("uploaded_at").AsUtcDateTime2();
    }
}