using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Quotes;

/// <summary>
/// Eski teklif PDF'lerinin taşınması (ADR-0040 K7): içeriği hâlâ satırda duran belgeler (<see cref="QuoteDocument.FileId"/> boş) küçük partilerle ortak
/// dosya deposuna modüle ait dosya olarak kopyalanır ve satıra yalnızca dosya kimliği işlenir. Eski içerik sütununa dokunulmaz (önceki sürüm onu okur).
/// Taşınacak belge kalmayınca iş boştur; iş geçicidir ve sütun düşürülürken kaldırılır. Salt okunur ya da kapalı modülde çalışmaz.
/// </summary>
internal sealed class QuoteDocumentMove(QuoteReader reader, IGeneratedModuleFiles files, ILogger<QuoteDocumentMove> logger) : IModuleJob
{
    /// <summary>İşin anahtarı: yapılandırma (<c>Jobs:crm.quote-document-move</c>), ölçüm adı ve kilit bu ada bağlıdır.</summary>
    public const string JobKey = "crm.quote-document-move";

    /// <summary>İşin sistem kimliği (<see cref="QuoteDocumentMoveAnchor"/> aboneliği).</summary>
    public const string Identity = "crm.quote-document-move";

    /// <summary>Bir turda taşınan belge sayısı (içerik belleğe alındığı için küçük tutulur: en çok 10 × 8 MB).</summary>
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
                logger.LogWarning("Teklif belgesi {DocumentId} içeriği boş olduğu için taşınamadı (tenant {TenantId}).", document.Id, context.TenantId);
                failed++;
                continue;
            }

            try
            {
                var stored = await files.AddGeneratedAsync(
                    new RecordRef(CrmModule.Entities.Quote, document.QuoteId), document.FileName, document.ContentType, document.Content, cancellationToken);
                document.FileId = stored.Id;
                document.Touch();
                moved++;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Satır taşınmamış kalır ve sonraki turda yeniden denenir; kalan belgeler etkilenmez.
                logger.LogWarning(exception, "Teklif belgesi {DocumentId} dosya deposuna taşınamadı (tenant {TenantId}).", document.Id, context.TenantId);
                failed++;
            }
        }

        var summary = moved + failed > 0 ? $"{moved} teklif belgesi dosya deposuna taşındı, {failed} belge taşınamadı." : null;
        return new ModuleJobResult(summary, new QuoteDocumentMoveRun(moved, failed)) { IsWarning = failed > 0, ProcessedCount = moved };
    }
}

/// <summary>Tur özeti: taşınan ve taşınamayan belge sayısı.</summary>
public sealed record QuoteDocumentMoveRun(int Moved, int Failed);

/// <summary>"crm.quote-document-move" kimliğinin izin çapası: olay işlemez, yalnızca zamanlanmış işin izinlerini tanımlar.</summary>
internal sealed class QuoteDocumentMoveAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
