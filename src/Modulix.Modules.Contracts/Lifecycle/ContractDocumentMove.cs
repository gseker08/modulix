using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Contracts.Records;

namespace Modulix.Modules.Contracts.Lifecycle;

/// <summary>
/// Eski sözleşme belgelerinin taşınması (ADR-0040 K7): içeriği hâlâ satırda duran belgeler (<see cref="Domain.ContractDocument.FileId"/> boş) küçük
/// partilerle ortak dosya deposuna modüle ait dosya olarak kopyalanır ve satıra yalnızca dosya kimliği işlenir. Eski içerik sütununa dokunulmaz
/// (önceki sürüm onu okur). Taşınacak belge kalmayınca iş boştur; iş geçicidir ve sütun düşürülürken kaldırılır. Salt okunur ya da kapalı modülde çalışmaz.
/// </summary>
internal sealed class ContractDocumentMove(ContractReader reader, IGeneratedModuleFiles files, ILogger<ContractDocumentMove> logger) : IModuleJob
{
    /// <summary>İşin anahtarı: yapılandırma (<c>Jobs:contracts.document-move</c>), ölçüm adı ve kilit bu ada bağlıdır.</summary>
    public const string JobKey = "contracts.document-move";

    /// <summary>İşin sistem kimliği (<see cref="ContractDocumentMoveAnchor"/> aboneliği).</summary>
    public const string Identity = "contracts.document-move";

    /// <summary>Bir turda taşınan belge sayısı (içerik belleğe alındığı için küçük tutulur: en çok 10 × 32 MB).</summary>
    private const int Batch = 10;

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        var pending = await reader.UnmovedDocumentsAsync(Batch, cancellationToken);
        var moved = 0;
        var failed = 0;
        foreach (var document in pending)
        {
            if (document.Content.Length == 0)
            {
                // Boyutu olan ama içeriği boş satır taşınamaz; partide yer tuttuğu için görünür kılınır.
                logger.LogWarning("Sözleşme belgesi {DocumentId} içeriği boş olduğu için taşınamadı (tenant {TenantId}).", document.Id, context.TenantId);
                failed++;
                continue;
            }

            try
            {
                var stored = await files.AddGeneratedAsync(
                    new RecordRef(ContractsModule.Entities.Contract, document.ContractId), document.FileName, document.ContentType, document.Content, cancellationToken);
                document.FileId = stored.Id;
                document.Touch();
                moved++;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Satır taşınmamış kalır ve sonraki turda yeniden denenir; kalan belgeler etkilenmez.
                logger.LogWarning(exception, "Sözleşme belgesi {DocumentId} dosya deposuna taşınamadı (tenant {TenantId}).", document.Id, context.TenantId);
                failed++;
            }
        }

        var summary = moved + failed > 0 ? $"{moved} sözleşme belgesi dosya deposuna taşındı, {failed} belge taşınamadı." : null;
        return new ModuleJobResult(summary, new ContractDocumentMoveRun(moved, failed)) { IsWarning = failed > 0, ProcessedCount = moved };
    }
}

/// <summary>Tur özeti: taşınan ve taşınamayan belge sayısı.</summary>
public sealed record ContractDocumentMoveRun(int Moved, int Failed);

/// <summary>"contracts.document-move" kimliğinin izin çapası: olay işlemez, yalnızca zamanlanmış işin izinlerini tanımlar.</summary>
internal sealed class ContractDocumentMoveAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
