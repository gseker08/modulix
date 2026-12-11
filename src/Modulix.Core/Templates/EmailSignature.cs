using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Templates;

/// <summary>İmzanın kime ait olduğu (ADR-0066 dilim d1b).</summary>
public enum SignatureKind
{
    /// <summary>Kuruluş imzası: firmada tek; yönetici yazar.</summary>
    Organization = 1,

    /// <summary>Kullanıcı imzası: kullanıcının kendisine ait; biri varsayılandır.</summary>
    User = 2,
}

/// <summary>
/// E-posta imzası (ADR-0066): kuruluş imzası (firmada tek) ya da kullanıcı imzası (kullanıcı başına çok, biri varsayılan). Gövde temizlenmiş HTML'dir.
/// Tenant verisidir: Row-Level Security ile korunur, tenant dışa aktarımına ve silmesine girer.
/// </summary>
public sealed class EmailSignature : ITenantEntity, ICompanyShared
{
    public const int NameMaxLength = 100;
    public const int BodyMaxLength = 20_000;

    /// <summary>Kullanıcı başına en çok imza sayısı.</summary>
    public const int MaxPerUser = 10;

    public const string OrganizationDefaultName = "Kuruluş imzası";

    private EmailSignature()
    {
        // EF Core için
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public SignatureKind Kind { get; private set; }

    /// <summary>Kullanıcı imzasının sahibi; kuruluş imzasında boş.</summary>
    public Guid? OwnerUserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string BodyHtml { get; private set; } = string.Empty;

    /// <summary>Kullanıcının varsayılan imzası mı (kuruluş imzasında her zaman false).</summary>
    public bool IsDefault { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public Guid UpdatedBy { get; private set; }

    /// <summary>Eşzamanlılık belirteci: her değişiklikte bir artar.</summary>
    public long Version { get; private set; }

    public static EmailSignature CreateOrganization(string name, string bodyHtml, Guid userId, DateTimeOffset now) =>
        new() { Id = Guid.CreateVersion7(), Kind = SignatureKind.Organization, Name = name, BodyHtml = bodyHtml, CreatedAt = now, CreatedBy = userId, UpdatedAt = now, UpdatedBy = userId, Version = 1 };

    public static EmailSignature CreateForUser(string name, string bodyHtml, bool isDefault, Guid userId, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(), Kind = SignatureKind.User, OwnerUserId = userId, Name = name, BodyHtml = bodyHtml, IsDefault = isDefault,
            CreatedAt = now, CreatedBy = userId, UpdatedAt = now, UpdatedBy = userId, Version = 1,
        };

    public void Update(string name, string bodyHtml, Guid userId, DateTimeOffset now)
    {
        Name = name;
        BodyHtml = bodyHtml;
        Stamp(userId, now);
    }

    public void SetDefault(bool isDefault, Guid userId, DateTimeOffset now)
    {
        IsDefault = isDefault;
        Stamp(userId, now);
    }

    private void Stamp(Guid userId, DateTimeOffset now)
    {
        UpdatedAt = now;
        UpdatedBy = userId;
        Version++;
    }
}
