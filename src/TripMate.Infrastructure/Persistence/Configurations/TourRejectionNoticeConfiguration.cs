using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class TourRejectionNoticeConfiguration : IEntityTypeConfiguration<TourRejectionNotice>
{
    public void Configure(EntityTypeBuilder<TourRejectionNotice> builder)
    {
        builder.ToTable("TourRejectionNoticeOutbox", "commerce");
        builder.HasKey(notice => notice.Id);
        builder.Property(notice => notice.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(notice => notice.TourId).HasColumnName("tour_id");
        builder.Property(notice => notice.OperatorUserId).HasColumnName("operator_user_id");
        builder.Property(notice => notice.TourTitle).HasColumnName("tour_title").HasMaxLength(Tour.TitleMaxLength);
        builder.Property(notice => notice.RejectionReason)
            .HasColumnName("rejection_reason")
            .HasMaxLength(Tour.RejectionReasonMaxLength);
        builder.Property(notice => notice.RejectedAtUtc).HasColumnName("rejected_at_utc").AsUtcDateTime2();
        builder.Property(notice => notice.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc").AsUtcDateTime2();
        builder.HasIndex(notice => new { notice.NextAttemptAtUtc, notice.Id })
            .HasDatabaseName("IX_TourRejectionNoticeOutbox_Due");
    }
}