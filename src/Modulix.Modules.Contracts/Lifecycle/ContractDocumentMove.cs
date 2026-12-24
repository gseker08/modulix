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
/// (önceki sürüm onu okur). Aynı iş eski imza dosyalarını ve taahhüt kanıtlarını da taşır: bunlar kullanıcı yüklemesidir, geriye dönük taranmaz ve
/// <c>NotScanned</c> yazılır; yükleme sınırını (<c>Storage:MaxFileBytes</c>) aşan satır taşınmaz, sayılır ve sütundan okunmayı sürdürür.
/// Taşınacak dosya kalmayınca iş boştur; iş geçicidir ve sütun düşürülürken kaldırılır. Salt okunur ya da kapalı modülde çalışmaz.
/// </summary>
internal sealed class ContractDocumentMove(
    ContractReader reader, IGeneratedModuleFiles files, ILegacyFileImport legacy, IFileLimits limits, ILogger<ContractDocumentMove> logger) : IModuleJob
{
    /// <summary>İşin anahtarı: yapılandırma (<c>Jobs:contracts.document-move</c>), ölçüm adı ve kilit bu ada bağlıdır.</summary>
    public const string JobKey = "contracts.document-move";

    /// <summary>İşin sistem kimliği (<see cref="ContractDocumentMoveAnchor"/> aboneliği).</summary>
    public const string Identity = "contracts.document-move";

    /// <summary>Bir turda tablo başına taşınan dosya sayısı (içerik belleğe alındığı için küçük tutulur: belgede en çok 10 × 32 MB).</summary>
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

        var (evidenceMoved, evidenceFailed, oversized) = await MoveEvidenceAsync(context, cancellationToken);

        var parts = new List<string>();
        if (moved + failed > 0)
        {
            parts.Add($"{moved} sözleşme belgesi dosya deposuna taşındı, {failed} belge taşınamadı.");
        }

        if (evidenceMoved + evidenceFailed > 0)
        {
            parts.Add($"{evidenceMoved} imza/taahhüt dosyası dosya deposuna taşındı, {evidenceFailed} dosya taşınamadı.");
        }

        if (oversized > 0)
        {
            parts.Add($"{oversized} imza/taahhüt dosyası yükleme sınırını aştığı için taşınmadı.");
        }

        return new ModuleJobResult(parts.Count > 0 ? string.Join(" ", parts) : null, new ContractDocumentMoveRun(moved, failed, evidenceMoved, evidenceFailed, oversized))
        {
            IsWarning = failed + evidenceFailed + oversized > 0,
            ProcessedCount = moved + evidenceMoved,
        };
    }

    /// <summary>Eski imza dosyaları ve taahhüt kanıtları (dosyanın sahibi sözleşmedir).</summary>
    private async Task<(int Moved, int Failed, int Oversized)> MoveEvidenceAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        var max = limits.MaxFileBytes;
        var moved = 0;
        var failed = 0;

        async Task MoveAsync(Guid rowId, Guid contractId, string fileName, string contentType, byte[] content, Action<Guid> apply)
        {
            if (content.Length == 0)
            {
                logger.LogWarning("Sözleşme dosyası {FileRowId} içeriği boş olduğu için taşınamadı (tenant {TenantId}).", rowId, context.TenantId);
                failed++;
                return;
            }

            try
            {
                var stored = await legacy.ImportAsync(new RecordRef(ContractsModule.Entities.Contract, contractId), fileName, contentType, content, cancellationToken);
                apply(stored.Id);
                moved++;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Satır taşınmamış kalır ve sonraki turda yeniden denenir; kalan dosyalar etkilenmez.
                logger.LogWarning(exception, "Sözleşme dosyası {FileRowId} dosya deposuna taşınamadı (tenant {TenantId}).", rowId, context.TenantId);
                failed++;
            }
        }

        foreach (var file in await reader.UnmovedSignatureFilesAsync(Batch, max, cancellationToken))
        {
            await MoveAsync(file.Id, file.ContractId, file.FileName, file.ContentType, file.Content, id =>
            {
                file.FileId = id;
                file.Touch();
            });
        }

        foreach (var file in await reader.UnmovedCommitmentFilesAsync(Batch, max, cancellationToken))
        {
            await MoveAsync(file.Id, file.ContractId, file.FileName, file.ContentType, file.Content, id =>
            {
                file.FileId = id;
                file.Touch();
            });
        }

        var oversized = await reader.OversizedSignatureFileCountAsync(max, cancellationToken) + await reader.OversizedCommitmentFileCountAsync(max, cancellationToken);
        if (oversized > 0)
        {
            logger.LogWarning(
                "{Count} imza/taahhüt dosyası yükleme sınırını ({MaxFileBytes} bayt) aştığı için taşınmadı; sütundan okunmayı sürdürür (tenant {TenantId}).", oversized, max, context.TenantId);
        }

        return (moved, failed, oversized);
    }
}

/// <summary>
/// Tur özeti: taşınan ve taşınamayan belge sayısı; imza/taahhüt dosyaları için taşınan, taşınamayan ve yükleme sınırını aştığı için atlanan sayısı.
/// </summary>
public sealed record ContractDocumentMoveRun(int Moved, int Failed, int EvidenceMoved, int EvidenceFailed, int EvidenceOversized);

/// <summary>"contracts.document-move" kimliğinin izin çapası: olay işlemez, yalnızca zamanlanmış işin izinlerini tanımlar.</summary>
internal sealed class ContractDocumentMoveAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
