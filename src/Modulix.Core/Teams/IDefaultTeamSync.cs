using Modulix.Core.Organization;

namespace Modulix.Core.Teams;

/// <summary>
/// Departmanın otomatik varsayılan ekibi (ADR-0068): her departman için bir ekip, ekibin üyeleri departmanın üyeleridir.
/// Yöntemler <c>SaveChanges</c> çağırmaz; çağıranın değişikliğine ve transaction'ına katılır. Destek erişimi üyeliği
/// (<c>MembershipStatus.Support</c>) varsayılan ekibe girmez.
/// </summary>
public interface IDefaultTeamSync
{
    /// <summary>
    /// Departmanın varsayılan ekibi yoksa oluşturur ve ekibi döner. Ad departman adıdır; ekip adı tekilliğiyle çakışırsa
    /// "&lt;ad&gt; (Departman)" soneki, o da doluysa sayaç eklenir.
    /// </summary>
    Task<Team> EnsureTeamAsync(BusinessUnit unit, CancellationToken cancellationToken);

    /// <summary>Üyeyi eski departmanın varsayılan ekibinden çıkarır, yenisine ekler (birincil değil). Destek üyeliği için bir şey yapmaz.</summary>
    Task SyncMemberAsync(Guid membershipId, Guid? oldUnitId, Guid newUnitId, CancellationToken cancellationToken);

    /// <summary>Departman adı değişince varsayılan ekibin adını günceller (ekip yoksa bir şey yapmaz).</summary>
    Task RenameAsync(BusinessUnit unit, CancellationToken cancellationToken);

    /// <summary>Departmanın varsayılan ekibini rolleri ve üyeleriyle siler (ekip yoksa bir şey yapmaz).</summary>
    Task RemoveTeamAsync(Guid businessUnitId, CancellationToken cancellationToken);

    /// <summary>Departmanın varsayılan ekibinin kimliği; yoksa null.</summary>
    Task<Guid?> FindTeamIdAsync(Guid businessUnitId, CancellationToken cancellationToken);

    /// <summary>
    /// Aktif tenant için eksik varsayılan ekipleri ve ekip üyeliklerini tamamlar; tekrar çalıştırmak güvenlidir.
    /// Eklenen ekip ve üyelik sayısını döner. Kaydetmez.
    /// </summary>
    Task<int> BackfillAsync(CancellationToken cancellationToken);
}
