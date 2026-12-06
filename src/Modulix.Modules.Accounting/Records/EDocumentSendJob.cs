using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Accounting.Records;

namespace Modulix.Modules.Accounting.EDocuments;

/// <summary>Bir turun özeti (testler ve tanılama için).</summary>
public sealed record EDocumentSendRun(int Sent, int Advanced, int Failed, int Unknown);

/// <summary>
/// e-belge gönderim işi (ADR-0046, ADR-0065): host'taki tek zamanlayıcı, muhasebe modülü yazılabilir olan her tenant için çalıştırır. Kuyruktaki
/// belgeyi sağlayıcıya gönderir ve yoldaki belgelerin durumunu sorar. Durum değişiklikleri kayıt boru hattından geçer (audit, olay, sürüm).
/// <para>
/// Çift gönderime karşı: belge gönderilmeden önce "gönderiliyor" durumuna alınır. Sonucu belirsiz kalan (zaman aşımı, bağlantı hatası) gönderim
/// körlemesine yinelenmez; sonraki turda sağlayıcıya ETTN ile sorulur ve yalnızca sağlayıcı belgeyi tanımıyorsa yeniden kuyruğa alınır. Belirsiz
/// deneme sayısı <c>MaxAttempts</c>'e ulaşınca belge "hata" olur ve kullanıcının yeniden denemesini bekler.
/// </para>
/// Yapılandırma: <c>Jobs:accounting.e-documents:Enabled|IntervalSeconds|BusyIntervalSeconds|BatchSize|MaxAttempts</c>.
/// </summary>
internal sealed class EDocumentSendJob(
    IModuleData data, IRecordPipeline pipeline, InvoiceWorkflowGate gate, IEDocumentProviders providers, IFeatureAccess features) : IModuleJob
{
    public const string JobKey = "accounting.e-documents";

    public const string Identity = "accounting.e-document-sender";

    private const int DefaultBatchSize = 25;
    private const int DefaultMaxAttempts = 10;

    private sealed record Item(
        Guid Id, long Version, Guid CompanyId, string Status, string Kind, string? Scenario, Guid Ettn, string Number, string Provider, int Attempts,
        string? ReceiverTaxNumber, string? ReceiverAlias);

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        if (!await features.IsEntityOpenAsync(AccountingModule.Entities.EDocument, cancellationToken))
        {
            return ModuleJobResult.Nothing;
        }

        int batchSize = context.PositiveInt("BatchSize", DefaultBatchSize);
        int maxAttempts = context.PositiveInt("MaxAttempts", DefaultMaxAttempts);
        List<Item> items = await data.Set<EDocument>().AsNoTracking()
            .Where(d => d.Status == EDocument.Statuses.Queued || d.Status == EDocument.Statuses.Sending
                || d.Status == EDocument.Statuses.Sent || d.Status == EDocument.Statuses.Delivered)
            .OrderBy(d => d.UpdatedAt).ThenBy(d => d.Id).Take(batchSize)
            .Select(d => new Item(d.Id, d.Version, d.CompanyId, d.Status, d.Kind, d.Scenario, d.Ettn, d.Number, d.Provider, d.Attempts, d.ReceiverTaxNumber, d.ReceiverAlias))
            .ToListAsync(cancellationToken);
        if (items.Count == 0)
        {
            return ModuleJobResult.Nothing;
        }

        int sent = 0;
        int advanced = 0;
        int failed = 0;
        int unknown = 0;
        bool moreWork = items.Count == batchSize;
        foreach (Item item in items)
        {
            string outcome = await ProcessAsync(item, maxAttempts, cancellationToken);
            switch (outcome)
            {
                case EDocument.Statuses.Sent:
                    sent++;
                    moreWork = true;
                    break;
                case EDocument.Statuses.Failed or EDocument.Statuses.Rejected:
                    failed++;
                    break;
                case EDocument.Statuses.Sending or EDocument.Statuses.Queued:
                    unknown++;
                    moreWork = true;
                    break;
                case EDocument.Statuses.Delivered:
                    advanced++;
                    moreWork = true;
                    break;
                case EDocument.Statuses.Accepted or EDocument.Statuses.Cancelled:
                    advanced++;
                    break;
            }
        }

        EDocumentSendRun run = new(sent, advanced, failed, unknown);
        string? summary = sent + advanced + failed + unknown > 0
            ? $"e-Belge: {sent} gönderildi, {advanced} durum ilerledi, {failed} hata/ret, {unknown} sonucu bekleniyor."
            : null;
        return new ModuleJobResult(summary, run) { IsWarning = failed > 0, HasMoreWork = moreWork };
    }

    /// <summary>Belgeyi bir adım ilerletir; dönen değer belgenin yeni durumudur (değişmediyse boş).</summary>
    private async Task<string> ProcessAsync(Item item, int maxAttempts, CancellationToken cancellationToken)
    {
        if (providers.Find(item.Provider) is not { } provider)
        {
            return item.Status is EDocument.Statuses.Queued or EDocument.Statuses.Sending
                ? await MoveAsync(item.Id, item.Version, EDocument.Statuses.Failed, EDocumentMessages.ProviderUnknown.Text, null, cancellationToken) ?? string.Empty
                : string.Empty;
        }

        return item.Status == EDocument.Statuses.Queued
            ? await SendAsync(item, provider, maxAttempts, cancellationToken)
            : await RefreshAsync(item, provider, maxAttempts, cancellationToken);
    }

    private async Task<string> SendAsync(Item item, IEDocumentProvider provider, int maxAttempts, CancellationToken cancellationToken)
    {
        // Önce "gönderiliyor": bu adım yazılamazsa (başka tur ya da kullanıcı belgeyi değiştirdiyse) belge gönderilmez.
        RecordResult<RecordData> marked = await ApplyAsync(item.Id, item.Version, "accounting.e-document.sending", (document, _) =>
        {
            Require(document, EDocument.Statuses.Sending);
            document.MoveTo(EDocument.Statuses.Sending, null, null);
        }, cancellationToken);
        if (!marked.IsSuccess)
        {
            return string.Empty;
        }

        long version = marked.Value!.Version;
        var content = await data.Set<EDocument>().AsNoTracking().Where(d => d.Id == item.Id).Select(d => new { d.Xml }).SingleAsync(cancellationToken);
        var sender = await data.Set<EDocumentProfile>().AsNoTracking().Where(p => p.CompanyId == item.CompanyId)
            .Select(p => new { p.TaxNumber, p.SenderAlias }).SingleOrDefaultAsync(cancellationToken);
        if (sender is null)
        {
            return await MoveAsync(item.Id, version, EDocument.Statuses.Failed, EDocumentMessages.ProfileMissing.Text, null, cancellationToken) ?? string.Empty;
        }

        EDocumentSendResult result;
        try
        {
            result = await provider.SendAsync(
                new EDocumentSendRequest(
                    item.Ettn, item.Number, item.Kind, EDocumentRules.ProfileId(item.Kind, item.Scenario), content.Xml, sender.TaxNumber,
                    item.Kind == EDocument.Kinds.EInvoice ? sender.SenderAlias : null, item.ReceiverTaxNumber ?? string.Empty, item.ReceiverAlias),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return await UnknownAsync(item.Id, version, item.Attempts + 1, maxAttempts, exception.Message, cancellationToken);
        }

        if (!result.Accepted)
        {
            return await MoveAsync(item.Id, version, EDocument.Statuses.Failed, result.Error, null, cancellationToken) ?? string.Empty;
        }

        return await MoveAsync(item.Id, version, EDocument.Statuses.Sent, null, result.ProviderReference, cancellationToken) ?? string.Empty;
    }

    private async Task<string> RefreshAsync(Item item, IEDocumentProvider provider, int maxAttempts, CancellationToken cancellationToken)
    {
        bool sending = item.Status == EDocument.Statuses.Sending;
        EDocumentStatusResult status;
        try
        {
            status = await provider.GetStatusAsync(item.Ettn, item.Kind, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Yoldaki (gönderildi, GİB'e ulaştı) belgenin durumu öğrenilemediyse bir şey yazılmaz; sonraki tur yeniden sorar.
            return sending ? await UnknownAsync(item.Id, item.Version, item.Attempts + 1, maxAttempts, exception.Message, cancellationToken) : string.Empty;
        }

        string? target = status.State switch
        {
            // Sağlayıcı belgeyi tanımıyor: gönderim ulaşmamış, yeniden kuyruğa almak güvenlidir.
            EDocumentProviderState.NotFound => sending ? EDocument.Statuses.Queued : null,
            EDocumentProviderState.Received => EDocument.Statuses.Sent,
            EDocumentProviderState.Delivered => EDocument.Statuses.Delivered,
            EDocumentProviderState.Accepted => EDocument.Statuses.Accepted,
            EDocumentProviderState.Rejected => EDocument.Statuses.Rejected,
            EDocumentProviderState.Cancelled => EDocument.Statuses.Cancelled,
            _ => null,
        };
        if (target is null || target == item.Status || !EDocumentRules.CanMove(item.Status, target))
        {
            return string.Empty;
        }

        return await MoveAsync(item.Id, item.Version, target, status.Message, null, cancellationToken) ?? string.Empty;
    }

    /// <summary>Sonucu belirsiz deneme: sayaç artar; sınıra ulaşınca belge "hata" olur, ulaşmadıysa "gönderiliyor" kalır.</summary>
    private async Task<string> UnknownAsync(Guid id, long version, int attempts, int maxAttempts, string? error, CancellationToken cancellationToken)
    {
        bool giveUp = attempts >= maxAttempts;
        RecordResult<RecordData> result = await ApplyAsync(id, version, "accounting.e-document.unknown", (document, _) =>
        {
            document.Attempts = attempts;
            document.LastError = EDocument.Truncate(giveUp ? EDocumentMessages.ResultUnknown(attempts).Text : error);
            if (giveUp)
            {
                Require(document, EDocument.Statuses.Failed);
                document.MoveTo(EDocument.Statuses.Failed, document.LastError, null);
            }
        }, cancellationToken);
        return !result.IsSuccess ? string.Empty : giveUp ? EDocument.Statuses.Failed : EDocument.Statuses.Sending;
    }

    private async Task<string?> MoveAsync(Guid id, long version, string status, string? message, string? providerReference, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> result = await ApplyAsync(id, version, "accounting.e-document." + status, (document, _) =>
        {
            Require(document, status);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            switch (status)
            {
                case EDocument.Statuses.Sent:
                    document.SentAt ??= now;
                    document.ProviderReference = providerReference ?? document.ProviderReference;
                    document.Attempts = 0;
                    document.LastError = null;
                    break;
                case EDocument.Statuses.Delivered:
                    document.SentAt ??= now;
                    document.LastError = null;
                    break;
                case EDocument.Statuses.Accepted:
                    document.SentAt ??= now;
                    document.CompletedAt = now;
                    document.LastError = null;
                    break;
                case EDocument.Statuses.Rejected or EDocument.Statuses.Failed:
                    document.CompletedAt = status == EDocument.Statuses.Rejected ? now : null;
                    document.LastError = EDocument.Truncate(message);
                    break;
                case EDocument.Statuses.Cancelled:
                    document.CompletedAt = now;
                    document.CancelledAt = now;
                    break;
            }

            document.MoveTo(status, message, null);
        }, cancellationToken);
        return result.IsSuccess ? status : null;
    }

    private Task<RecordResult<RecordData>> ApplyAsync(
        Guid id, long version, string reason, Action<EDocument, AccountingStoreContext> change, CancellationToken cancellationToken) =>
        EDocumentTransitions.ApplyAsync(pipeline, gate, AccountingModule.Permissions.EDocumentsSend, id, version, reason, change, cancellationToken);

    private static void Require(EDocument document, string target)
    {
        if (!EDocumentRules.CanMove(document.Status, target))
        {
            throw new RecordConflictException(EDocumentMessages.InvalidTransition);
        }
    }
}
