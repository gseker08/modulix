using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Identity;

/// <summary>Anahtarın kapsamları (ADR-0047 Ek A). Hiçbir kapsam kayıt yazmaz.</summary>
public static class AccessKeyScopes
{
    public const string McpRead = "mcp.read";

    /// <summary>Okuma ve ayrıca öneri bırakma (ADR-0047 dilim 4); öneriyi kişi arayüzde onaylar.</summary>
    public const string McpPropose = "mcp.propose";
}

/// <summary>
/// Kişisel erişim anahtarı (ADR-0047 Ek A): kullanıcının, bir firmada dış yapay zekâ asistanına verdiği vekil kimlik.
/// Yalnızca özeti (SHA-256) saklanır; ham anahtar üretildiği yanıtta bir kez görünür. Kullanıcıya ve firmaya bağlıdır;
/// platform tablosudur (RLS dışı), her istekte kullanıcının üyeliği ve firma ayarı ayrıca doğrulanır.
/// </summary>
public sealed class AccessKey
{
    public const int NameMaxLength = 100;
    public const int HintLength = 4;
    public const int ScopeMaxLength = 32;
    public const int TokenHashLength = 64;

    private AccessKey()
    {
    }

    public AccessKey(Guid userId, Guid tenantId, string name, string tokenHash, string hint, string scope, DateTimeOffset now, DateTimeOffset expiresAt)
    {
        Id = Guid.NewGuid();
        UserId = userId;
        TenantId = tenantId;
        Name = name;
        TokenHash = tokenHash;
        Hint = hint;
        Scope = scope;
        CreatedAt = now;
        ExpiresAt = expiresAt;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Ham anahtarın SHA-256 özeti, büyük harf onaltılık (64 karakter).</summary>
    public string TokenHash { get; private set; } = string.Empty;

    /// <summary>Ham anahtarın son 4 karakteri; listede anahtarı tanımak içindir.</summary>
    public string Hint { get; private set; } = string.Empty;

    public string Scope { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Son kullanım; en fazla <see cref="PersonalAccessKeys.TouchInterval"/> aralıkla güncellenir.</summary>
    public DateTimeOffset? LastUsedAt { get; private set; }
}

internal sealed class AccessKeyConfiguration : IEntityTypeConfiguration<AccessKey>
{
    public void Configure(EntityTypeBuilder<AccessKey> builder)
    {
        builder.ToTable("AccessKeys", DatabaseSchemas.Platform);
        builder.HasKey(k => k.Id);
        builder.Property(k => k.Id).ValueGeneratedNever();
        builder.Property(k => k.Name).HasMaxLength(AccessKey.NameMaxLength);
        builder.Property(k => k.TokenHash).HasMaxLength(AccessKey.TokenHashLength).IsFixedLength().IsUnicode(false);
        builder.Property(k => k.Hint).HasMaxLength(AccessKey.HintLength).IsUnicode(false);
        builder.Property(k => k.Scope).HasMaxLength(AccessKey.ScopeMaxLength).IsUnicode(false);
        builder.HasIndex(k => k.TokenHash).IsUnique();
        builder.HasIndex(k => new { k.TenantId, k.UserId });
        builder.HasOne<ModulixUser>().WithMany().HasForeignKey(k => k.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(k => k.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}
