using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Announcements;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Platform;

namespace Modulix.Infrastructure.Announcements;

/// <summary><see cref="ISystemAnnouncementAdministration"/> uygulaması.</summary>
internal sealed class SystemAnnouncementAdministration(
    ModulixDbContext db,
    ModuleCatalog catalog,
    SystemAnnouncementVisibility visibility,
    ITenantScopeFactory tenantScopes,
    TimeProvider time) : ISystemAnnouncementAdministration
{
    private const int DefaultPageSize = 25;
    private const int MaxPageSize = 100;
    private const int MaxPage = 100_000;

    public async Task<SystemAnnouncementAdminPage> ListAsync(
        SystemAnnouncementStatus? status, string? search, string? sort, int page, int pageSize, CancellationToken cancellationToken)
    {
        page = Math.Clamp(page, 1, MaxPage);
        pageSize = pageSize <= 0 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);

        IQueryable<SystemAnnouncement> query = db.SystemAnnouncements.AsNoTracking();
        if (status is { } wanted)
        {
            query = query.Where(a => a.Status == wanted);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            string term = search.Trim();
            query = query.Where(a => a.Title.Contains(term));
        }

        int total = await query.CountAsync(cancellationToken);
        IOrderedQueryable<SystemAnnouncement> ordered = sort?.Trim() switch
        {
            "title" => query.OrderBy(a => a.Title),
            "-title" => query.OrderByDescending(a => a.Title),
            "kind" => query.OrderBy(a => a.Kind),
            "-kind" => query.OrderByDescending(a => a.Kind),
            "status" => query.OrderBy(a => a.Status),
            "-status" => query.OrderByDescending(a => a.Status),
            "startsAt" => query.OrderBy(a => a.StartsAt),
            "-startsAt" => query.OrderByDescending(a => a.StartsAt),
            "createdAt" => query.OrderBy(a => a.CreatedAt),
            _ => query.OrderByDescending(a => a.CreatedAt),
        };
        List<SystemAnnouncement> items = await ordered.ThenBy(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);

        List<Guid> ids = [.. items.Select(a => a.Id)];
        ILookup<Guid, Guid> targets = (await db.SystemAnnouncementTargets.AsNoTracking()
                .Where(t => ids.Contains(t.AnnouncementId))
                .ToListAsync(cancellationToken))
            .ToLookup(t => t.AnnouncementId, t => t.TenantId);
        return new SystemAnnouncementAdminPage([.. items.Select(a => new SystemAnnouncementDetail(a, [.. targets[a.Id]]))], total, page, pageSize);
    }

    public async Task<SystemAnnouncementDetail> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        (SystemAnnouncement announcement, List<SystemAnnouncementTarget> targets) = await LoadAsync(id, cancellationToken);
        return Detail(announcement, targets.Select(t => t.TenantId));
    }

    public async Task<SystemAnnouncementDetail> CreateAsync(
        SystemAnnouncementContent content, Guid actingUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        content = content.Normalize();
        await ValidateAsync(content, cancellationToken);

        SystemAnnouncement announcement = SystemAnnouncement.CreateDraft(content, time.GetUtcNow());
        db.SystemAnnouncements.Add(announcement);
        db.SystemAnnouncementTargets.AddRange(content.TargetTenantIds.Select(t => new SystemAnnouncementTarget(announcement.Id, t)));
        Audit(actingUserId, PlatformAuditActions.SystemAnnouncementCreated, announcement, content.TargetTenantIds.Count);
        await SaveAsync(cancellationToken);
        return Detail(announcement, content.TargetTenantIds);
    }

    public async Task<SystemAnnouncementDetail> UpdateAsync(
        Guid id, SystemAnnouncementContent content, int? version, Guid actingUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        (SystemAnnouncement announcement, List<SystemAnnouncementTarget> targets) = await LoadAsync(id, cancellationToken);
        CheckVersion(announcement, version);
        if (announcement.Status == SystemAnnouncementStatus.Withdrawn)
        {
            throw new SystemAnnouncementException(SystemAnnouncementFailure.Withdrawn);
        }

        content = content.Normalize();
        List<Guid> current = [.. targets.Select(t => t.TenantId)];
        if (announcement.Status == SystemAnnouncementStatus.Published)
        {
            Throw(announcement.LockedChanges(content, current));

            // Kilitli alanlar kayıttaki değerleriyle doğrulanır: bitiş yayınlanan başlangıçtan sonra olmalıdır. Hedef firması
            // silinmiş (satırı kalkmış) duyuru yine düzenlenebilir.
            Dictionary<string, SystemAnnouncementError> errors = (content with { StartsAt = announcement.StartsAt }).Validate();
            errors.Remove("targetTenantIds");
            Throw(errors);
            announcement.Update(content);
            Audit(actingUserId, PlatformAuditActions.SystemAnnouncementUpdated, announcement, current.Count);
            await SaveAsync(cancellationToken);
            return Detail(announcement, current);
        }

        await ValidateAsync(content, cancellationToken);
        announcement.Update(content);
        db.SystemAnnouncementTargets.RemoveRange(targets.Where(t => !content.TargetTenantIds.Contains(t.TenantId)));
        db.SystemAnnouncementTargets.AddRange(content.TargetTenantIds.Except(current).Select(t => new SystemAnnouncementTarget(id, t)));
        Audit(actingUserId, PlatformAuditActions.SystemAnnouncementUpdated, announcement, content.TargetTenantIds.Count);
        await SaveAsync(cancellationToken);
        return Detail(announcement, content.TargetTenantIds);
    }

    public async Task<SystemAnnouncementDetail> PublishAsync(Guid id, int? version, Guid actingUserId, CancellationToken cancellationToken)
    {
        (SystemAnnouncement announcement, List<SystemAnnouncementTarget> targets) = await LoadAsync(id, cancellationToken);
        CheckVersion(announcement, version);
        if (announcement.Status != SystemAnnouncementStatus.Draft)
        {
            throw new SystemAnnouncementException(SystemAnnouncementFailure.NotDraft);
        }

        List<Guid> selected = [.. targets.Select(t => t.TenantId)];
        DateTimeOffset now = time.GetUtcNow();
        if (announcement.TargetKind == SystemAnnouncementTargetKind.Selected && selected.Count == 0)
        {
            Throw(new() { ["targetTenantIds"] = SystemAnnouncementError.TargetsRequired });
        }

        if (announcement.TargetKind == SystemAnnouncementTargetKind.Module && !KnownModule(announcement.ModuleKey))
        {
            Throw(new() { ["moduleKey"] = SystemAnnouncementError.ModuleUnknown });
        }

        if (announcement.PublishProblem(now) is { } problem)
        {
            Throw(new() { ["endsAt"] = problem });
        }

        announcement.Publish(now);
        int recipients = 0;
        if (announcement.SendEmail)
        {
            // Alıcılar önce okunur; e-postalar, yayın durumu ve denetim kaydı tek kaydetmede yazılır: yarım kalan yayın e-posta
            // bırakmaz, ikinci yayın (sürüm ve durum denetimi) yeni e-posta üretmez.
            List<QueuedEmail> emails = await BuildEmailsAsync(announcement, selected, now, cancellationToken);
            db.EmailMessages.AddRange(emails);
            announcement.MarkEmailQueued(now);
            recipients = emails.Count;
        }

        Audit(actingUserId, PlatformAuditActions.SystemAnnouncementPublished, announcement, selected.Count, recipients);
        await SaveAsync(cancellationToken);
        return Detail(announcement, selected);
    }

    public async Task<SystemAnnouncementDetail> WithdrawAsync(Guid id, int? version, Guid actingUserId, CancellationToken cancellationToken)
    {
        (SystemAnnouncement announcement, List<SystemAnnouncementTarget> targets) = await LoadAsync(id, cancellationToken);
        CheckVersion(announcement, version);
        if (announcement.Status != SystemAnnouncementStatus.Published)
        {
            throw new SystemAnnouncementException(SystemAnnouncementFailure.NotPublished);
        }

        announcement.Withdraw();
        Audit(actingUserId, PlatformAuditActions.SystemAnnouncementWithdrawn, announcement, targets.Count);
        await SaveAsync(cancellationToken);
        return Detail(announcement, targets.Select(t => t.TenantId));
    }

    public async Task DeleteAsync(Guid id, int? version, Guid actingUserId, CancellationToken cancellationToken)
    {
        (SystemAnnouncement announcement, List<SystemAnnouncementTarget> targets) = await LoadAsync(id, cancellationToken);
        CheckVersion(announcement, version);
        if (announcement.Status != SystemAnnouncementStatus.Draft)
        {
            throw new SystemAnnouncementException(SystemAnnouncementFailure.NotDraft);
        }

        db.SystemAnnouncementTargets.RemoveRange(targets);
        db.SystemAnnouncements.Remove(announcement);
        Audit(actingUserId, PlatformAuditActions.SystemAnnouncementDeleted, announcement, targets.Count);
        await SaveAsync(cancellationToken);
    }

    /// <summary>
    /// Hedef firmaların etkin yöneticileri (doğrudan "Yönetici" sistem rolü). Destek, davetli ve pasif üyelik hariçtir. Birden fazla
    /// firmanın yöneticisi olan kişiye tek e-posta gider. Rol tabloları RLS'li olduğundan her firma kendi kapsamında yalnızca okunur.
    /// </summary>
    private async Task<List<QueuedEmail>> BuildEmailsAsync(
        SystemAnnouncement announcement, IReadOnlyCollection<Guid> selected, DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<QueuedEmail> emails = [];
        HashSet<Guid> seen = [];
        string encodedTitle = WebUtility.HtmlEncode(announcement.Title);
        string encodedBody = WebUtility.HtmlEncode(announcement.Body).Replace("\n", "<br>", StringComparison.Ordinal);
        foreach (Guid tenantId in await visibility.TenantsOfAsync(announcement, selected, cancellationToken))
        {
            await using AsyncServiceScope scope = tenantScopes.Create(new TenantContext(tenantId, Guid.Empty, Guid.Empty));
            ModulixDbContext tenantDb = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            IRecipientLanguage languages = scope.ServiceProvider.GetRequiredService<IRecipientLanguage>();

            var administrators = await (
                from membership in tenantDb.Memberships.AsNoTracking()
                join user in tenantDb.Users.AsNoTracking() on membership.UserId equals user.Id
                where membership.TenantId == tenantId && membership.Status == MembershipStatus.Active && user.Email != null
                    && tenantDb.MembershipRoles.Any(a => a.MembershipId == membership.Id
                        && tenantDb.Roles.Any(r => r.Id == a.RoleId && r.IsSystem))
                select new { UserId = user.Id, user.Email, user.DisplayName })
                .ToListAsync(cancellationToken);

            foreach (var administrator in administrators.Where(a => seen.Add(a.UserId)))
            {
                LocalizedTexts t = await languages.ForUserAsync(administrator.UserId, cancellationToken);
                emails.Add(new QueuedEmail(
                    new EmailMessage(
                        administrator.Email!,
                        t.Get("email.system-announcement.subject", announcement.Title),
                        $"<p>{t.Get("email.common.greeting", WebUtility.HtmlEncode(administrator.DisplayName))}</p>"
                        + $"<p><strong>{encodedTitle}</strong></p><p>{encodedBody}</p>"
                        + $"<p>{t.Get("email.common.informational")}</p>")
                    {
                        ToName = administrator.DisplayName,
                        TextBody = $"{t.Get("email.common.greeting", administrator.DisplayName)}\n\n{announcement.Title}\n\n{announcement.Body}",
                        Reference = $"core.system-announcement:{announcement.Id:N}",
                        AutoGenerated = true,
                        Language = t.Language,
                    },
                    null,
                    now));
            }
        }

        return emails;
    }

    private async Task ValidateAsync(SystemAnnouncementContent content, CancellationToken cancellationToken)
    {
        Dictionary<string, SystemAnnouncementError> errors = content.Validate();
        if (content.ModuleKey is { } moduleKey && !KnownModule(moduleKey))
        {
            errors["moduleKey"] = SystemAnnouncementError.ModuleUnknown;
        }

        if (content.TargetTenantIds.Count > 0)
        {
            IReadOnlyList<Guid> ids = content.TargetTenantIds;
            if (await db.Tenants.AsNoTracking().CountAsync(t => ids.Contains(t.Id), cancellationToken) != ids.Count)
            {
                errors["targetTenantIds"] = SystemAnnouncementError.TargetsUnknown;
            }
        }

        Throw(errors);
    }

    /// <summary>Çekirdek hedef olamaz: her firmada açıktır, "bütün firmalar" seçilir.</summary>
    private bool KnownModule(string? moduleKey) =>
        moduleKey is not null && !ModuleCatalog.IsAlwaysEnabled(moduleKey) && catalog.Modules.Any(m => m.Key == moduleKey);

    private static void Throw(Dictionary<string, SystemAnnouncementError> errors)
    {
        if (errors.Count > 0)
        {
            throw new SystemAnnouncementException(SystemAnnouncementFailure.Invalid, errors);
        }
    }

    private static void CheckVersion(SystemAnnouncement announcement, int? version)
    {
        if (version is null)
        {
            Throw(new() { ["version"] = SystemAnnouncementError.VersionRequired });
        }

        if (announcement.Version != version)
        {
            throw new SystemAnnouncementException(SystemAnnouncementFailure.VersionConflict);
        }
    }

    private async Task<(SystemAnnouncement, List<SystemAnnouncementTarget>)> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        SystemAnnouncement announcement = await db.SystemAnnouncements.SingleOrDefaultAsync(a => a.Id == id, cancellationToken)
            ?? throw new SystemAnnouncementException(SystemAnnouncementFailure.NotFound);
        List<SystemAnnouncementTarget> targets = await db.SystemAnnouncementTargets.Where(t => t.AnnouncementId == id).ToListAsync(cancellationToken);
        return (announcement, targets);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new SystemAnnouncementException(SystemAnnouncementFailure.VersionConflict);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            // Aynı taslağa eşzamanlı iki güncelleme aynı hedefi eklediğinde de sonuç sürüm çakışmasıdır.
            throw new SystemAnnouncementException(SystemAnnouncementFailure.VersionConflict);
        }
    }

    private void Audit(Guid actingUserId, string action, SystemAnnouncement announcement, int targetCount, int? recipients = null)
    {
        JsonObject details = new()
        {
            ["id"] = announcement.Id.ToString(),
            ["title"] = announcement.Title,
            ["kind"] = announcement.Kind.ToString(),
            ["target"] = announcement.TargetKind.ToString(),
            ["module"] = announcement.ModuleKey,
            ["targetCount"] = targetCount,
            ["audience"] = announcement.Audience.ToString(),
            ["startsAt"] = announcement.StartsAt?.ToString("O"),
            ["endsAt"] = announcement.EndsAt?.ToString("O"),
            ["emailRecipients"] = recipients,
        };
        db.PlatformAuditLog.Add(new PlatformAuditEntry(actingUserId, action, null, null, details.ToJsonString(), Activity.Current?.TraceId.ToString()));
    }

    private static SystemAnnouncementDetail Detail(SystemAnnouncement announcement, IEnumerable<Guid> targets) => new(announcement, [.. targets]);
}
