using Microsoft.EntityFrameworkCore;
using Modulix.Core.Announcements;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Announcements;

/// <summary>
/// Duyuru hedefinin tek çözüm yeri (ADR-0073). Duyuru tabloları platform tablosudur (RLS ve tenant süzgeci yok); firmaya dönük her
/// sorgu buradan başlar. Ters yön (duyurunun firmaları, e-posta için) de buradadır; iki yön aynı kuralı uygular.
/// </summary>
internal sealed class SystemAnnouncementVisibility(ModulixDbContext db, IModuleLicense license)
{
    /// <summary>Firmaya görünen duyurular: yayında, başlamış ve firmayı hedefleyen. Modül hedefi okuma anında değerlendirilir.</summary>
    public async Task<IQueryable<SystemAnnouncement>> ForTenantAsync(Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Ek süre ve salt okunur evresindeki modül de açıktır (ADR-0028).
        List<string> modules = [.. (await license.GetAsync(tenantId, cancellationToken)).Keys];
        return db.SystemAnnouncements.AsNoTracking().Where(a =>
            a.Status == SystemAnnouncementStatus.Published
            && a.StartsAt <= now
            && (a.TargetKind == SystemAnnouncementTargetKind.All
                || (a.TargetKind == SystemAnnouncementTargetKind.Selected
                    && db.SystemAnnouncementTargets.Any(t => t.AnnouncementId == a.Id && t.TenantId == tenantId))
                || (a.TargetKind == SystemAnnouncementTargetKind.Module && modules.Contains(a.ModuleKey!))));
    }

    /// <summary>Duyurunun hedeflediği, erişime açık (<see cref="TenantStatusRules.Operational"/>) firmalar.</summary>
    public async Task<IReadOnlyList<Guid>> TenantsOfAsync(
        SystemAnnouncement announcement, IReadOnlyCollection<Guid> selected, CancellationToken cancellationToken)
    {
        TenantStatus[] operational = TenantStatusRules.Operational;
        IQueryable<Tenant> query = db.Tenants.AsNoTracking().Where(t => operational.Contains(t.Status));
        if (announcement.TargetKind == SystemAnnouncementTargetKind.Selected)
        {
            query = query.Where(t => selected.Contains(t.Id));
        }

        List<Guid> tenants = await query.OrderBy(t => t.Id).Select(t => t.Id).ToListAsync(cancellationToken);
        if (announcement.TargetKind != SystemAnnouncementTargetKind.Module)
        {
            return tenants;
        }

        List<Guid> withModule = [];
        foreach (Guid tenantId in tenants)
        {
            if ((await license.GetAsync(tenantId, cancellationToken)).ContainsKey(announcement.ModuleKey!))
            {
                withModule.Add(tenantId);
            }
        }

        return withModule;
    }
}
