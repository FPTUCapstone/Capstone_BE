using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence.Common;

namespace TripMate.Infrastructure.Persistence.Configurations;

public sealed class LocationShareConfiguration : IEntityTypeConfiguration<LocationShare>
{
    public void Configure(EntityTypeBuilder<LocationShare> builder)
    {
        builder.ToTable("LocationShares", "social");
        builder.HasKey(share => share.ShareId);
        builder.Property(share => share.ShareId).HasColumnName("share_id").ValueGeneratedNever();
        builder.Property(share => share.ActorId).HasColumnName("actor_id");
        builder.Property(share => share.ClientRequestId).HasColumnName("client_request_id");
        builder.Property(share => share.ConversationKind)
            .HasColumnName("conversation_kind")
            .HasMaxLength(12)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(share => share.ConversationId).HasColumnName("conversation_id");
        builder.Property(share => share.MessageId).HasColumnName("message_id");
        builder.Property(share => share.SenderName)
            .HasColumnName("sender_name")
            .HasMaxLength(LocationShare.SenderNameMaxLength)
            .IsRequired();
        builder.Property(share => share.Latitude).HasColumnName("latitude").HasPrecision(9, 6);
        builder.Property(share => share.Longitude).HasColumnName("longitude").HasPrecision(9, 6);
        builder.Property(share => share.SharedAtUtc).HasColumnName("shared_at").AsUtcDateTime2();
        builder.HasIndex(share => new { share.ActorId, share.ClientRequestId })
            .IsUnique()
            .HasDatabaseName(LocationShare.RetryIndex);
        foreach (var property in builder.Metadata.GetProperties())
        {
            property.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        }
    }
}
