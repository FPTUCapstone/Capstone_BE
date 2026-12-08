using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

/// <summary>TM-231: maps migration 20261208_tm231_unified_service_booking.sql (commercial.ServicePaymentAttempts).</summary>
public sealed class ServicePaymentAttemptConfiguration : IEntityTypeConfiguration<ServicePaymentAttempt>
{
    public void Configure(EntityTypeBuilder<ServicePaymentAttempt> b)
    {
        b.ToTable("ServicePaymentAttempts", "commercial");
        b.HasKey(p => p.Id);
        b.Property(p => p.Id).HasColumnName("attempt_id").ValueGeneratedOnAdd();
        b.Property(p => p.ServiceBookingId).HasColumnName("service_booking_id");
        b.Property(p => p.OrderCode).HasColumnName("order_code");
        b.Property(p => p.Gateway).HasColumnName("gateway").HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        b.Property(p => p.AmountVnd).HasColumnName("amount_vnd");
        b.Property(p => p.Status).HasColumnName("status").HasMaxLength(20).IsUnicode(false);
        b.Property(p => p.PaymentLinkId).HasColumnName("payment_link_id")
            .HasMaxLength(ServicePaymentAttempt.PaymentLinkIdMaxLength).IsUnicode(false);
        b.Property(p => p.CheckoutUrl).HasColumnName("checkout_url")
            .HasMaxLength(ServicePaymentAttempt.CheckoutUrlMaxLength).IsUnicode(false);
        b.Property(p => p.GatewayReference).HasColumnName("gateway_reference")
            .HasMaxLength(ServicePaymentAttempt.GatewayReferenceMaxLength).IsUnicode(false);
        b.Property(p => p.ChannelId).HasColumnName("channel_id");
        b.Property(p => p.ChannelVersion).HasColumnName("channel_version");
        b.Property(p => p.ChecksumKeyRef).HasColumnName("checksum_key_ref")
            .HasMaxLength(ServicePaymentAttempt.ChecksumKeyRefMaxLength);
        b.Property(p => p.CreatedAtUtc).HasColumnName("created_at").AsUtcDateTime2();
        b.Property(p => p.UpdatedAtUtc).HasColumnName("updated_at").AsUtcDateTime2();
        b.Property(p => p.ExpiresAtUtc).HasColumnName("expires_at").AsUtcDateTime2();
        b.Property(p => p.RowVersion).HasColumnName("row_version").IsRowVersion();
        b.HasOne<ServiceBooking>().WithMany().HasForeignKey(p => p.ServiceBookingId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<OperatorPaymentChannel>().WithMany().HasForeignKey(p => p.ChannelId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(p => p.OrderCode).IsUnique().HasDatabaseName("UX_ServicePaymentAttempts_Order");
        b.HasIndex(p => p.ServiceBookingId).IsUnique().HasFilter("[status] IN ('Creating','Pending')")
            .HasDatabaseName("UX_ServicePaymentAttempts_ActivePerBooking");
        b.HasIndex(p => new { p.Gateway, p.GatewayReference }).IsUnique().HasFilter("[gateway_reference] IS NOT NULL")
            .HasDatabaseName("UX_ServicePaymentAttempts_Reference");
    }
}