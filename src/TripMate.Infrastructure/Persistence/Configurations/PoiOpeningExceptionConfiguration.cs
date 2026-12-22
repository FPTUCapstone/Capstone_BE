using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public class PoiOpeningExceptionConfiguration : IEntityTypeConfiguration<PoiOpeningException>
{
    public void Configure(EntityTypeBuilder<PoiOpeningException> builder)
    {
        builder.ToTable("POIOpeningExceptions", "catalog");

        builder.HasKey(exception => new { exception.PointOfInterestId, exception.Date });
        builder.Property(exception => exception.PointOfInterestId).HasColumnName("poi_id");
        builder.Property(exception => exception.Date).HasColumnName("exception_date").HasColumnType("date");
        builder.Property(exception => exception.IsClosed).HasColumnName("is_closed");
        builder.Property(exception => exception.OpenTime).HasColumnName("open_time").HasColumnType("time");
        builder.Property(exception => exception.CloseTime).HasColumnName("close_time").HasColumnType("time");
        builder.Property(exception => exception.Note)
            .HasColumnName("note")
            .HasMaxLength(PoiOpeningException.NoteMaxLength);
        builder.Property(exception => exception.UpdatedById).HasColumnName("updated_by_id");
        builder.Property(exception => exception.UpdatedAtUtc).HasColumnName("updated_at_utc").AsUtcDateTime2();

        builder.HasOne(exception => exception.PointOfInterest)
            .WithMany(poi => poi.OpeningExceptions)
            .HasForeignKey(exception => exception.PointOfInterestId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}