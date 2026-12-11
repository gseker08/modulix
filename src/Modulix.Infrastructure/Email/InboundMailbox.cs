using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Email;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Email;

/// <summary>Gelen posta kutusu bağlantı güvenliği.</summary>
public enum InboundMailboxSecurity
{
    Ssl = 0,
    StartTls = 1,
}

/// <summary>Gelen posta kutusunun durumu.</summary>
public enum InboundMailboxState
{
    Draft = 0,
    Active = 1,
    Disabled = 2,
    Error = 3,
}

/// <summary>
/// Firmanın gelen posta kutusu (core.InboundMailboxes, IMAP). Tenant verisidir: Row-Level Security ile korunur, tenant dışa aktarımına ve
/// silmesine girer; parola yalnızca şifreli tutulur (<see cref="PasswordProtected"/>) ve dışa aktarılmaz. Kontrol noktası
/// (<see cref="UidValidity"/>, <see cref="LastUid"/>) ve sayaçlar aynı satırdadır; alıcı iş bunları yazar.
/// </summary>
public sealed class InboundMailbox : ITenantEntity, ICompanyShared
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    public string ImapHost { get; set; } = string.Empty;

    public int ImapPort { get; set; }

    public InboundMailboxSecurity Security { get; set; }

    public string UserName { get; set; } = string.Empty;

    /// <summary>Data Protection ile şifreli parola (<see cref="SmtpPasswordProtector"/>, ayrı amaç); asla düz yazılmaz.</summary>
    public string PasswordProtected { get; set; } = string.Empty;

    /// <summary>Gelen iletinin işleneceği hedef anahtarı (ör. "support.ticket").</summary>
    public string TargetKey { get; set; } = string.Empty;

    /// <summary>Hedefe özel seçenekler (JSON metni).</summary>
    public string? TargetOptions { get; set; }

    public Guid ResponsibleMembershipId { get; set; }

    public InboundMailboxState State { get; set; }

    public DateTimeOffset? TestedAt { get; set; }

    /// <summary>Son sınamanın yapıldığı bağlantı bilgilerinin parmak izi (parola dahil değil).</summary>
    public string? TestedFingerprint { get; set; }

    public bool TestOk { get; set; }

    public int ConsecutiveFailures { get; set; }

    public DateTimeOffset? AlertedAt { get; set; }

    public DateTimeOffset? LastSyncAt { get; set; }

    public string? LastErrorKind { get; set; }

    public long? UidValidity { get; set; }

    public long? LastUid { get; set; }

    public long ProcessedCount { get; set; }

    public long SkippedCount { get; set; }

    /// <summary>Eşzamanlılık belirteci: yönetim işlemlerinde bir artar.</summary>
    public long Version { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class InboundMailboxConfiguration : IEntityTypeConfiguration<InboundMailbox>
{
    public void Configure(EntityTypeBuilder<InboundMailbox> builder)
    {
        // Gelen posta kutusu: tenant verisi; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("InboundMailboxes", DatabaseSchemas.Core);
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.TenantId).IsRequired();
        builder.Property(m => m.Name).HasMaxLength(InboundMailboxRules.NameMaxLength).IsRequired();
        builder.Property(m => m.Address).HasMaxLength(InboundMailboxRules.AddressMaxLength).IsRequired();
        builder.Property(m => m.ImapHost).HasMaxLength(InboundMailboxRules.HostMaxLength).IsRequired();
        builder.Property(m => m.Security).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.UserName).HasMaxLength(InboundMailboxRules.UserNameMaxLength).IsRequired();
        builder.Property(m => m.PasswordProtected).IsRequired();
        builder.Property(m => m.TargetKey).HasMaxLength(InboundMailboxRules.TargetKeyMaxLength).IsRequired();
        builder.Property(m => m.TargetOptions).HasMaxLength(InboundMailboxRules.TargetOptionsMaxLength);
        builder.Property(m => m.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.TestedFingerprint).HasMaxLength(64);
        builder.Property(m => m.LastErrorKind).HasMaxLength(32);
        builder.Property(m => m.Version).IsConcurrencyToken();

        builder.HasIndex(m => new { m.TenantId, m.Address, m.ImapHost }).IsUnique();

        // Sorumlu üye bileşik yabancı anahtarla aynı tenant'ın üyeliğine bağlıdır (başka tenant'ın üyesi veritabanı düzeyinde de olamaz).
        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(m => new { m.TenantId, m.ResponsibleMembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
