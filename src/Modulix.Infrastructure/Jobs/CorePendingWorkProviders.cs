using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Imports;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Jobs;

/// <summary>
/// E-posta kuyruğunun bekleyen ve hatalı iletileri (sistem işleri ekranı, salt okunur). Kuyruk platform tablosudur (RLS dışı): firma süzgeci açık
/// yazılır. Alıcı, konu ya da gövde dönmez; yalnızca sayı ve en eski zaman.
/// </summary>
internal sealed class EmailQueuePendingProvider(ModulixDbContext db, ITenantContextAccessor tenantAccessor, TimeProvider time) : IPendingWorkProvider
{
    /// <summary>Hatalı iletiler yalnızca bu kadar gün geriye kadar sayılır.</summary>
    private const int FailedDays = 7;

    public string ModuleKey => "core";

    public async Task<IReadOnlyList<PendingWorkItem>> ListAsync(CancellationToken cancellationToken)
    {
        if (tenantAccessor.Current is not { } tenant)
        {
            return [];
        }

        DateTimeOffset since = time.GetUtcNow().AddDays(-FailedDays);
        IQueryable<QueuedEmail> mails = db.EmailMessages.AsNoTracking().Where(e => e.TenantId == tenant.TenantId);

        IQueryable<QueuedEmail> pending = mails.Where(e => e.Status == EmailStatus.Pending);
        int pendingCount = await pending.CountAsync(cancellationToken);
        DateTimeOffset? pendingOldest = pendingCount == 0 ? null : await pending.MinAsync(e => (DateTimeOffset?)e.CreatedAt, cancellationToken);

        IQueryable<QueuedEmail> failed = mails.Where(e => e.Status == EmailStatus.Failed && e.CreatedAt > since);
        int failedCount = await failed.CountAsync(cancellationToken);
        DateTimeOffset? failedOldest = failedCount == 0 ? null : await failed.MinAsync(e => (DateTimeOffset?)e.CreatedAt, cancellationToken);

        List<PendingWorkItem> items = [];
        if (pendingCount > 0)
        {
            items.Add(new PendingWorkItem("core.email-queue", "sysjobs.pending.core.email-queue", pendingCount, pendingOldest, PendingWorkStates.Queued, "/yonetim/eposta"));
        }

        if (failedCount > 0)
        {
            items.Add(new PendingWorkItem("core.email-failed", "sysjobs.pending.core.email-failed", failedCount, failedOldest, PendingWorkStates.Failed, "/yonetim/eposta"));
        }

        return items;
    }
}

/// <summary>Bekleyen ve çalışan içe aktarmalar (sistem işleri ekranı, salt okunur): yalnızca sayı ve en eski zaman. Firma süzgeci query filter ve RLS ile de uygulanır.</summary>
internal sealed class ImportPendingProvider(ModulixDbContext db, ITenantContextAccessor tenantAccessor) : IPendingWorkProvider
{
    public string ModuleKey => "core";

    public async Task<IReadOnlyList<PendingWorkItem>> ListAsync(CancellationToken cancellationToken)
    {
        if (tenantAccessor.Current is not { } tenant)
        {
            return [];
        }

        IQueryable<ImportRun> runs = db.ImportRuns.AsNoTracking().Where(r => r.TenantId == tenant.TenantId);
        List<PendingWorkItem> items = [];
        foreach ((ImportRunStatus status, string key, string state) in new[]
        {
            (ImportRunStatus.Pending, "core.import-queued", PendingWorkStates.Queued),
            (ImportRunStatus.Running, "core.import-running", PendingWorkStates.Running),
        })
        {
            IQueryable<ImportRun> set = runs.Where(r => r.Status == status);
            int count = await set.CountAsync(cancellationToken);
            if (count > 0)
            {
                DateTimeOffset? oldest = await set.MinAsync(r => (DateTimeOffset?)r.CreatedAt, cancellationToken);
                items.Add(new PendingWorkItem(key, $"sysjobs.pending.{key}", count, oldest, state, "/yonetim/gunlukler/ice-aktarmalar"));
            }
        }

        return items;
    }
}
