using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Lifecycle;

/// <summary>
/// Takvim eşitleme işi (ADR-0046): 5 dakikada bir, CRM modülü yazılabilir her tenant için aktiviteleri bağlı takvimlere yazar;
/// gelen yön açıksa takvimdeki değişikliği sahibin yetkisiyle aktiviteye döndürür.
/// Ayrıntı <see cref="CalendarSynchronizer"/>. Yapılandırma <c>Jobs:crm.calendar-sync</c>.
/// </summary>
internal sealed class CalendarSyncJob(CalendarSynchronizer synchronizer) : IModuleJob
{
    /// <summary>İşin anahtarı: yapılandırma, ölçüm adı ve kilit bu ada bağlıdır.</summary>
    public const string JobKey = "crm.calendar-sync";

    /// <summary>İşin sistem kimliği (<see cref="CalendarSyncJobAnchor"/> aboneliği).</summary>
    public const string Identity = "crm.calendar-sync";

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        return ResultOf(await synchronizer.RunAsync(context.TenantId, cancellationToken));
    }

    internal static ModuleJobResult ResultOf(CalendarSyncRun run)
    {
        int processed = run.Events + run.Disconnected + run.NeedsReconnect;
        string? summary = processed + run.Failed > 0
            ? $"{run.Events} takvim olayı yazıldı ya da silindi; {run.Disconnected} bağlantı kesildi, {run.NeedsReconnect} bağlantı yeniden bağlanma bekliyor, {run.Failed} bağlantıda hata var."
            : null;
        return new ModuleJobResult(summary, run) { ProcessedCount = processed, IsWarning = run.Failed > 0 };
    }
}

/// <summary>
/// Tur özeti: yazılan ya da silinen olay, üyeliği bittiği için kesilen, yeniden bağlanma isteyen ve hata alan bağlantı sayısı.
/// </summary>
public sealed record CalendarSyncRun(int Events, int Disconnected, int NeedsReconnect, int Failed);

/// <summary>"crm.calendar-sync" kimliğinin izin çapası: olay işlemez, yalnızca zamanlanmış işin izinlerini tanımlar.</summary>
internal sealed class CalendarSyncJobAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
