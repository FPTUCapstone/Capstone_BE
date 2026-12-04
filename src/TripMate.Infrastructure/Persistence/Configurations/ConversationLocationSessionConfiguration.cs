using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class ConversationLocationSessionConfiguration : IEntityTypeConfiguration<ConversationLocationSession>
{
    public void Configure(EntityTypeBuilder<ConversationLocationSession> builder)
    {
        builder.ToTable("ConversationLocationSessions", "social");
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).HasColumnName("session_id").ValueGeneratedOnAdd();
        builder.Property(session => session.ConversationKind)
            .HasColumnName("conversation_kind")
            .HasMaxLength(12)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(session => session.ConversationId).HasColumnName("conversation_id");
        builder.Property(session => session.UserId).HasColumnName("user_id");
        builder.Property(session => session.Enabled).HasColumnName("enabled");
        builder.Property(session => session.UpdatedAtUtc).HasColumnName("updated_at").AsUtcDateTime2();
        builder.Property(session => session.Latitude).HasColumnName("latitude").HasPrecision(9, 6);
        builder.Property(session => session.Longitude).HasColumnName("longitude").HasPrecision(9, 6);
        builder.Property(session => session.RecordedAtUtc).HasColumnName("recorded_at").AsUtcDateTime2();
        builder.HasIndex(session => new { session.ConversationKind, session.ConversationId, session.UserId })
            .IsUnique()
            .HasDatabaseName(ConversationLocationSession.ThreadUserIndex);
    }
}
