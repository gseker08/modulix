using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Webhooks;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Webhooks;

/// <summary>Tek teslimin gönderimi: imza başlıkları, taşıyıcı ve sonucun teslim satırına yazılması (kaydetmez).</summary>
internal sealed class WebhookSender(IWebhookTransport transport, WebhookSecretProtector secrets, TimeProvider time, ILogger<WebhookSender> logger)
{
    public async Task SendAsync(WebhookEndpoint endpoint, WebhookDelivery delivery, int maxAttempts, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();

        // Kayıttan sonra kural değişmiş olabilir: adres her gönderimde yeniden doğrulanır.
        if (WebhookRules.ValidateUrl(endpoint.Url) is { } urlError)
        {
            delivery.RecordAttempt(null, urlError, now, maxAttempts: 1);
            return;
        }

        if (secrets.TryUnprotect(endpoint.ProtectedSecret) is not { } secret)
        {
            logger.LogWarning("Webhook sırrı çözülemedi (uç nokta {EndpointId}); uç noktanın yeniden oluşturulması gerekir.", endpoint.Id);
            delivery.RecordAttempt(null, "İmza sırrı çözülemedi; webhook'u silip yeniden oluşturun.", now, maxAttempts: 1);
            return;
        }

        long timestamp = now.ToUnixTimeSeconds();
        string messageId = delivery.EventId.ToString();
        Dictionary<string, string> headers = new(StringComparer.Ordinal)
        {
            ["webhook-id"] = messageId,
            ["webhook-timestamp"] = timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["webhook-signature"] = WebhookRules.Sign(secret, messageId, timestamp, delivery.Body),
            ["User-Agent"] = "Modulix-Webhooks/1",
        };

        (int? statusCode, string? error) = await transport.PostAsync(new Uri(endpoint.Url), headers, delivery.Body, cancellationToken);
        delivery.RecordAttempt(statusCode, error, time.GetUtcNow(), maxAttempts);
    }
}

/// <summary>
/// <c>core.webhooks</c> aboneliğinin yazdığı teslim satırları (ADR-0064): olayın türüne abone, etkin her uç nokta için bir satır; aynı olay aynı uç
/// noktaya ikinci kez açılmaz (yeniden teslim edilen olay). Olayın modülü firmada kapalıysa satır açılmaz.
/// </summary>
internal sealed class WebhookOutbox(ModulixDbContext db, ModuleCatalog modules, IModuleLicense license, TimeProvider time) : IWebhookOutbox
{
    public async Task EnqueueAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        if (modules.FindBusinessEvent(envelope.EventType) is not { } declared
            || !await license.AllowsAsync(envelope.TenantId, declared.ModuleKey, write: false, cancellationToken))
        {
            return;
        }

        List<WebhookEndpoint> endpoints = await db.WebhookEndpoints.AsNoTracking().Where(e => e.IsEnabled).ToListAsync(cancellationToken);
        List<Guid> targets = [.. endpoints.Where(e => e.Subscribes(envelope.EventType)).Select(e => e.Id)];
        if (targets.Count == 0)
        {
            return;
        }

        List<Guid> existing = await db.WebhookDeliveries.AsNoTracking()
            .Where(d => d.EventId == envelope.Id && targets.Contains(d.EndpointId)).Select(d => d.EndpointId).ToListAsync(cancellationToken);
        string body = WebhookRules.BuildBody(envelope);
        if (System.Text.Encoding.UTF8.GetByteCount(body) > WebhookRules.MaxBodyBytes)
        {
            body = WebhookRules.BuildBody(envelope with { Payload = new System.Text.Json.Nodes.JsonObject() }); // Sınırı aşan alanlar gönderilmez; alıcı kaydı API'den okur.
        }

        DateTimeOffset now = time.GetUtcNow();
        foreach (Guid endpointId in targets.Except(existing))
        {
            db.WebhookDeliveries.Add(WebhookDelivery.Create(endpointId, envelope.Id, envelope.EventType, envelope.SchemaVersion, body, isTest: false, now));
        }
    }
}

/// <summary>
/// Zamanı gelmiş teslimlerin gönderimi (<c>core.webhooks-dispatch</c> işi, tenant bağlamında). Uç nokta kapatıldıysa ya da olayın modülü firmada artık
/// kapalıysa teslim gönderilmeden kapatılır. Değişiklikleri zamanlayıcı kaydeder; kayıttan önce süreç durursa teslim yeniden gider (en az bir kez;
/// alıcı <c>webhook-id</c> ile tekilleştirir).
/// </summary>
internal sealed class WebhookDispatcher(
    ModulixDbContext db, ModuleCatalog modules, IModuleLicense license, ITenantContextAccessor tenantAccessor, TimeProvider time, WebhookSender sender)
    : IWebhookDispatcher
{
    public async Task<(int Sent, bool HasMore)> DispatchDueAsync(int batchSize, CancellationToken cancellationToken)
    {
        Guid tenantId = tenantAccessor.Current?.TenantId ?? throw new InvalidOperationException("Webhook teslimi tenant bağlamı olmadan çalışmaz.");
        DateTimeOffset now = time.GetUtcNow();
        List<WebhookDelivery> due = await db.WebhookDeliveries
            .Where(d => d.Status == WebhookDeliveryStatus.Pending && d.NextAttemptAt <= now)
            .OrderBy(d => d.NextAttemptAt).ThenBy(d => d.Id)
            .Take(batchSize + 1)
            .ToListAsync(cancellationToken);
        bool hasMore = due.Count > batchSize;
        due = [.. due.Take(batchSize)];
        if (due.Count == 0)
        {
            return (0, false);
        }

        List<Guid> endpointIds = [.. due.Select(d => d.EndpointId).Distinct()];
        Dictionary<Guid, WebhookEndpoint> endpoints = await db.WebhookEndpoints.AsNoTracking()
            .Where(e => endpointIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, cancellationToken);
        int sent = 0;
        foreach (WebhookDelivery delivery in due)
        {
            if (!endpoints.TryGetValue(delivery.EndpointId, out WebhookEndpoint? endpoint) || !endpoint.IsEnabled)
            {
                delivery.Cancel("Webhook kapatıldı.");
                continue;
            }

            if (!delivery.IsTest && (modules.FindBusinessEvent(delivery.EventType) is not { } declared
                || !await license.AllowsAsync(tenantId, declared.ModuleKey, write: false, cancellationToken)))
            {
                delivery.Cancel("Olayın modülü firmada kapalı.");
                continue;
            }

            await sender.SendAsync(endpoint, delivery, WebhookRules.MaxAttempts, cancellationToken);
            sent++;
        }

        return (sent, hasMore);
    }
}
