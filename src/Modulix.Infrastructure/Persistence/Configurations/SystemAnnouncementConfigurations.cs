using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Announcements;
using Modulix.Core.Platform;

namespace Modulix.Infrastructure.Persistence.Configurations;

internal sealed class SystemAnnouncementConfiguration : IEntityTypeConfiguration<SystemAnnouncement>
{
    public void Configure(EntityTypeBuilder<SystemAnnouncement> builder)
    {
        builder.ToTable("SystemAnnouncements", DatabaseSchemas.Platform);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Title).HasMaxLength(SystemAnnouncement.TitleMaxLength).IsRequired();
        builder.Property(a => a.Body).HasMaxLength(SystemAnnouncement.BodyMaxLength).IsRequired();
        builder.Property(a => a.ModuleKey).HasMaxLength(SystemAnnouncement.ModuleKeyMaxLength);
        builder.Property(a => a.Version).IsConcurrencyToken();
        builder.HasIndex(a => new { a.Status, a.StartsAt });
    }
}

internal sealed class SystemAnnouncementTargetConfiguration : IEntityTypeConfiguration<SystemAnnouncementTarget>
{
    public void Configure(EntityTypeBuilder<SystemAnnouncementTarget> builder)
    {
        builder.ToTable("SystemAnnouncementTargets", DatabaseSchemas.Platform);
        builder.HasKey(t => new { t.AnnouncementId, t.TenantId });
        builder.HasOne<SystemAnnouncement>().WithMany().HasForeignKey(t => t.AnnouncementId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(t => t.TenantId);
    }
}

internal sealed class SystemAnnouncementReadConfiguration : IEntityTypeConfiguration<SystemAnnouncementRead>
{
    public void Configure(EntityTypeBuilder<SystemAnnouncementRead> builder)
    {
        builder.ToTable("SystemAnnouncementReads", DatabaseSchemas.Core);
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.TenantId).IsRequired();

        // Bileşik yabancı anahtar (ADR-0020): okundu satırı ile üyelik aynı tenant'ta olmak zorundadır.
        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(r => new { r.TenantId, r.MembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SystemAnnouncement>().WithMany().HasForeignKey(r => r.AnnouncementId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => new { r.TenantId, r.MembershipId, r.AnnouncementId }).IsUnique();
    }
}
