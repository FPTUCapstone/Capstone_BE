using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class TourMarketPriceReferenceConfiguration : IEntityTypeConfiguration<TourMarketPriceReference>
{
    public void Configure(EntityTypeBuilder<TourMarketPriceReference> builder)
    {
        builder.ToTable(
            "TourMarketPriceReferences",
            "commerce",
            table =>
            {
                table.HasCheckConstraint("CK_TourMarketPriceReferences_PriceVnd", "price_vnd > 0");
                table.HasCheckConstraint(
                    "CK_TourMarketPriceReferences_DurationDays",
                    "duration_days BETWEEN 1 AND 60");
                table.HasCheckConstraint(
                    "CK_TourMarketPriceReferences_SourceName",
                    "LEN(LTRIM(RTRIM(source_name))) > 0");
                table.HasCheckConstraint(
                    "CK_TourMarketPriceReferences_ExternalTourTitle",
                    "LEN(LTRIM(RTRIM(external_tour_title))) > 0");
                table.HasCheckConstraint(
                    "CK_TourMarketPriceReferences_ExternalUrl",
                    "external_url LIKE N'https://%' OR external_url LIKE N'http://%'");
            });

        builder.HasKey(reference => reference.Id);
        builder.Property(reference => reference.Id)
            .HasColumnName("reference_id")
            .ValueGeneratedOnAdd();
        builder.Property(reference => reference.TourId)
            .HasColumnName("tour_id")
            .IsRequired();
        builder.Property(reference => reference.SourceName)
            .HasColumnName("source_name")
            .HasMaxLength(TourMarketPriceReference.SourceNameMaxLength)
            .IsRequired();
        builder.Property(reference => reference.ExternalTourTitle)
            .HasColumnName("external_tour_title")
            .HasMaxLength(TourMarketPriceReference.ExternalTourTitleMaxLength)
            .IsRequired();
        builder.Property(reference => reference.ExternalUrl)
            .HasColumnName("external_url")
            .HasMaxLength(TourMarketPriceReference.ExternalUrlMaxLength)
            .IsRequired();
        builder.Property(reference => reference.PriceVnd)
            .HasColumnName("price_vnd")
            .HasPrecision(12, 2)
            .IsRequired();
        builder.Property(reference => reference.DurationDays)
            .HasColumnName("duration_days")
            .HasDefaultValue(1)
            .IsRequired();
        builder.Property(reference => reference.InclusionsSummary)
            .HasColumnName("inclusions_summary")
            .HasMaxLength(TourMarketPriceReference.InclusionsSummaryMaxLength);
        builder.Property(reference => reference.Notes)
            .HasColumnName("notes")
            .HasMaxLength(TourMarketPriceReference.NotesMaxLength);
        builder.Property(reference => reference.ObservedAtUtc)
            .HasColumnName("observed_at_utc")
            .AsUtcDateTime2()
            .IsRequired();
        builder.Property(reference => reference.IsActive)
            .HasColumnName("is_active")
            .HasDefaultValue(true)
            .IsRequired();
        builder.Property(reference => reference.CreatedByUserId)
            .HasColumnName("created_by");
        builder.Property(reference => reference.UpdatedByUserId)
            .HasColumnName("updated_by");
        builder.Property(reference => reference.CreatedAtUtc)
            .HasColumnName("created_at")
            .HasDefaultValueSql("SYSUTCDATETIME()")
            .AsUtcDateTime2()
            .IsRequired();
        builder.Property(reference => reference.UpdatedAtUtc)
            .HasColumnName("updated_at")
            .HasDefaultValueSql("SYSUTCDATETIME()")
            .AsUtcDateTime2()
            .IsRequired();

        builder.HasOne(reference => reference.Tour)
            .WithMany(tour => tour.MarketPriceReferences)
            .HasForeignKey(reference => reference.TourId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(reference => new
        {
            reference.TourId,
            reference.IsActive,
            reference.PriceVnd,
            reference.Id,
        })
            .HasDatabaseName("IX_TourMarketPriceReferences_Tour_Active");
    }
}