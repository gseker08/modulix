using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Organization;

/// <summary>
/// Üyeliğin pozisyonu (ADR-0071): bir üyeliğin en çok bir pozisyonu vardır. Yapılandırma verisidir ve ortak sınıftadır
/// (<see cref="ICompanyShared"/>). Tenant verisidir; Row-Level Security ile korunur.
/// </summary>
public sealed class MembershipPosition : ITenantEntity, ICompanyShared
{
    private MembershipPosition()
    {
        // EF Core için
    }

    public MembershipPosition(Guid membershipId, Guid positionId)
    {
        if (membershipId == Guid.Empty)
        {
            throw new ArgumentException("MembershipId boş olamaz.", nameof(membershipId));
        }

        if (positionId == Guid.Empty)
        {
            throw new ArgumentException("PositionId boş olamaz.", nameof(positionId));
        }

        Id = Guid.CreateVersion7();
        MembershipId = membershipId;
        PositionId = positionId;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }

    /// <summary>Kaydederken aktif tenant'tan atanır; uygulama kodu yazmaz.</summary>
    public Guid TenantId { get; private set; }

    /// <summary>Üyelik başına tek satır.</summary>
    public Guid MembershipId { get; private set; }

    public Guid PositionId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Pozisyonu değiştirir.</summary>
    public void ChangePosition(Guid positionId)
    {
        if (positionId == Guid.Empty)
        {
            throw new ArgumentException("Geçersiz pozisyon.", nameof(positionId));
        }

        PositionId = positionId;
    }
}
