using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Organization;

/// <summary>
/// Pozisyon (ADR-0071): firma içi pozisyon ağacının düğümü. Pozisyon hiyerarşisi açıkken (<c>core.hierarchy.mode</c> = position)
/// üst pozisyondaki üye, alt pozisyonların üyelerinin kayıtlarını (yalnızca okuma) görür. Yapılandırma verisidir ve ortak
/// sınıftadır (<see cref="ICompanyShared"/>). Tenant verisidir; Row-Level Security ile korunur.
/// </summary>
public sealed class Position : ITenantEntity, ICompanyShared
{
    private Position()
    {
        // EF Core için
        Name = string.Empty;
    }

    public Position(string name, Guid? parentPositionId)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Pozisyon adı boş olamaz.", nameof(name));
        }

        if (parentPositionId == Guid.Empty)
        {
            throw new ArgumentException("ParentPositionId boş olamaz.", nameof(parentPositionId));
        }

        Id = Guid.CreateVersion7();
        Name = name.Trim();
        ParentPositionId = parentPositionId;
        IsActive = true;
        Version = 1;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }

    /// <summary>Kaydederken aktif tenant'tan atanır; uygulama kodu yazmaz.</summary>
    public Guid TenantId { get; private set; }

    /// <summary>Üst pozisyon; null ise kök.</summary>
    public Guid? ParentPositionId { get; private set; }

    public string Name { get; private set; }

    /// <summary>Kapalı pozisyona yeni atama yapılmaz; ağaçta köprü olarak kalır.</summary>
    public bool IsActive { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Adı değiştirir.</summary>
    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Pozisyon adı boş olamaz.", nameof(name));
        }

        Name = name.Trim();
        Version++;
    }

    /// <summary>Üst pozisyonu değiştirir; kendisi olamaz (döngü denetimi serviste yapılır).</summary>
    public void MoveTo(Guid? parentPositionId)
    {
        if (parentPositionId == Guid.Empty || parentPositionId == Id)
        {
            throw new ArgumentException("Geçersiz üst pozisyon.", nameof(parentPositionId));
        }

        ParentPositionId = parentPositionId;
        Version++;
    }

    /// <summary>Pozisyonu açar ya da kapatır.</summary>
    public void SetActive(bool isActive)
    {
        IsActive = isActive;
        Version++;
    }
}
