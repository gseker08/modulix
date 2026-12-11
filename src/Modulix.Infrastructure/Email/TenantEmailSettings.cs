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

    /// <summary>Firmanın kendi SMTP sunucusu kullanılsın mı (varsayılan: platform ortak ayarı).</summary>
    public bool SmtpEnabled { get; set; }

    public string? SmtpHost { get; set; }

    public int? SmtpPort { get; set; }

    public TenantSmtpSecurity? SmtpSecurity { get; set; }

    public string? SmtpFromAddress { get; set; }

    public string? SmtpUserName { get; set; }

    /// <summary>Data Protection ile şifreli parola (<see cref="SmtpPasswordProtector"/>); asla düz yazılmaz, dışa aktarılmaz.</summary>
    public string? SmtpPasswordProtected { get; set; }

    public DateTimeOffset? SmtpTestedAt { get; set; }

    /// <summary>Son başarılı/başarısız testin yapıldığı ayarların parmak izi (parola dahil değil).</summary>
    public string? SmtpTestedFingerprint { get; set; }

    public bool SmtpTestOk { get; set; }

    public int SmtpConsecutiveFailures { get; set; }

    public TenantSmtpState SmtpState { get; set; }

    public DateTimeOffset? SmtpAlertedAt { get; set; }
}

/// <summary>Firma SMTP bağlantı güvenliği.</summary>
public enum TenantSmtpSecurity
{
    StartTls = 0,
    Ssl = 1,
}

/// <summary>Firma SMTP sunucusunun son bilinen durumu.</summary>
public enum TenantSmtpState
{
    None = 0,
    Ok = 1,
    Error = 2,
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
        builder.Property(s => s.SmtpHost).HasMaxLength(255);
        builder.Property(s => s.SmtpSecurity).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.SmtpFromAddress).HasMaxLength(320);
        builder.Property(s => s.SmtpUserName).HasMaxLength(320);
        builder.Property(s => s.SmtpTestedFingerprint).HasMaxLength(64);
        builder.Property(s => s.SmtpState).HasConversion<string>().HasMaxLength(16).HasDefaultValue(TenantSmtpState.None);
        builder.Property(s => s.SmtpEnabled).HasDefaultValue(false);
        builder.Property(s => s.SmtpTestOk).HasDefaultValue(false);
        builder.Property(s => s.SmtpConsecutiveFailures).HasDefaultValue(0);
        builder.Property(s => s.RowVersion).IsRowVersion();
        builder.Property(s => s.UpdatedAt).IsRequired();
        builder.HasOne<Tenant>().WithMany().HasForeignKey(s => s.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}
