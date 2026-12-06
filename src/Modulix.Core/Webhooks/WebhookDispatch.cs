using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;

namespace Modulix.Core.Webhooks;

/// <summary>Olayı, ona abone uç noktalar için teslim satırlarına çoğaltır (çalışan işleme ekler; kaydetmeyi olay dağıtıcısı yapar).</summary>
public interface IWebhookOutbox
{
    Task EnqueueAsync(EventEnvelope envelope, CancellationToken cancellationToken);
}

/// <summary>Zamanı gelmiş teslimleri gönderir ve sonucu yazar (kaydetmeyi zamanlayıcı yapar).</summary>
public interface IWebhookDispatcher
{
    /// <returns>Gönderilen teslim sayısı ve sırada iş kalıp kalmadığı.</returns>
    Task<(int Sent, bool HasMore)> DispatchDueAsync(int batchSize, CancellationToken cancellationToken);

    /// <summary>Saklama süresi dolmuş teslimleri siler (başarılı ve iptal 7 gün, başarısız 30 gün).</summary>
    /// <returns>Silinen satır sayısı.</returns>
    Task<int> PurgeExpiredAsync(CancellationToken cancellationToken);
}

/// <summary>Tek HTTP POST'u. Varsayılan uygulama iç ağ engelini bağlantı anında uygular; testler yerine sahte taşıyıcı koyar.</summary>
public interface IWebhookTransport
{
    /// <returns>Yanıt kodu (yanıt alındıysa) ve hata (kişisel veri ve yanıt gövdesi içermez).</returns>
    Task<(int? StatusCode, string? Error)> PostAsync(Uri url, IReadOnlyDictionary<string, string> headers, string body, CancellationToken cancellationToken);
}

/// <summary>
/// <c>core.webhooks</c> aboneliği (ADR-0064): iş olayını, olayla aynı işlemde abone uç noktaların teslim satırlarına çevirir. HTTP burada yapılmaz.
/// Abonelik izin bildirmez: hassas alanların değeri dışarı gitmez, adları <c>hiddenFields</c>'ta kalır.
/// </summary>
public sealed class WebhookSubscriber(IWebhookOutbox outbox) : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => outbox.EnqueueAsync(envelope, cancellationToken);
}

/// <summary>
/// <c>core.webhooks-dispatch</c> işi: tenant'ın zamanı gelmiş teslimlerini gönderir. Kuyruk işidir; parti dolarsa bir sonraki tur kısa aralıkla
/// başlar. Ayar: <c>Jobs:core.webhooks-dispatch:BatchSize</c> (varsayılan 20).
/// </summary>
public sealed class WebhookDispatchJob(IWebhookDispatcher dispatcher) : IModuleJob
{
    public const string JobKey = "core.webhooks-dispatch";

    /// <summary>İşin sistem kimliği (izin taşımaz).</summary>
    public const string Identity = "core.webhooks-dispatch";

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        (int sent, bool hasMore) = await dispatcher.DispatchDueAsync(context.PositiveInt("BatchSize", 20), cancellationToken);
        int purged = await dispatcher.PurgeExpiredAsync(cancellationToken);
        return sent == 0 && purged == 0
            ? ModuleJobResult.Nothing
            : new ModuleJobResult($"{sent} webhook teslimi denendi, {purged} eski teslim silindi.", sent) { HasMoreWork = hasMore };
    }
}

/// <summary>Teslim işinin sistem kimliği için abonelik çapası; olay işlemez.</summary>
public sealed class WebhookDispatchAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
