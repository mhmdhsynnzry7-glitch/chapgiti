using ChapGiti.Infrastructure.Persistence.Ef.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChapGiti.Infrastructure.Persistence.Ef.Configurations;

internal sealed class NotificationDeviceConfiguration : IEntityTypeConfiguration<NotificationDevice>
{
    public void Configure(EntityTypeBuilder<NotificationDevice> b)
    {
        b.ToTable("Notification_Devices");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.SessionId).IsUnicode(false).HasMaxLength(36);
        b.Property(x => x.BrowserHash).IsUnicode(false).HasMaxLength(64);
        b.Property(x => x.CreatedAt).HasPrecision(3);
        b.Property(x => x.VerifiedAt).HasPrecision(3);
        b.Property(x => x.RevokedAt).HasPrecision(3);
        b.HasOne<AuthSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.NoAction);
        b.HasIndex(x => x.SubscriberId).IsUnique().HasFilter("[VerifiedAt] IS NOT NULL AND [RevokedAt] IS NULL");
        b.HasIndex(x => x.BrowserHash).IsUnique().HasFilter("[VerifiedAt] IS NOT NULL AND [RevokedAt] IS NULL");
        b.HasIndex(x => new { x.SessionId, x.RevokedAt });
    }
}
internal sealed class NotificationDispatchConfiguration : IEntityTypeConfiguration<NotificationDispatch>
{
    public void Configure(EntityTypeBuilder<NotificationDispatch> b)
    {
        b.ToTable("Notification_Outbox", t =>
        {
            t.HasCheckConstraint("CK_NotificationOutbox_Channel", "[Channel] IN ('push','sms')");
            t.HasCheckConstraint("CK_NotificationOutbox_Reference", "([Purpose] IN ('direct','fallback') AND [NotificationId] IS NOT NULL AND [SessionId] IS NULL) OR ([Purpose] IN ('enroll','test') AND [NotificationId] IS NULL AND [SessionId] IS NOT NULL)");
            t.HasCheckConstraint("CK_NotificationOutbox_State", "[State] IN ('pending','sending','retry','accepted','delivered','failed','unknown','cancelled') AND [Attempts]>=0");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.NotificationId).IsUnicode(false).HasMaxLength(36);
        b.Property(x => x.SessionId).IsUnicode(false).HasMaxLength(36);
        b.Property(x => x.Purpose).IsUnicode(false).HasMaxLength(12);
        b.Property(x => x.Channel).IsUnicode(false).HasMaxLength(4);
        b.Property(x => x.State).IsUnicode(false).HasMaxLength(12);
        b.Property(x => x.DispatchKey).IsUnicode(false).HasMaxLength(180);
        b.Property(x => x.Receipt).IsUnicode(false).HasMaxLength(100);
        b.Property(x => x.ErrorCode).IsUnicode(false).HasMaxLength(80);
        foreach (var name in new[] { "CreatedAt", "DueAt", "ExpiresAt", "StartedAt", "AcceptedAt", "DeliveredAt" })
            b.Property(name).HasPrecision(3);
        b.HasOne<Notification>().WithMany().HasForeignKey(x => x.NotificationId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<AuthSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<NotificationDevice>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.NoAction);
        b.HasIndex(x => x.DispatchKey).IsUnique();
        b.HasIndex(x => new { x.State, x.DueAt });
        b.HasIndex(x => new { x.Channel, x.StartedAt });
    }
}
