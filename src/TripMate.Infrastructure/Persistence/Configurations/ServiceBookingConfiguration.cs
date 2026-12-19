using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class ServiceBookingConfiguration : IEntityTypeConfiguration<ServiceBooking>
{
    public void Configure(EntityTypeBuilder<ServiceBooking> builder)
    {
        // SQL Server rejects non-INTO OUTPUT for inserts on tables with an enabled trigger.
        builder.Property(b => b.FulfilmentJson).HasColumnName("fulfilment_json");
        builder.Property(b => b.NeedsReview).HasColumnName("needs_review");
        builder.ToTable("ServiceBookings", "commercial", table => table.UseSqlOutputClause(false));
        builder.HasKey(booking => booking.Id);
        builder.Property(booking => booking.Id).HasColumnName("service_booking_id").ValueGeneratedOnAdd();
        builder.Property(booking => booking.TravelerUserId).HasColumnName("traveler_user_id").IsRequired();
        builder.Property(booking => booking.ServiceId).HasColumnName("service_id").IsRequired();
        builder.Property(booking => booking.StartAtUtc).HasColumnName("start_datetime").AsUtcDateTime2().IsRequired();
        builder.Property(booking => booking.EndAtUtc).HasColumnName("end_datetime").AsUtcDateTime2();
        builder.Property(booking => booking.Quantity).HasColumnName("quantity").IsRequired();
        builder.Property(booking => booking.TotalPrice).HasColumnName("total_price").HasPrecision(12, 2).IsRequired();
        builder.Property(booking => booking.CommissionAmount).HasColumnName("commission_amount").HasPrecision(12, 2);
        builder.Property(booking => booking.Status).HasColumnName("status").HasMaxLength(24).IsUnicode(false).IsRequired();
        builder.Property(booking => booking.CreatedAtUtc).HasColumnName("created_at").AsUtcDateTime2().IsRequired();
        builder.Property(booking => booking.RequestSubmittedAtUtc).HasColumnName("request_submitted_at").AsUtcDateTime2();
        builder.Property(booking => booking.ActualAmount).HasColumnName("actual_amount").HasPrecision(12, 2);
        builder.Property(booking => booking.RejectionReason).HasColumnName("rejection_reason").HasMaxLength(ServiceBooking.RejectionReasonMaxLength);
        builder.Property(booking => booking.RespondedByUserId).HasColumnName("responded_by_user_id");
        builder.Property(booking => booking.RespondedAtUtc).HasColumnName("responded_at").AsUtcDateTime2();
        builder.Property(booking => booking.OutcomeByUserId).HasColumnName("outcome_by_user_id");
        builder.Property(booking => booking.OutcomeAtUtc).HasColumnName("outcome_at").AsUtcDateTime2();
        builder.Property(booking => booking.IsAutoCompleted).HasColumnName("is_auto_completed").HasDefaultValue(false);
        builder.Property(booking => booking.RowVersion).HasColumnName("row_version").IsRowVersion();
        builder.Property(booking => booking.ItineraryId).HasColumnName("itinerary_id");
        builder.Property(booking => booking.ServiceOption).HasColumnName("service_option").HasMaxLength(ServiceBooking.ServiceOptionMaxLength);
        builder.Property(booking => booking.SpecialRequest).HasColumnName("special_request").HasMaxLength(ServiceBooking.SpecialRequestMaxLength);
        builder.Property(booking => booking.SubmitKey).HasColumnName("submit_key");
        builder.Property(booking => booking.SubmitHash).HasColumnName("submit_hash").HasMaxLength(64).IsFixedLength().IsUnicode(false);
        builder.Property(booking => booking.ContactName).HasColumnName("contact_name").HasMaxLength(150);
        builder.Property(booking => booking.ContactPhone).HasColumnName("contact_phone").HasMaxLength(20);
        builder.Property(booking => booking.ContactEmail).HasColumnName("contact_email").HasMaxLength(256);
        builder.HasIndex(booking => new { booking.TravelerUserId, booking.SubmitKey })
            .IsUnique().HasFilter("[submit_key] IS NOT NULL").HasDatabaseName("UX_ServiceBookings_TravelerSubmitKey");
        builder.Property(booking => booking.CommissionStatementId).HasColumnName("commission_statement_id");
        // TM-231 (migration 20261208_tm231_unified_service_booking.sql).
        builder.Property(booking => booking.PaymentPolicy).HasColumnName("payment_policy").HasMaxLength(20).IsRequired();
        builder.Property(booking => booking.DepositPercent).HasColumnName("deposit_percent").HasColumnType("tinyint").HasConversion<byte?>();
        builder.Property(booking => booking.AmountDueOnline).HasColumnName("amount_due_online").HasPrecision(12, 2).IsRequired();
        builder.Property(booking => booking.AmountPaid).HasColumnName("amount_paid").HasPrecision(12, 2).IsRequired();
        builder.Property(booking => booking.PaymentStatus).HasColumnName("payment_status").HasMaxLength(20).IsRequired();
        builder.Property(booking => booking.PaymentDeadlineUtc).HasColumnName("payment_deadline").AsUtcDateTime2();
        builder.Property(booking => booking.PaidAtUtc).HasColumnName("paid_at").AsUtcDateTime2();
        builder.Property(booking => booking.CancelledBy).HasColumnName("cancelled_by").HasMaxLength(20);
        builder.Property(booking => booking.CancellationReason).HasColumnName("cancellation_reason").HasMaxLength(1000);
        builder.Property(booking => booking.CancelledAtUtc).HasColumnName("cancelled_at").AsUtcDateTime2();
        builder.Property(b => b.RefundSettled).HasColumnName("refund_settled").HasPrecision(12, 2);
        builder.Property(b => b.RefundReported).HasColumnName("refund_reported").HasPrecision(12, 2);
        builder.Property(b => b.RefundReportedAt).HasColumnName("refund_reported_at").AsUtcDateTime2();
        builder.Property(b => b.RefundDisputedAt).HasColumnName("refund_disputed_at").AsUtcDateTime2();
        builder.Property(booking => booking.RefundStatus).HasColumnName("refund_status").HasMaxLength(20).IsRequired();
        builder.Property(booking => booking.RefundAmount).HasColumnName("refund_amount").HasPrecision(12, 2).IsRequired();
        builder.Property(booking => booking.RefundReference).HasColumnName("refund_reference").HasMaxLength(100);
        builder.Property(booking => booking.RefundedAtUtc).HasColumnName("refunded_at").AsUtcDateTime2();
        builder.Property(booking => booking.OfferId).HasColumnName("offer_id");
        builder.Ignore(booking => booking.SuggestedStartAtUtc);
        builder.Ignore(booking => booking.NetPrepaid);
        builder.Ignore(booking => booking.SuggestionValidUntilUtc);
        builder.Ignore(booking => booking.RequiresOnlinePayment);
        builder.Ignore(booking => booking.RequestedDate);
        builder.Ignore(booking => booking.ResponseDeadlineUtc);
        builder.Ignore(booking => booking.OutcomeAvailableAtUtc);
        builder.Ignore(booking => booking.AutoCompleteAtUtc);
        builder.Ignore(booking => booking.RequestedEndDate);
        builder.Ignore(booking => booking.NoShowAvailableAtUtc);
        builder.HasOne<User>().WithMany().HasForeignKey(booking => booking.RespondedByUserId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<User>().WithMany().HasForeignKey(booking => booking.OutcomeByUserId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Itinerary>().WithMany().HasForeignKey(booking => booking.ItineraryId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(booking => booking.Service).WithMany().HasForeignKey(booking => booking.ServiceId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(booking => booking.CommissionStatement).WithMany(stmt => stmt.Bookings).HasForeignKey(booking => booking.CommissionStatementId).OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(booking => new { booking.ServiceId, booking.Status }).HasDatabaseName("IX_ServiceBookings_Service");
        builder.HasIndex(booking => booking.CommissionStatementId).HasDatabaseName("IX_ServiceBookings_CommissionStatementId");
    }
}