using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Toplu silme geçmişinin süre temizliği (ADR-0072 uzantısı, dilim 3b): <see cref="BulkDeleteLimits.RetentionDays"/> günden eski çalışmalar (sonuç satırları
/// yabancı anahtar zinciriyle gider; çalışan iş ve Running çalışma hariç) ve çalışması kalmamış, bitmiş eski işler günde bir silinir. Sistem kimliğiyle
/// çalışır, salt sistem tablolarını temizler (kayıt boru hattına girmez, silinen kayıtların verisi zaten saklanmaz). Yapılandırma <c>Jobs:crm.bulk-delete-cleanup</c>.
/// </summary>
internal sealed class BulkDeleteHistoryCleanupJob(BulkDeleteHistoryCleaner cleaner) : IModuleJob
{
    public const string JobKey = "crm.bulk-delete-cleanup";

    public const string Identity = "crm.bulk-delete-cleanup";

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        BulkDeleteHistoryCleanupRun run = await cleaner.DeleteExpiredAsync(cancellationToken);
        string? summary = run.Runs + run.Jobs > 0 ? $"{run.Runs} eski toplu silme çalışması, {run.Jobs} eski iş silindi." : null;
        return new ModuleJobResult(summary, run);
    }
}

/// <summary>Tur özeti: silinen çalışma ve iş sayısı.</summary>
public sealed record BulkDeleteHistoryCleanupRun(int Runs, int Jobs);

internal sealed class BulkDeleteHistoryCleaner(IModuleData data, TimeProvider time)
{
    private static readonly string[] FinishedStatuses =
    [
        BulkDeleteJobStatus.Completed, BulkDeleteJobStatus.Stopped, BulkDeleteJobStatus.Cancelled, BulkDeleteJobStatus.Failed,
    ];

    public async Task<BulkDeleteHistoryCleanupRun> DeleteExpiredAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset limit = time.GetUtcNow().AddDays(-BulkDeleteLimits.RetentionDays);

        // Çalışan işin çalışmalarına ve Running satırlarına dokunulmaz.
        int runs = await data.Set<BulkDeleteRun>()
            .Where(r => r.Status != BulkDeleteRunStatus.Running && r.StartedAt < limit
                && !data.Set<BulkDeleteJob>().Any(j => j.Id == r.JobId && j.Status == BulkDeleteJobStatus.Running))
            .ExecuteDeleteAsync(cancellationToken);

        // Bitmiş, çalışması kalmamış ve son hareketi eski işler.
        int jobs = await data.Set<BulkDeleteJob>()
            .Where(j => FinishedStatuses.Contains(j.Status) && (j.LastRunAt ?? j.CreatedAt) < limit
                && !data.Set<BulkDeleteRun>().Any(r => r.JobId == j.Id))
            .ExecuteDeleteAsync(cancellationToken);
        return new BulkDeleteHistoryCleanupRun(runs, jobs);
    }
}
