using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

/// <summary>TM-231: maps migration 20261208_tm231_unified_service_booking.sql (commercial.ServiceOffers).</summary>
public sealed class ServiceOfferConfiguration : IEntityTypeConfiguration<ServiceOffer>
{
    public void Configure(EntityTypeBuilder<ServiceOffer> b)
    {
        b.ToTable("ServiceOffers", "commercial");
        b.HasKey(o => o.Id);
        b.Property(o => o.Id).HasColumnName("offer_id").ValueGeneratedOnAdd();
        b.Property(o => o.StayInquiryId).HasColumnName("stay_inquiry_id");
        b.Property(o => o.ServiceId).HasColumnName("service_id");
        b.Property(o => o.ProviderUserId).HasColumnName("provider_user_id");
        b.Property(o => o.StartAtUtc).HasColumnName("start_datetime").AsUtcDateTime2();
        b.Property(o => o.EndAtUtc).HasColumnName("end_datetime").AsUtcDateTime2();
        b.Property(o => o.Quantity).HasColumnName("quantity");
        b.Property(o => o.TotalPrice).HasColumnName("total_price").HasPrecision(12, 2);
        b.Property(o => o.Note).HasColumnName("note").HasMaxLength(ServiceOffer.NoteMaxLength);
        b.Property(o => o.Status).HasColumnName("status").HasMaxLength(20).IsUnicode(false);
        b.Property(o => o.ExpiresAtUtc).HasColumnName("expires_at").AsUtcDateTime2();
        b.Property(o => o.ServiceBookingId).HasColumnName("service_booking_id");
        b.Property(o => o.CreatedAtUtc).HasColumnName("created_at").AsUtcDateTime2();
        b.Property(o => o.RowVersion).HasColumnName("row_version").IsRowVersion();
        b.HasOne<StayInquiry>().WithMany().HasForeignKey(o => o.StayInquiryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CommercialService>().WithMany().HasForeignKey(o => o.ServiceId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(o => o.ProviderUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ServiceBooking>().WithMany().HasForeignKey(o => o.ServiceBookingId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(o => o.StayInquiryId).IsUnique().HasFilter("[status] = 'Open'")
            .HasDatabaseName("UX_ServiceOffers_OpenPerInquiry");
    }
}