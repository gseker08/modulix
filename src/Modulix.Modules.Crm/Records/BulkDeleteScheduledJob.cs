using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Zamanlı ve yinelenen toplu silme işlerini çalıştıran iş (ADR-0072 uzantısı, dilim 3b). Host zamanlayıcısı her tenant için dakikada bir (kuyruk doluyken
/// 5 sn) çağırır; iş yalnızca vakti gelmiş (<c>Scheduled</c> ve <c>NextRunAt &lt;= şimdi</c>) işleri, turda en çok <see cref="JobsPerTick"/> tanesini alır. Silme
/// <b>sistem kimliğiyle değil işin sahibinin yetkisiyle</b> yapılır (<see cref="IOwnerAuthorityScopes"/>, <c>AllowsOwnerAuthority</c>): her çalışmada sahibin
/// üyeliği, tenant erişimi, modül yazılabilirliği, çalıştırma izni ve türün silme izni yeniden denetlenir; biri yoksa iş kararlı bir neden koduyla durdurulur,
/// hiçbir şey silinmez ve sahibe e-posta gider. Sistem kimliği yalnızca iş ve çalışma satırlarını (bayat devralma, durdurma) yönetir; kayıt izni gerekmez.
/// Lisans salt okunur olduğunda iş yine çağrılır (<c>RequiresWritableModule</c> kapalı): işin sessizce takılı kalması yerine sahip yetkisi çağrısı
/// <c>module-not-writable</c> ile durdurur ve sahibe haber verir. Yapılandırma <c>Jobs:crm.bulk-delete</c> (<c>Enabled</c>, <c>IntervalSeconds</c>,
/// <c>BusyIntervalSeconds</c>, <c>BatchSize</c>).
/// </summary>
internal sealed class BulkDeleteScheduledJob(BulkDeleteScheduler scheduler) : IModuleJob
{
    public const string JobKey = "crm.bulk-delete";

    /// <summary>İşin sistem kimliği (<see cref="BulkDeleteJobAnchor"/> aboneliği).</summary>
    public const string Identity = "crm.bulk-delete";

    public Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken) => scheduler.RunAsync(cancellationToken);
}

/// <summary>Bir tur özeti: yapılanlar (yalnızca sayılar).</summary>
public sealed record BulkDeleteScheduledRun(int JobsRun, int Deleted, int Skipped, int Failed, int Stopped);

/// <summary>Zamanlayıcı tarafı mantığı (sistem kimliği): vakti gelen işleri bulur, sahibin yetkisiyle çalıştırır, durdurma ve e-posta yazar.</summary>
internal sealed class BulkDeleteScheduler(
    IModuleData data, IOwnerAuthorityScopes owners, BulkDeleteService service, BulkDeleteMail mail, TimeProvider time)
{
    public const int JobsPerTick = 3;

    public async Task<ModuleJobResult> RunAsync(CancellationToken cancellationToken)
    {
        int jobsRun = 0;
        int deleted = 0;
        int skipped = 0;
        int failed = 0;
        int stopped = 0;
        bool more = false;

        // Çalışanı ölmüş (15 dk canlılık işareti yok) çalışmalar tenant'ı kilitlemesin.
        foreach (Guid staleId in await service.ReapStaleRunsAsync(cancellationToken))
        {
            stopped++;
            await NotifyAsync(staleId, BulkDeleteRules.StopReasons.Stale, cancellationToken);
        }

        DateTimeOffset now = time.GetUtcNow();
        IQueryable<BulkDeleteJob> dueQuery = data.Set<BulkDeleteJob>().AsNoTracking()
            .Where(j => j.Status == BulkDeleteJobStatus.Scheduled && j.NextRunAt != null && j.NextRunAt <= now);
        List<BulkDeleteJob> due = await dueQuery.OrderBy(j => j.NextRunAt).Take(JobsPerTick).ToListAsync(cancellationToken);
        more = await dueQuery.CountAsync(cancellationToken) > due.Count;

        foreach (BulkDeleteJob job in due)
        {
            Guid jobId = job.Id;
            OwnerRunResult<BulkDeleteTickOutcome> result = await owners.RunAsAsync(
                CrmModule.ModuleKey, job.OwnerUserId,
                (services, token) => services.GetRequiredService<BulkDeleteService>().RunScheduledAsync(jobId, token),
                cancellationToken);

            if (result.Stopped is { } reason)
            {
                await StopAsync(jobId, BulkDeleteRules.StopReasons.Of(reason), cancellationToken);
                stopped++;
                continue;
            }

            BulkDeleteTickOutcome outcome = result.Value!;
            switch (outcome.Kind)
            {
                case BulkDeleteTickKind.Stopped:
                    await StopAsync(jobId, outcome.StopReason!, cancellationToken);
                    stopped++;
                    break;
                case BulkDeleteTickKind.Ran or BulkDeleteTickKind.Failed:
                    jobsRun++;
                    deleted += outcome.Deleted;
                    skipped += outcome.Skipped;
                    failed += outcome.Failed;
                    more |= outcome.Remaining > 0;

                    // Kalan işi sürerken (Scheduled, NextRunAt = şimdi) e-posta yok; yuva bitince ya da iş durduğunda/başarısız olduğunda sahibe haber verilir.
                    if (outcome.Remaining == 0 || outcome.Kind == BulkDeleteTickKind.Failed)
                    {
                        await NotifyAsync(jobId, outcome.StopReason, cancellationToken);
                    }

                    break;
            }
        }

        if (jobsRun + stopped == 0)
        {
            return new ModuleJobResult(null, new BulkDeleteScheduledRun(0, 0, 0, 0, 0)) { HasMoreWork = more };
        }

        string summary = $"{jobsRun} toplu silme işi çalıştı ({deleted} silindi, {skipped} atlandı, {failed} başarısız); {stopped} iş durduruldu.";
        return new ModuleJobResult(summary, new BulkDeleteScheduledRun(jobsRun, deleted, skipped, failed, stopped))
        {
            HasMoreWork = more,
            IsWarning = stopped > 0 || failed > 0,
        };
    }

    private async Task StopAsync(Guid jobId, string reason, CancellationToken cancellationToken)
    {
        if (await service.StopScheduledAsync(jobId, reason, cancellationToken))
        {
            await NotifyAsync(jobId, reason, cancellationToken);
        }
    }

    private async Task NotifyAsync(Guid jobId, string? reason, CancellationToken cancellationToken)
    {
        BulkDeleteJob? job = await data.Set<BulkDeleteJob>().AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId, cancellationToken);
        if (job is not null)
        {
            await mail.SendAsync(job, job.StopReason ?? reason, cancellationToken);
        }
    }
}
