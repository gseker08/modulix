using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Orders.Records;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>
/// Eski teslim kanıtlarının taşınması (ADR-0040 K7): içeriği hâlâ satırda duran kanıtlar (<see cref="Domain.OrderDeliveryEvidence.FileId"/> boş) küçük
/// partilerle ortak dosya deposuna modüle ait dosya olarak kopyalanır ve satıra yalnızca dosya kimliği işlenir. Eski içerik sütununa, teslimat sürümüne ve
/// sipariş tarihçesine dokunulmaz. Kullanıcı yüklemesidir, geriye dönük taranmaz ve <c>NotScanned</c> yazılır; yükleme sınırını
/// (<c>Storage:MaxFileBytes</c>) aşan satır taşınmaz, sayılır ve sütundan okunmayı sürdürür. Taşınacak dosya kalmayınca iş boştur; iş geçicidir ve sütun
/// düşürülürken kaldırılır. Salt okunur ya da kapalı modülde çalışmaz.
/// </summary>
internal sealed class DeliveryEvidenceMove(
    OrderReader reader, ILegacyFileImport legacy, IFileLimits limits, ILogger<DeliveryEvidenceMove> logger) : IModuleJob
{
    /// <summary>İşin anahtarı: yapılandırma (<c>Jobs:orders.evidence-move</c>), ölçüm adı ve kilit bu ada bağlıdır.</summary>
    public const string JobKey = "orders.evidence-move";

    /// <summary>İşin sistem kimliği (<see cref="DeliveryEvidenceMoveAnchor"/> aboneliği).</summary>
    public const string Identity = "orders.evidence-move";

    /// <summary>Bir turda taşınan dosya sayısı (içerik belleğe alındığı için küçük tutulur).</summary>
    private const int Batch = 10;

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        var max = limits.MaxFileBytes;
        var moved = 0;
        var failed = 0;
        foreach (var evidence in await reader.UnmovedEvidenceAsync(Batch, max, cancellationToken))
        {
            if (evidence.Content.Length == 0)
            {
                // Boyutu olan ama içeriği boş satır taşınamaz; partide yer tuttuğu için görünür kılınır.
                logger.LogWarning("Teslim kanıtı {EvidenceId} içeriği boş olduğu için taşınamadı (tenant {TenantId}).", evidence.Id, context.TenantId);
                failed++;
                continue;
            }

            try
            {
                var stored = await legacy.ImportAsync(
                    new RecordRef(OrdersModule.Entities.Delivery, evidence.DeliveryId), evidence.FileName, evidence.ContentType, evidence.Content, cancellationToken);
                evidence.FileId = stored.Id;
                evidence.Touch();
                moved++;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Satır taşınmamış kalır ve sonraki turda yeniden denenir; kalan dosyalar etkilenmez.
                logger.LogWarning(exception, "Teslim kanıtı {EvidenceId} dosya deposuna taşınamadı (tenant {TenantId}).", evidence.Id, context.TenantId);
                failed++;
            }
        }

        var oversized = await reader.OversizedEvidenceCountAsync(max, cancellationToken);
        if (oversized > 0)
        {
            logger.LogWarning(
                "{Count} teslim kanıtı yükleme sınırını ({MaxFileBytes} bayt) aştığı için taşınmadı; sütundan okunmayı sürdürür (tenant {TenantId}).", oversized, max, context.TenantId);
        }

        var parts = new List<string>();
        if (moved + failed > 0)
        {
            parts.Add($"{moved} teslim kanıtı dosya deposuna taşındı, {failed} kanıt taşınamadı.");
        }

        if (oversized > 0)
        {
            parts.Add($"{oversized} teslim kanıtı yükleme sınırını aştığı için taşınmadı.");
        }

        return new ModuleJobResult(parts.Count > 0 ? string.Join(" ", parts) : null, new DeliveryEvidenceMoveRun(moved, failed, oversized))
        {
            IsWarning = failed + oversized > 0,
            ProcessedCount = moved,
        };
    }
}

/// <summary>Tur özeti: taşınan, taşınamayan ve yükleme sınırını aştığı için atlanan teslim kanıtı sayısı.</summary>
public sealed record DeliveryEvidenceMoveRun(int Moved, int Failed, int Oversized);

/// <summary>"orders.evidence-move" kimliğinin izin çapası: olay işlemez, yalnızca zamanlanmış işin izinlerini tanımlar.</summary>
internal sealed class DeliveryEvidenceMoveAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
