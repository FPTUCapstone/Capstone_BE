using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;

namespace TripMate.Infrastructure.Persistence.Configurations;

public class PoiOpeningBreakConfiguration : IEntityTypeConfiguration<PoiOpeningBreak>
{
    public void Configure(EntityTypeBuilder<PoiOpeningBreak> builder)
    {
        builder.ToTable("POIOpeningBreaks", "catalog");

        builder.HasKey(pause => new { pause.PointOfInterestId, pause.DayOfWeek });
        builder.Property(pause => pause.PointOfInterestId).HasColumnName("poi_id");
        builder.Property(pause => pause.DayOfWeek).HasColumnName("day_of_week");
        builder.Property(pause => pause.BreakStart).HasColumnName("break_start").HasColumnType("time");
        builder.Property(pause => pause.BreakEnd).HasColumnName("break_end").HasColumnType("time");

        builder.HasOne(pause => pause.PointOfInterest)
            .WithMany(poi => poi.OpeningBreaks)
            .HasForeignKey(pause => pause.PointOfInterestId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}