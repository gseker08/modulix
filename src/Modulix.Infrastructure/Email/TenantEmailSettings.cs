using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Email;

/// <summary>
/// Firmanın giden e-posta kimliği (platform.TenantEmailSettings): gönderen görünen adı ve yanıt adresi. Gönderen ADRESİ
/// platformun ortak SMTP ayarından gelir ve firma tarafından değiştirilemez. Platform tablosudur (RLS dışı): kuyruğu tek
/// işleyici tüm tenant'lar için okur; okuma ve yazma her zaman tenant kimliğiyle açıkça süzülür.
/// </summary>
public sealed class TenantEmailSettings
{
    public const int FromNameMaxLength = 200;
    public const int ReplyToMaxLength = 320;

    public Guid TenantId { get; set; }

    public string? FromName { get; set; }

    public string? ReplyTo { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedByMembershipId { get; set; }
}

internal sealed class TenantEmailSettingsConfiguration : IEntityTypeConfiguration<TenantEmailSettings>
{
    public void Configure(EntityTypeBuilder<TenantEmailSettings> builder)
    {
        builder.ToTable("TenantEmailSettings", DatabaseSchemas.Platform);
        builder.HasKey(s => s.TenantId);
        builder.Property(s => s.TenantId).ValueGeneratedNever();
        builder.Property(s => s.FromName).HasMaxLength(TenantEmailSettings.FromNameMaxLength);
        builder.Property(s => s.ReplyTo).HasMaxLength(TenantEmailSettings.ReplyToMaxLength);
        builder.Property(s => s.RowVersion).IsRowVersion();
        builder.Property(s => s.UpdatedAt).IsRequired();
        builder.HasOne<Tenant>().WithMany().HasForeignKey(s => s.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}
