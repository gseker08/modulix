using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Lifecycle;

/// <summary>
/// BCC temizlik işi (ADR-0046): saatte bir, CRM modülü yazılabilir her tenant için süresi dolan eşleşmeyen iletileri bağlarıyla birlikte siler,
/// 90 günü geçen iptal adresleri siler ve etkin olmayan (üyeliği biten ya da destek erişimine dönen) kullanıcıların etkin adreslerini kapatır.
/// İş sistem kimliğiyle çalışır; kayıt boru hattına girmeyen toplu işlemlerdir, işlem kaydı zamanlayıcıya aittir. Yapılandırma <c>Jobs:crm.email-bcc-cleanup</c>.
/// </summary>
internal sealed class EmailBccCleanupJob(EmailBccCleaner cleaner) : IModuleJob
{
    /// <summary>İşin anahtarı: yapılandırma, ölçüm adı ve kilit bu ada bağlıdır.</summary>
    public const string JobKey = "crm.email-bcc-cleanup";

    /// <summary>İşin sistem kimliği (<see cref="EmailBccCleanupJobAnchor"/> aboneliği).</summary>
    public const string Identity = "crm.email-bcc-cleanup";

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        EmailBccCleanupRun run = await cleaner.RunAsync(cancellationToken);
        string? summary = run.Messages + run.DeletedAddresses + run.RevokedAddresses > 0
            ? $"{run.Messages} eşleşmeyen e-posta, {run.DeletedAddresses} eski adres silindi; {run.RevokedAddresses} adres kapatıldı."
            : null;
        return new ModuleJobResult(summary, run);
    }
}

/// <summary>Tur özeti: silinen eşleşmeyen ileti, silinen eski adres ve kapatılan adres sayısı.</summary>
public sealed record EmailBccCleanupRun(int Messages, int DeletedAddresses, int RevokedAddresses);

/// <summary>"crm.email-bcc-cleanup" kimliğinin izin çapası: olay işlemez, yalnızca zamanlanmış işin izinlerini tanımlar.</summary>
internal sealed class EmailBccCleanupJobAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
