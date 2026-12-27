using Microsoft.EntityFrameworkCore;
using Modulix.Core.Platform;
using Modulix.Core.Reporting;
using Modulix.Infrastructure.Authorization;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Reporting;

/// <summary>
/// Rapor ve pano paylaşımının grup hedeflerini (rol, ekip, iş birimi) çözen ortak yardımcı (ADR-0054 dilim 4a). Kural tek yerdedir: rapor
/// ve pano görünürlüğü aynı sorguları kullanır. Üyelik değişince erişim bir sonraki istekte değişir; devralınan roller yetkiyle aynı
/// hesaptan gelir (<see cref="MembershipPermissions"/>, kısa süreli ve her yazmada geçersizleşen önbellek, ADR-0048).
/// </summary>
internal static class ShareAudience
{
    /// <summary>Bir paylaşımdaki en fazla grup hedefi sayısı.</summary>
    public const int MaxGroups = 50;

    /// <summary>
    /// Üyeliğin rolleri: doğrudan atananlar ve etkin üyelikte departmandan, ekipten, departman ekibinden devralınanlar. Devralma kuralı
    /// yetkiyle ortaktır (sistem rolü yalnız doğrudan atamayla sayılır); destek ve etkin olmayan üyelik devralınan rolle paylaşım almaz.
    /// </summary>
    public static async Task<List<Guid>> RoleIdsAsync(
        ModulixDbContext db, MembershipPermissions permissions, Guid tenantId, Guid membershipId, CancellationToken cancellationToken)
    {
        var direct = await db.MembershipRoles.Where(x => x.MembershipId == membershipId).Select(x => x.RoleId).ToListAsync(cancellationToken);

        // Üyelikler platform tablosudur (RLS dışı): firma süzgeci zorunludur.
        if (!await db.Memberships.AnyAsync(
            m => m.Id == membershipId && m.TenantId == tenantId && m.Status == MembershipStatus.Active, cancellationToken))
        {
            return direct;
        }

        return [.. direct.Union(await permissions.GetEffectiveRoleIdsAsync(membershipId, cancellationToken))];
    }

    /// <summary>Üyeliğin ekipleri.</summary>
    public static IQueryable<Guid> TeamIds(ModulixDbContext db, Guid membershipId) =>
        db.TeamMembers.Where(x => x.MembershipId == membershipId).Select(x => x.TeamId);

    /// <summary>
    /// Üyeliğin iş birimleri ve bunların üstündeki birimler: üst birime yapılan paylaşım alt birimlerin üyelerine de açılır
    /// (birim yolu hedef birimin yoluyla başlar). Kapalı birim paylaşım vermez.
    /// </summary>
    public static IQueryable<Guid> UnitIds(ModulixDbContext db, Guid membershipId) =>
        db.BusinessUnits
            .Where(target => target.IsActive && db.BusinessUnitMembers.Any(m =>
                m.MembershipId == membershipId
                && db.BusinessUnits.Any(mine => mine.Id == m.BusinessUnitId && mine.Path.StartsWith(target.Path))))
            .Select(target => target.Id);

    /// <summary>
    /// Yazılacak grup hedeflerini doğrular: tür geçerli ve kullanıcı dışı, aynı hedef bir kez, en çok <see cref="MaxGroups"/>, hedef firmada
    /// var (kapalı iş birimi sayılmaz). Başka firmanın kaydı sorguda görünmez; bu yüzden "yok" sayılır.
    /// </summary>
    /// <param name="fail">Doğrulama hatasını modülün kendi istisnasına çevirir.</param>
    public static async Task<List<ShareGroup>> NormalizeAsync(
        ModulixDbContext db, IReadOnlyList<ShareGroup> groups, Func<string, Exception> fail, CancellationToken cancellationToken)
    {
        var wanted = groups.Distinct().ToList();
        if (wanted.Any(g => !Enum.IsDefined(g.Kind) || g.Kind == ShareTargetKind.User))
        {
            throw fail("Paylaşım hedefi rol, ekip ya da iş birimi olmalı.");
        }

        if (wanted.Count > MaxGroups)
        {
            throw fail($"Bir paylaşımda en fazla {MaxGroups} grup seçilebilir.");
        }

        var roleIds = wanted.Where(g => g.Kind == ShareTargetKind.Role).Select(g => g.Id).ToList();
        var teamIds = wanted.Where(g => g.Kind == ShareTargetKind.Team).Select(g => g.Id).ToList();
        var unitIds = wanted.Where(g => g.Kind == ShareTargetKind.BusinessUnit).Select(g => g.Id).ToList();
        var existing = new HashSet<ShareGroup>();
        if (roleIds.Count > 0)
        {
            foreach (var id in await db.Roles.Where(r => roleIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(cancellationToken))
            {
                existing.Add(new ShareGroup(ShareTargetKind.Role, id));
            }
        }

        if (teamIds.Count > 0)
        {
            foreach (var id in await db.Teams.Where(t => teamIds.Contains(t.Id)).Select(t => t.Id).ToListAsync(cancellationToken))
            {
                existing.Add(new ShareGroup(ShareTargetKind.Team, id));
            }
        }

        if (unitIds.Count > 0)
        {
            foreach (var id in await db.BusinessUnits.Where(u => u.IsActive && unitIds.Contains(u.Id)).Select(u => u.Id).ToListAsync(cancellationToken))
            {
                existing.Add(new ShareGroup(ShareTargetKind.BusinessUnit, id));
            }
        }

        if (wanted.Any(g => !existing.Contains(g)))
        {
            throw fail("Seçilen gruplardan biri firmada bulunamadı.");
        }

        return wanted;
    }

    /// <summary>Grup hedeflerinden birine üye olan kullanıcıların kimlikleri (varsayılan pano temizliği için).</summary>
    public static async Task<HashSet<Guid>> UserIdsAsync(
        ModulixDbContext db, MembershipPermissions permissions, Guid tenantId, IReadOnlyList<ShareGroup> groups,
        CancellationToken cancellationToken)
    {
        var membershipIds = new HashSet<Guid>();
        var inherited = new List<Guid>();
        var roleIds = groups.Where(g => g.Kind == ShareTargetKind.Role).Select(g => g.Id).ToList();
        var teamIds = groups.Where(g => g.Kind == ShareTargetKind.Team).Select(g => g.Id).ToList();
        var unitIds = groups.Where(g => g.Kind == ShareTargetKind.BusinessUnit).Select(g => g.Id).ToList();
        if (roleIds.Count > 0)
        {
            membershipIds.UnionWith(await db.MembershipRoles.Where(x => roleIds.Contains(x.RoleId)).Select(x => x.MembershipId).ToListAsync(cancellationToken));

            // Departmandan ya da ekipten rol alan etkin üyeler de erişimini korur (RoleIdsAsync ile aynı küme).
            var holders = await permissions.GetActiveRoleHolderUserIdsAsync(tenantId, roleIds, cancellationToken);
            inherited.AddRange(holders.SelectMany(g => g));
        }

        if (teamIds.Count > 0)
        {
            membershipIds.UnionWith(await db.TeamMembers.Where(x => teamIds.Contains(x.TeamId)).Select(x => x.MembershipId).ToListAsync(cancellationToken));
        }

        if (unitIds.Count > 0)
        {
            var paths = await db.BusinessUnits.Where(u => u.IsActive && unitIds.Contains(u.Id)).Select(u => u.Path).ToListAsync(cancellationToken);
            foreach (var path in paths)
            {
                membershipIds.UnionWith(await db.BusinessUnitMembers
                    .Where(m => db.BusinessUnits.Any(u => u.Id == m.BusinessUnitId && u.Path.StartsWith(path)))
                    .Select(m => m.MembershipId).ToListAsync(cancellationToken));
            }
        }

        var userIds = inherited.ToHashSet();
        if (membershipIds.Count > 0)
        {
            userIds.UnionWith(await db.Memberships.Where(m => m.TenantId == tenantId && membershipIds.Contains(m.Id))
                .Select(m => m.UserId).ToListAsync(cancellationToken));
        }

        return userIds;
    }

    /// <summary>Paylaşım panelinin seçebileceği roller, ekipler ve açık iş birimleri; tür sonra ada göre.</summary>
    public static async Task<IReadOnlyList<ShareGroupOption>> OptionsAsync(ModulixDbContext db, CancellationToken cancellationToken)
    {
        var roles = await db.Roles.AsNoTracking().Select(r => new { r.Id, r.Name }).ToListAsync(cancellationToken);
        var teams = await db.Teams.AsNoTracking().Select(t => new { t.Id, t.Name }).ToListAsync(cancellationToken);
        var units = await db.BusinessUnits.AsNoTracking().Where(u => u.IsActive).Select(u => new { u.Id, u.Name }).ToListAsync(cancellationToken);
        return
        [
            .. roles.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Select(x => new ShareGroupOption(ShareTargetKind.Role, x.Id, x.Name)),
            .. teams.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Select(x => new ShareGroupOption(ShareTargetKind.Team, x.Id, x.Name)),
            .. units.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Select(x => new ShareGroupOption(ShareTargetKind.BusinessUnit, x.Id, x.Name)),
        ];
    }
}
