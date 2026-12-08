using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class BookingContractAcceptanceConfiguration : IEntityTypeConfiguration<BookingContractAcceptance>
{
    public void Configure(EntityTypeBuilder<BookingContractAcceptance> builder)
    {
        builder.ToTable("BookingContractAcceptances", "commerce");
        builder.HasKey(item => item.BookingId);
        builder.Property(item => item.BookingId).HasColumnName("booking_id").ValueGeneratedNever();
        builder.Property(item => item.ContractVersionId).HasColumnName("contract_version_id");
        builder.Property(item => item.AcceptedBy).HasColumnName("accepted_by");
        builder.Property(item => item.AcceptedAt).HasColumnName("accepted_at").AsUtcDateTime2();
        builder.Property(item => item.AcceptedBookingDetails).HasColumnName("accepted_booking_details");
        builder.HasOne(item => item.Booking).WithOne().HasForeignKey<BookingContractAcceptance>(item => item.BookingId);
    }
}