using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Organization;

/// <summary>
/// Üyeliğin doğrudan yöneticisi (ADR-0070): bir üyeliğin en çok bir yöneticisi vardır. Yönetici hiyerarşisi açıkken
/// (<c>core.hierarchy.mode</c> = manager) yönetici, kendi okuma kapsamına ek olarak astlarının kayıtlarını (yalnızca okuma)
/// görür; yazma ve silme yetkisi genişlemez. Yapılandırma verisidir ve ortak sınıftadır (<see cref="ICompanyShared"/>).
/// Tenant verisidir; Row-Level Security ile korunur.
/// </summary>
public sealed class MembershipManager : ITenantEntity, ICompanyShared
{
    private MembershipManager()
    {
        // EF Core için
    }

    public MembershipManager(Guid membershipId, Guid managerMembershipId)
    {
        if (membershipId == Guid.Empty)
        {
            throw new ArgumentException("MembershipId boş olamaz.", nameof(membershipId));
        }

        if (managerMembershipId == Guid.Empty)
        {
            throw new ArgumentException("ManagerMembershipId boş olamaz.", nameof(managerMembershipId));
        }

        if (membershipId == managerMembershipId)
        {
            throw new ArgumentException("Üyelik kendisinin yöneticisi olamaz.", nameof(managerMembershipId));
        }

        Id = Guid.CreateVersion7();
        MembershipId = membershipId;
        ManagerMembershipId = managerMembershipId;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }

    /// <summary>Kaydederken aktif tenant'tan atanır; uygulama kodu yazmaz.</summary>
    public Guid TenantId { get; private set; }

    /// <summary>Astın üyeliği; üyelik başına tek satır.</summary>
    public Guid MembershipId { get; private set; }

    public Guid ManagerMembershipId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Yöneticiyi değiştirir; kendisi olamaz.</summary>
    public void ChangeManager(Guid managerMembershipId)
    {
        if (managerMembershipId == Guid.Empty || managerMembershipId == MembershipId)
        {
            throw new ArgumentException("Geçersiz yönetici.", nameof(managerMembershipId));
        }

        ManagerMembershipId = managerMembershipId;
    }
}
