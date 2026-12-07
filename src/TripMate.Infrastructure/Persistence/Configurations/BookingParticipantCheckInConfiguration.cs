using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class BookingParticipantCheckInConfiguration : IEntityTypeConfiguration<BookingParticipantCheckIn>
{
    /// <summary>Created by database/migrations/20261207_add_booking_participant_checkins.sql.</summary>
    public const string OnePerParticipantIndexName = "UX_BookingParticipantCheckIns_OnePerParticipant";

    public void Configure(EntityTypeBuilder<BookingParticipantCheckIn> builder)
    {
        builder.ToTable("BookingParticipantCheckIns", "commerce");
        builder.HasKey(checkIn => checkIn.Id);
        builder.Property(checkIn => checkIn.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(checkIn => checkIn.BookingParticipantId).HasColumnName("booking_participant_id").IsRequired();
        builder.Property(checkIn => checkIn.BookingId).HasColumnName("booking_id").IsRequired();
        builder.Property(checkIn => checkIn.TicketId).HasColumnName("ticket_id").IsRequired();
        builder.Property(checkIn => checkIn.CheckedInByUserId).HasColumnName("checked_in_by_user_id").IsRequired();
        builder.Property(checkIn => checkIn.CheckedInAtUtc).HasColumnName("checked_in_at_utc").AsUtcDateTime2().IsRequired();

        builder.HasOne(checkIn => checkIn.BookingParticipant).WithMany()
            .HasForeignKey(checkIn => checkIn.BookingParticipantId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(checkIn => checkIn.Booking).WithMany()
            .HasForeignKey(checkIn => checkIn.BookingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(checkIn => checkIn.Ticket).WithMany()
            .HasForeignKey(checkIn => checkIn.TicketId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(checkIn => checkIn.CheckedInByUser).WithMany()
            .HasForeignKey(checkIn => checkIn.CheckedInByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(checkIn => checkIn.BookingParticipantId, OnePerParticipantIndexName).IsUnique();
        builder.HasIndex(checkIn => checkIn.BookingId, "IX_BookingParticipantCheckIns_BookingId");
    }
}
