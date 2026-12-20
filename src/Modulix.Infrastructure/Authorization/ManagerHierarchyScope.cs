using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Authorization;

/// <summary>
/// Yönetici hiyerarşisinin okuma kapsamına kattığı sahip kümesi (ADR-0070): yöneticinin <c>core.hierarchy.depth</c> seviye altındaki
/// astlarının kullanıcı kimlikleri. Mod kapalıysa (varsayılan) hiç sorgu atılmaz. Atamalar tenant tablosundan bir kez belleğe alınır,
/// gezinti bellekte yapılır (<see cref="ManagerHierarchyWalker"/>). Ast kayıtları pasif üyelikler için de görünür; destek üyeliği
/// ast sayılmaz. İstek başına (üyelik başına) bir kez hesaplanır (scoped); yalnızca okumada kullanılır, yazma kümesine karışmaz.
/// </summary>
internal sealed class ManagerHierarchyScope(ModulixDbContext db, IServiceProvider services)
{
    private static readonly IReadOnlySet<Guid> None = new HashSet<Guid>();

    private readonly Dictionary<(Guid TenantId, Guid MembershipId), Lazy<Task<IReadOnlySet<Guid>>>> cached = [];

    public Task<IReadOnlySet<Guid>> SubordinateUsersAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        if (!cached.TryGetValue((tenant.TenantId, tenant.MembershipId), out var lazy))
        {
            lazy = new Lazy<Task<IReadOnlySet<Guid>>>(() => LoadAsync(tenant, cancellationToken));
            cached[(tenant.TenantId, tenant.MembershipId)] = lazy;
        }

        return lazy.Value;
    }

    private async Task<IReadOnlySet<Guid>> LoadAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        // Ayar okuyucu kayıt boru hattına, boru hattı da bu sınıfa bağlıdır: yapıcıda değil, çağrı anında çözülür (döngüsel bağımlılık olmasın).
        ITenantSettingReader settings = services.GetRequiredService<ITenantSettingReader>();
        string mode = await settings.GetValueAsync(CoreModule.SettingKeys.HierarchyMode, cancellationToken);
        if (mode != CoreModule.HierarchyModes.Manager)
        {
            return None;
        }

        string rawDepth = await settings.GetValueAsync(CoreModule.SettingKeys.HierarchyDepth, cancellationToken);
        int depth = int.TryParse(rawDepth, out int parsed)
            ? Math.Clamp(parsed, CoreModule.HierarchyModes.MinDepth, CoreModule.HierarchyModes.MaxDepth)
            : CoreModule.HierarchyModes.DefaultDepth;

        // Sorgu filtresi ve RLS yalnızca aktif tenant'ın atamalarını döndürür; yine de tenant açıkça süzülür (ham kimlik karışmasın).
        var rows = await db.MembershipManagers.AsNoTracking()
            .Where(m => m.TenantId == tenant.TenantId)
            .Select(m => new { m.MembershipId, m.ManagerMembershipId })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return None;
        }

        IReadOnlySet<Guid> reports = ManagerHierarchyWalker.Subordinates(
            rows.Select(r => (r.MembershipId, r.ManagerMembershipId)), tenant.MembershipId, depth);
        if (reports.Count == 0)
        {
            return None;
        }

        List<Guid> ids = [.. reports];
        List<Guid> users = await db.Memberships.AsNoTracking()
            .Where(m => m.TenantId == tenant.TenantId && ids.Contains(m.Id) && m.Status != MembershipStatus.Support)
            .Select(m => m.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);
        return users.ToHashSet();
    }
}
