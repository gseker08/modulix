using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// CRM'in bekleyen işleri (sistem işleri ekranı, salt okunur): zamanlı toplu silme işleri (vakti geçmiş olanlar gecikmiş sayılır), çalışan toplu silme
/// çalışması ve çalışan mükerrer taraması. Yalnızca sayı ve zaman döner; kayıt verisi, iş adı ya da kimlik dönmez. Durdurma ve iptal ilgili ekranda
/// kendi izniyle yapılır.
/// </summary>
internal sealed class BulkDeletePendingProvider(IModuleData data, TimeProvider time) : IPendingWorkProvider
{
    private const string DataPath = "/yonetim/veri";

    public string ModuleKey => CrmModule.ModuleKey;

    public async Task<IReadOnlyList<PendingWorkItem>> ListAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        List<PendingWorkItem> items = [];

        IQueryable<BulkDeleteJob> scheduled = data.Set<BulkDeleteJob>().AsNoTracking().Where(j => j.Status == BulkDeleteJobStatus.Scheduled);
        int overdue = await scheduled.CountAsync(j => j.NextRunAt != null && j.NextRunAt <= now, cancellationToken);
        DateTimeOffset? overdueOldest = overdue == 0
            ? null
            : await scheduled.Where(j => j.NextRunAt != null && j.NextRunAt <= now).MinAsync(j => j.NextRunAt, cancellationToken);
        int future = await scheduled.CountAsync(j => j.NextRunAt == null || j.NextRunAt > now, cancellationToken);
        DateTimeOffset? futureOldest = future == 0
            ? null
            : await scheduled.Where(j => j.NextRunAt != null && j.NextRunAt > now).MinAsync(j => j.NextRunAt, cancellationToken);
        items.Add(new PendingWorkItem("crm.bulk-delete.overdue", "sysjobs.pending.crm.bulk-delete.overdue", overdue, overdueOldest, PendingWorkStates.Overdue, DataPath));
        items.Add(new PendingWorkItem("crm.bulk-delete.scheduled", "sysjobs.pending.crm.bulk-delete.scheduled", future, futureOldest, PendingWorkStates.Scheduled, DataPath));

        IQueryable<BulkDeleteRun> running = data.Set<BulkDeleteRun>().AsNoTracking().Where(r => r.Status == BulkDeleteRunStatus.Running);
        int runningCount = await running.CountAsync(cancellationToken);
        DateTimeOffset? runningOldest = runningCount == 0 ? null : await running.MinAsync(r => (DateTimeOffset?)r.StartedAt, cancellationToken);
        items.Add(new PendingWorkItem("crm.bulk-delete.running", "sysjobs.pending.crm.bulk-delete.running", runningCount, runningOldest, PendingWorkStates.Running, DataPath));

        // 10 dakikadan eski Running tarama zaman aşımına uğramış sayılır (tarama hizmetiyle aynı kural): çalışıyor gösterilmez.
        DateTimeOffset scanSince = now - DuplicateScanLimits.RunningTimeout;
        IQueryable<DuplicateScan> scans = data.Set<DuplicateScan>().AsNoTracking()
            .Where(s => s.Status == DuplicateScanStatus.Running && s.StartedAt > scanSince);
        int scanCount = await scans.CountAsync(cancellationToken);
        DateTimeOffset? scanOldest = scanCount == 0 ? null : await scans.MinAsync(s => (DateTimeOffset?)s.StartedAt, cancellationToken);
        items.Add(new PendingWorkItem("crm.duplicate-scan.running", "sysjobs.pending.crm.duplicate-scan.running", scanCount, scanOldest, PendingWorkStates.Running, DataPath));

        return [.. items.Where(i => i.Count > 0)];
    }
}
