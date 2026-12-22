using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;

namespace Modulix.Core.Jobs;

/// <summary>
/// <c>core.job-history-cleanup</c> işi: tenant'ın 30 günden eski iş çalışma geçmişi satırlarını siler. Günde bir çalışır; duraklatılamaz
/// (<see cref="ModuleJobDefinition.NotPausable"/>), çünkü duraklatılırsa kendini temizleyemez. Ayar: <c>Jobs:core.job-history-cleanup:BatchSize</c> (varsayılan 1000).
/// </summary>
public sealed class JobHistoryCleanupJob(IJobHistoryStore store, TimeProvider time) : IModuleJob
{
    public const string JobKey = "core.job-history-cleanup";

    /// <summary>İşin sistem kimliği (izin taşımaz).</summary>
    public const string Identity = "core.job-history-cleanup";

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        int deleted = await store.CleanupAsync(time.GetUtcNow() - JobHistoryRules.Retention, context.PositiveInt("BatchSize", 1000), cancellationToken);
        return deleted == 0 ? ModuleJobResult.Nothing : new ModuleJobResult($"{deleted} eski iş geçmişi satırı silindi.", deleted) { ProcessedCount = deleted };
    }
}

/// <summary>Geçmiş temizleme işinin sistem kimliği için abonelik çapası; olay işlemez.</summary>
public sealed class JobHistoryCleanupAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
