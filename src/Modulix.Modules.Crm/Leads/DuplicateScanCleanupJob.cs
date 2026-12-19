using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Leads;

/// <summary>
/// Toplu mükerrer taraması sonuçlarının temizliği (ADR-0013 eki, dilim 2): <see cref="DuplicateScanLimits.RetentionDays"/> günden eski taramalar
/// (grupları yabancı anahtar zinciriyle birlikte) günde bir silinir. İş sistem kimliğiyle çalışır, kullanıcı taraması yapmaz; salt sistem
/// tablosunu temizlediği için kayıt boru hattına girmez. "Mükerrer değil" işaretleri silinmez (kalıcı karardır). Yapılandırma <c>Jobs:crm.duplicate-scan-cleanup</c>.
/// </summary>
internal sealed class DuplicateScanCleanupJob(DuplicateScanCleaner cleaner) : IModuleJob
{
    /// <summary>İşin anahtarı: yapılandırma, ölçüm adı ve kilit bu ada bağlıdır.</summary>
    public const string JobKey = "crm.duplicate-scan-cleanup";

    /// <summary>İşin sistem kimliği (<see cref="DuplicateScanCleanupJobAnchor"/> aboneliği).</summary>
    public const string Identity = "crm.duplicate-scan-cleanup";

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        int deleted = await cleaner.DeleteExpiredAsync(cancellationToken);
        string? summary = deleted > 0 ? $"{deleted} eski mükerrer taraması silindi." : null;
        return new ModuleJobResult(summary, new DuplicateScanCleanupRun(deleted));
    }
}

/// <summary>Tur özeti: silinen tarama sayısı.</summary>
public sealed record DuplicateScanCleanupRun(int Deleted);

/// <summary>"crm.duplicate-scan-cleanup" kimliğinin izin çapası: olay işlemez, yalnızca zamanlanmış işin izinlerini tanımlar.</summary>
internal sealed class DuplicateScanCleanupJobAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
