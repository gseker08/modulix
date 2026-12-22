using Microsoft.EntityFrameworkCore;
using Modulix.Core.Announcements;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Announcements;

/// <summary><see cref="ISystemAnnouncementInbox"/> uygulaması. Okundu satırları tenant süzgeci ve RLS altındadır.</summary>
internal sealed class SystemAnnouncementInbox(
    ModulixDbContext db,
    SystemAnnouncementVisibility visibility,
    ITenantContextAccessor tenantAccessor,
    TimeProvider time) : ISystemAnnouncementInbox
{
    private const int DefaultPageSize = 25;
    private const int MaxPageSize = 100;
    private const int MaxPage = 100_000;
    private const int BannerLimit = 3;

    public async Task<SystemAnnouncementInboxPage> ListAsync(bool past, string? sort, int page, int pageSize, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Guid membershipId = tenant.MembershipId;
        page = Math.Clamp(page, 1, MaxPage);
        pageSize = pageSize <= 0 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);
        DateTimeOffset now = time.GetUtcNow();
        IQueryable<SystemAnnouncement> visible = await visibility.ForTenantAsync(tenant.TenantId, now, cancellationToken);
        IQueryable<SystemAnnouncement> current = visible.Where(a => a.EndsAt == null || a.EndsAt > now);
        IQueryable<SystemAnnouncement> query = past ? visible.Where(a => a.EndsAt <= now) : current;

        int total = await query.CountAsync(cancellationToken);
        IOrderedQueryable<SystemAnnouncement> ordered = sort?.Trim() switch
        {
            "title" => query.OrderBy(a => a.Title),
            "-title" => query.OrderByDescending(a => a.Title),
            "kind" => query.OrderBy(a => a.Kind),
            "-kind" => query.OrderByDescending(a => a.Kind),
            "startsAt" => query.OrderBy(a => a.StartsAt),
            _ => query.OrderByDescending(a => a.StartsAt),
        };
        List<SystemAnnouncement> items = await ordered.ThenBy(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);

        List<Guid> ids = [.. items.Select(a => a.Id)];
        HashSet<Guid> read = [.. await db.SystemAnnouncementReads.AsNoTracking()
            .Where(r => r.MembershipId == membershipId && r.ReadAt != null && ids.Contains(r.AnnouncementId))
            .Select(r => r.AnnouncementId)
            .ToListAsync(cancellationToken)];
        int unread = await current.CountAsync(
            a => !db.SystemAnnouncementReads.Any(r => r.MembershipId == membershipId && r.AnnouncementId == a.Id && r.ReadAt != null),
            cancellationToken);
        return new SystemAnnouncementInboxPage(
            [.. items.Select(a => new SystemAnnouncementItem(a, read.Contains(a.Id)))], total, page, pageSize, unread);
    }

    public async Task<SystemAnnouncementItem?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        SystemAnnouncement? announcement = await FindAsync(tenant, id, administrator: true, cancellationToken);
        if (announcement is null)
        {
            return null;
        }

        bool read = await db.SystemAnnouncementReads.AsNoTracking()
            .AnyAsync(r => r.MembershipId == tenant.MembershipId && r.AnnouncementId == id && r.ReadAt != null, cancellationToken);
        return new SystemAnnouncementItem(announcement, read);
    }

    public async Task<IReadOnlyList<SystemAnnouncement>> BannerAsync(bool administrator, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Guid membershipId = tenant.MembershipId;
        DateTimeOffset now = time.GetUtcNow();
        IQueryable<SystemAnnouncement> query = (await visibility.ForTenantAsync(tenant.TenantId, now, cancellationToken))
            .Where(a => a.ShowBanner && (a.EndsAt == null || a.EndsAt > now)
                && !db.SystemAnnouncementReads.Any(r => r.MembershipId == membershipId && r.AnnouncementId == a.Id && r.DismissedAt != null));
        if (!administrator)
        {
            query = query.Where(a => a.Audience == SystemAnnouncementAudience.AllUsers);
        }

        return await query
            .OrderByDescending(a => a.Kind)
            .ThenByDescending(a => a.StartsAt)
            .ThenByDescending(a => a.Id)
            .Take(BannerLimit)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> MarkReadAsync(Guid id, bool administrator, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FindAsync(tenant, id, administrator, cancellationToken) is null)
        {
            return false;
        }

        DateTimeOffset now = time.GetUtcNow();
        await WriteAsync(tenant, [id], read => read.MarkRead(now), cancellationToken);
        return true;
    }

    public async Task MarkAllReadAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        DateTimeOffset now = time.GetUtcNow();
        List<Guid> ids = await (await visibility.ForTenantAsync(tenant.TenantId, now, cancellationToken))
            .Where(a => a.EndsAt == null || a.EndsAt > now)
            .Select(a => a.Id)
            .ToListAsync(cancellationToken);
        await WriteAsync(tenant, ids, read => read.MarkRead(now), cancellationToken);
    }

    public async Task<SystemAnnouncementDismissal> DismissAsync(Guid id, bool administrator, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FindAsync(tenant, id, administrator, cancellationToken) is not { } announcement)
        {
            return SystemAnnouncementDismissal.NotFound;
        }

        if (!announcement.IsDismissible)
        {
            return SystemAnnouncementDismissal.NotDismissible;
        }

        DateTimeOffset now = time.GetUtcNow();
        await WriteAsync(tenant, [id], read => read.Dismiss(now), cancellationToken);
        return SystemAnnouncementDismissal.Done;
    }

    /// <summary>Üyeye görünen duyuru; yönetim izni yoksa yalnızca bantta görebildiği (güncel, bantlı, herkese açık) duyuru.</summary>
    private async Task<SystemAnnouncement?> FindAsync(TenantContext tenant, Guid id, bool administrator, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        IQueryable<SystemAnnouncement> visible = await visibility.ForTenantAsync(tenant.TenantId, now, cancellationToken);
        SystemAnnouncement? announcement = await visible.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
        return announcement is null
            || administrator
            || (announcement.ShowBanner && announcement.IsCurrent(now) && announcement.Audience == SystemAnnouncementAudience.AllUsers)
                ? announcement
                : null;
    }

    private async Task WriteAsync(
        TenantContext tenant, IReadOnlyList<Guid> ids, Action<SystemAnnouncementRead> apply, CancellationToken cancellationToken)
    {
        // Destek oturumu etkin üye değildir (ADR-0028): adına satır yazılmaz.
        if (ids.Count == 0 || await db.Memberships.AsNoTracking()
                .AnyAsync(m => m.Id == tenant.MembershipId && m.Status == MembershipStatus.Support, cancellationToken))
        {
            return;
        }

        for (int attempt = 1; ; attempt++)
        {
            List<SystemAnnouncementRead> rows = await db.SystemAnnouncementReads
                .Where(r => r.MembershipId == tenant.MembershipId && ids.Contains(r.AnnouncementId))
                .ToListAsync(cancellationToken);
            foreach (Guid id in ids)
            {
                SystemAnnouncementRead? row = rows.FirstOrDefault(r => r.AnnouncementId == id);
                if (row is null)
                {
                    row = new SystemAnnouncementRead(tenant.MembershipId, id);
                    db.SystemAnnouncementReads.Add(row);
                }

                apply(row);
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException) when (attempt == 1)
            {
                // Aynı üyenin eşzamanlı isteği satırı önce yazdı (tekil dizin): taze okuyup bir kez daha dene.
                db.ChangeTracker.Clear();
            }
        }
    }

    private TenantContext RequireTenant() => tenantAccessor.Current ?? throw new InvalidOperationException("Aktif firma yok.");
}
