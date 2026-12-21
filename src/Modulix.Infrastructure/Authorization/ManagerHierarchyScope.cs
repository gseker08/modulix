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
    private static readonly IReadOnlySet<Guid> NoUsers = new HashSet<Guid>();

    private static readonly HierarchyReach None = new(CoreModule.HierarchyModes.Off, NoUsers);

    private const int MaxPositionEdges = 2000;

    private readonly Dictionary<(Guid TenantId, Guid MembershipId), Lazy<Task<HierarchyReach>>> cached = [];

    public Task<HierarchyReach> ReachAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        if (!cached.TryGetValue((tenant.TenantId, tenant.MembershipId), out var lazy))
        {
            lazy = new Lazy<Task<HierarchyReach>>(() => LoadAsync(tenant, cancellationToken));
            cached[(tenant.TenantId, tenant.MembershipId)] = lazy;
        }

        return lazy.Value;
    }

    private async Task<HierarchyReach> LoadAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        // Ayar okuyucu kayıt boru hattına, boru hattı da bu sınıfa bağlıdır: yapıcıda değil, çağrı anında çözülür (döngüsel bağımlılık olmasın).
        ITenantSettingReader settings = services.GetRequiredService<ITenantSettingReader>();
        string mode = await settings.GetValueAsync(CoreModule.SettingKeys.HierarchyMode, cancellationToken);
        if (mode != CoreModule.HierarchyModes.Manager && mode != CoreModule.HierarchyModes.Position)
        {
            return None;
        }

        string rawDepth = await settings.GetValueAsync(CoreModule.SettingKeys.HierarchyDepth, cancellationToken);
        int depth = int.TryParse(rawDepth, out int parsed)
            ? Math.Clamp(parsed, CoreModule.HierarchyModes.MinDepth, CoreModule.HierarchyModes.MaxDepth)
            : CoreModule.HierarchyModes.DefaultDepth;

        if (mode == CoreModule.HierarchyModes.Position)
        {
            return await LoadPositionAsync(tenant, depth, cancellationToken);
        }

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
        return users.Count == 0 ? None : new HierarchyReach(CoreModule.HierarchyModes.Manager, users.ToHashSet());
    }

    /// <summary>Pozisyon kipi (ADR-0071): çağıranın pozisyonunun altındaki pozisyonlarda yer alan üyeliklerin kullanıcıları.</summary>
    private async Task<HierarchyReach> LoadPositionAsync(TenantContext tenant, int depth, CancellationToken cancellationToken)
    {
        // Destek üyeliği ("etkin üye" değil) pozisyon hiyerarşisinden okuma genişletmez.
        bool isSupport = await db.Memberships.AsNoTracking()
            .AnyAsync(m => m.TenantId == tenant.TenantId && m.Id == tenant.MembershipId && m.Status == MembershipStatus.Support, cancellationToken);
        if (isSupport)
        {
            return None;
        }

        Guid? myPosition = await db.MembershipPositions.AsNoTracking()
            .Where(p => p.TenantId == tenant.TenantId && p.MembershipId == tenant.MembershipId)
            .Select(p => (Guid?)p.PositionId)
            .FirstOrDefaultAsync(cancellationToken);
        if (myPosition is null)
        {
            return None;
        }

        // Kapalı pozisyonlar ağaçta köprüdür: IsActive süzülmez; boş ara pozisyon da derinliğe sayılır.
        var edges = await db.Positions.AsNoTracking()
            .Where(p => p.TenantId == tenant.TenantId && p.ParentPositionId != null)
            .Select(p => new { p.Id, Parent = p.ParentPositionId!.Value })
            .OrderBy(p => p.Id)
            .Take(MaxPositionEdges)
            .ToListAsync(cancellationToken);
        if (edges.Count == 0)
        {
            return None;
        }

        IReadOnlySet<Guid> below = ManagerHierarchyWalker.Descendants(
            edges.Select(e => (e.Id, e.Parent)), myPosition.Value, depth, MaxPositionEdges);
        if (below.Count == 0)
        {
            return None;
        }

        List<Guid> positionIds = [.. below];
        List<Guid> membershipIds = await db.MembershipPositions.AsNoTracking()
            .Where(p => p.TenantId == tenant.TenantId && positionIds.Contains(p.PositionId))
            .Select(p => p.MembershipId)
            .ToListAsync(cancellationToken);
        if (membershipIds.Count == 0)
        {
            return None;
        }

        List<Guid> users = await db.Memberships.AsNoTracking()
            .Where(m => m.TenantId == tenant.TenantId && membershipIds.Contains(m.Id) && m.Status != MembershipStatus.Support)
            .Select(m => m.UserId)
            .Distinct()
            .Take(ManagerHierarchyWalker.MaxSubordinates)
            .ToListAsync(cancellationToken);
        return users.Count == 0 ? None : new HierarchyReach(CoreModule.HierarchyModes.Position, users.ToHashSet());
    }
}

/// <summary>Hiyerarşinin okuma kapsamına kattığı kullanıcılar ve hangi kipten geldiği ("manager" ya da "position"; kapalıyken "off").</summary>
internal sealed record HierarchyReach(string Mode, IReadOnlySet<Guid> Users);
