using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps commerce.Bookings from database/tripmate_schema_v7.sql. The table has no subtotal
/// column; callers derive it from TotalAmount + DiscountAmount via Booking.SubtotalAmount.
/// </summary>
public sealed class BookingConfiguration : IEntityTypeConfiguration<Booking>
{
    public void Configure(EntityTypeBuilder<Booking> builder)
    {
        builder.ToTable("Bookings", "commerce");

        builder.HasKey(booking => booking.Id);
        builder.Property(booking => booking.Id)
            .HasColumnName("booking_id")
            .ValueGeneratedOnAdd();
        builder.Property(booking => booking.BookingCode)
            .HasColumnName("booking_code")
            .HasMaxLength(Booking.BookingCodeMaxLength)
            .IsRequired();
        builder.Property(booking => booking.TravelerUserId)
            .HasColumnName("traveler_user_id")
            .IsRequired();
        builder.Property(booking => booking.TourScheduleId)
            .HasColumnName("tour_schedule_id")
            .IsRequired();
        builder.Property(booking => booking.VoucherId)
            .HasColumnName("voucher_id");
        builder.Property(booking => booking.Quantity)
            .HasColumnName("quantity")
            .IsRequired();
        builder.Property(booking => booking.UnitPrice)
            .HasColumnName("unit_price")
            .HasPrecision(12, 2)
            .IsRequired();
        builder.Property(booking => booking.DiscountAmount)
            .HasColumnName("discount_amount")
            .HasPrecision(12, 2)
            .HasDefaultValue(0)
            .IsRequired();
        builder.Property(booking => booking.TotalAmount)
            .HasColumnName("total_amount")
            .HasPrecision(12, 2)
            .IsRequired();
        builder.Property(booking => booking.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(14)
            .IsUnicode(false)
            .HasDefaultValueSql("'PendingPayment'")
            .IsRequired();
        builder.Property(booking => booking.PaymentStatus)
            .HasColumnName("payment_status")
            .HasConversion<string>()
            .HasMaxLength(nameof(TripMate.Domain.Enums.PaymentStatus.PartiallyRefunded).Length)
            .IsUnicode(false)
            .HasDefaultValueSql("'Unpaid'")
            .IsRequired();
        builder.Property(booking => booking.BookedAtUtc)
            .HasColumnName("booked_at")
            .AsUtcDateTime2()
            .HasDefaultValueSql("SYSUTCDATETIME()")
            .IsRequired();
        builder.Property(booking => booking.PaymentExpiresAtUtc)
            .HasColumnName("payment_expires_at")
            .AsUtcDateTime2();
        builder.Property(booking => booking.CancelledAtUtc)
            .HasColumnName("cancelled_at")
            .AsUtcDateTime2();
        builder.Property(booking => booking.CancelReason)
            .HasColumnName("cancel_reason")
            .HasMaxLength(Booking.CancelReasonMaxLength);
        builder.Property(booking => booking.CancellationPolicySnapshot)
            .HasColumnName("cancellation_policy_snapshot")
            .HasMaxLength(Booking.PolicySnapshotMaxLength)
            .HasDefaultValue(Booking.DefaultCancellationPolicySnapshot)
            .IsRequired();
        builder.Property(booking => booking.EmergencyNoticeAcknowledgedAtUtc)
            .HasColumnName("emergency_notice_acknowledged_at")
            .AsUtcDateTime2();
        builder.Property(booking => booking.PaymentFlow)
            .HasColumnName("payment_flow")
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsUnicode(false)
            .HasDefaultValue(PaymentFlow.PlatformCollectedLegacy)
            .IsRequired();
        builder.Property(booking => booking.PaymentPlan)
            .HasColumnName("payment_plan")
            .HasConversion<string>()
            .HasMaxLength(10)
            .IsUnicode(false)
            .HasDefaultValue(BookingPaymentPlan.Full)
            .IsRequired();
        builder.Property(booking => booking.DepositPercentSnapshot)
            .HasColumnName("deposit_percent_snapshot")
            .HasPrecision(5, 2);
        builder.Property(booking => booking.DepositAmount)
            .HasColumnName("deposit_amount")
            .HasPrecision(12, 2);
        builder.Property(booking => booking.BalanceAmount)
            .HasColumnName("balance_amount")
            .HasPrecision(12, 2)
            .HasDefaultValue(0)
            .IsRequired();
        builder.Property(booking => booking.PaidAmount)
            .HasColumnName("paid_amount")
            .HasPrecision(12, 2)
            .HasDefaultValue(0)
            .IsRequired();
        builder.Property(booking => booking.BalanceDueAtUtc)
            .HasColumnName("balance_due_at")
            .AsUtcDateTime2();
        builder.Property(booking => booking.BalanceReminderStage)
            .HasColumnName("balance_reminder_stage")
            .HasDefaultValue((byte)0)
            .IsRequired();

        builder.Ignore(booking => booking.SubtotalAmount);
        builder.Ignore(booking => booking.RemainingBalanceAmount);

        builder.HasOne<User>().WithMany().HasForeignKey(booking => booking.TravelerUserId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(booking => booking.TourSchedule).WithMany()
            .HasForeignKey(booking => booking.TourScheduleId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Voucher>().WithMany().HasForeignKey(booking => booking.VoucherId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasMany(booking => booking.Participants)
            .WithOne(participant => participant.Booking)
            .HasForeignKey(participant => participant.BookingId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(booking => booking.Tickets)
            .WithOne(ticket => ticket.Booking)
            .HasForeignKey(ticket => ticket.BookingId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(booking => booking.BookingCode).IsUnique().HasDatabaseName("UX_Bookings_BookingCode");
        builder.HasIndex(booking => new { booking.TravelerUserId, booking.Status })
            .HasDatabaseName("IX_Bookings_Traveler");
        builder.HasIndex(booking => new { booking.TourScheduleId, booking.Status })
            .HasDatabaseName("IX_Bookings_TourSchedule");
        builder.HasIndex(booking => new { booking.Status, booking.BalanceDueAtUtc })
            .HasFilter("[status] = 'DepositPaid'")
            .HasDatabaseName("IX_Bookings_BalanceDueScan");
    }
}