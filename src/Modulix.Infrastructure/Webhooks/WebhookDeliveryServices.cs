using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Core.Webhooks;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Webhooks;

/// <summary>Tek teslimin gönderimi: imza başlıkları, taşıyıcı ve sonucun teslim satırına yazılması (kaydetmez).</summary>
internal sealed class WebhookSender(IWebhookTransport transport, WebhookSecretProtector secrets, TimeProvider time, WebhookMetrics metrics, ILogger<WebhookSender> logger)
{
    public async Task SendAsync(WebhookEndpoint endpoint, WebhookDelivery delivery, int maxAttempts, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();

        // Kayıttan sonra kural değişmiş olabilir: adres her gönderimde yeniden doğrulanır.
        if (WebhookRules.ValidateUrl(endpoint.Url) is { } urlError)
        {
            delivery.RecordAttempt(null, urlError.Text, now, maxAttempts: 1);
            metrics.Attempted(delivery.Status, delivery.IsTest);
            return;
        }

        if (secrets.TryUnprotect(endpoint.ProtectedSecret) is not { } secret)
        {
            logger.LogWarning("Webhook sırrı çözülemedi (uç nokta {EndpointId}); uç noktanın yeniden oluşturulması gerekir.", endpoint.Id);
            delivery.RecordAttempt(null, "İmza sırrı çözülemedi; webhook'u silip yeniden oluşturun.", now, maxAttempts: 1);
            metrics.Attempted(delivery.Status, delivery.IsTest);
            return;
        }

        // Sır yenileme geçişi: eski sır süresi dolana kadar imzaya eklenir (alıcı ikisinden biriyle doğrular).
        List<string> signingSecrets = [secret];
        if (endpoint.ActivePreviousSecret(now) is { } previousProtected && secrets.TryUnprotect(previousProtected) is { } previous)
        {
            signingSecrets.Add(previous);
        }

        long timestamp = now.ToUnixTimeSeconds();
        string messageId = delivery.EventId.ToString();
        Dictionary<string, string> headers = new(StringComparer.Ordinal)
        {
            ["webhook-id"] = messageId,
            ["webhook-timestamp"] = timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["webhook-signature"] = WebhookRules.Sign(signingSecrets, messageId, timestamp, delivery.Body),
            ["User-Agent"] = "Modulix-Webhooks/1",
        };

        Uri target = new(endpoint.Url);
        long started = time.GetTimestamp();
        (int? statusCode, string? error) = await transport.PostAsync(target, headers, delivery.Body, cancellationToken);
        TimeSpan elapsed = time.GetElapsedTime(started);
        delivery.RecordAttempt(statusCode, error, time.GetUtcNow(), maxAttempts);
        metrics.Sent(elapsed, delivery.Status);
        metrics.Attempted(delivery.Status, delivery.IsTest);
    }
}

/// <summary>
/// <c>core.webhooks</c> aboneliğinin yazdığı teslim satırları (ADR-0064): olayın türüne abone, etkin her uç nokta için bir satır; aynı olay aynı uç
/// noktaya ikinci kez açılmaz (yeniden teslim edilen olay). Olayın modülü firmada kapalıysa satır açılmaz.
/// </summary>
internal sealed class WebhookOutbox(ModulixDbContext db, ModuleCatalog modules, IModuleLicense license, TimeProvider time, WebhookMetrics metrics) : IWebhookOutbox
{
    public async Task EnqueueAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        if (modules.FindBusinessEvent(envelope.EventType) is not { } declared
            || !await license.AllowsAsync(envelope.TenantId, declared.ModuleKey, write: false, cancellationToken))
        {
            return;
        }

        List<WebhookEndpoint> endpoints = await db.WebhookEndpoints.AsNoTracking().Where(e => e.IsEnabled).ToListAsync(cancellationToken);
        List<WebhookEndpoint> targets = [.. endpoints.Where(e => e.Subscribes(envelope.EventType))];
        if (targets.Count == 0)
        {
            return;
        }

        List<Guid> targetIds = [.. targets.Select(e => e.Id)];
        List<Guid> existing = await db.WebhookDeliveries.AsNoTracking()
            .Where(d => d.EventId == envelope.Id && targetIds.Contains(d.EndpointId)).Select(d => d.EndpointId).ToListAsync(cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        foreach (WebhookEndpoint endpoint in targets.Where(e => !existing.Contains(e.Id)))
        {
            // Gövde uç noktanın alan seçimiyle kurulur ve açılışta sabitlenir.
            string body = WebhookRules.BuildBody(envelope, endpoint.SelectedFields(envelope.EventType));
            if (System.Text.Encoding.UTF8.GetByteCount(body) > WebhookRules.MaxBodyBytes)
            {
                body = WebhookRules.BuildBody(envelope with { Payload = new System.Text.Json.Nodes.JsonObject() }); // Sınırı aşan alanlar gönderilmez; alıcı kaydı API'den okur.
            }

            db.WebhookDeliveries.Add(WebhookDelivery.Create(endpoint.Id, envelope.Id, envelope.EventType, envelope.SchemaVersion, body, isTest: false, now));
            metrics.Enqueued();
        }
    }
}

/// <summary>
/// Zamanı gelmiş teslimlerin gönderimi (<c>core.webhooks-dispatch</c> işi, tenant bağlamında). Uç nokta kapatıldıysa ya da olayın modülü firmada artık
/// kapalıysa teslim gönderilmeden kapatılır. Değişiklikleri zamanlayıcı kaydeder; kayıttan önce süreç durursa teslim yeniden gider (en az bir kez;
/// alıcı <c>webhook-id</c> ile tekilleştirir).
/// </summary>
internal sealed class WebhookDispatcher(
    ModulixDbContext db, ModuleCatalog modules, IModuleLicense license, ITenantContextAccessor tenantAccessor, TimeProvider time, WebhookSender sender,
    IAuditWriter audit, IEmailQueue emails, INotificationRecipients recipients, WebhookMetrics metrics, ILogger<WebhookDispatcher> logger)
    : IWebhookDispatcher
{
    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset doneBefore = now - WebhookRules.SucceededRetention;
        DateTimeOffset failedBefore = now - WebhookRules.FailedRetention;
        return await db.WebhookDeliveries
            .Where(d => ((d.Status == WebhookDeliveryStatus.Succeeded || d.Status == WebhookDeliveryStatus.Cancelled) && (d.LastAttemptAt ?? d.CreatedAt) < doneBefore)
                || (d.Status == WebhookDeliveryStatus.Failed && (d.LastAttemptAt ?? d.CreatedAt) < failedBefore))
            .ExecuteDeleteAsync(cancellationToken);
    }

    // Sistem kapattı: denetim kaydı (kaynak arka plan işi) ve uç noktayı son değiştiren kişiye e-posta (hâlâ etkin üyeyse).
    private async Task OnAutoDisabledAsync(Guid tenantId, WebhookEndpoint endpoint, CancellationToken cancellationToken)
    {
        logger.LogWarning("Webhook art arda {Failures} hatadan sonra kapatıldı (uç nokta {EndpointId}).", endpoint.ConsecutiveFailures, endpoint.Id);
        audit.Add(new AuditEntry(
            tenantId, Guid.Empty, CoreModule.AuditedEntityKeys.Webhook, endpoint.Id, AuditAction.Updated,
            RecordDiff.Compute(
                new JsonObject { ["name"] = endpoint.Name, ["isEnabled"] = true },
                new JsonObject { ["name"] = endpoint.Name, ["isEnabled"] = false, ["reason"] = $"Art arda {endpoint.ConsecutiveFailures} başarısız gönderim" }),
            ExecutionSource.BackgroundJob, CorrelationId: null));

        if (await recipients.FindAsync(endpoint.UpdatedBy, cancellationToken) is not { } recipient)
        {
            return;
        }

        string name = WebUtility.HtmlEncode(endpoint.Name);
        string? link = recipients.Link("yonetim/webhooklar");
        string html = $"<p>\"{name}\" webhook'u art arda {endpoint.ConsecutiveFailures} başarısız gönderimden sonra kapatıldı.</p>"
            + "<p>Alıcı adresi düzeldiğinde webhook'u yeniden etkinleştirebilir, başarısız teslimleri teslim geçmişinden yeniden gönderebilirsiniz.</p>"
            + (link is null ? string.Empty : $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">Webhook'ları aç</a></p>");
        try
        {
            emails.Enqueue(new EmailMessage(recipient.Email, $"Webhook kapatıldı: {endpoint.Name}", html)
            {
                ToName = recipient.DisplayName, Reference = $"core.webhook-disabled:{endpoint.Id}", AutoGenerated = true, Language = "tr",
            });
        }
        catch (ArgumentException ex)
        {
            logger.LogWarning(ex, "Webhook kapatma e-postası kuyruğa yazılamadı (uç nokta {EndpointId}).", endpoint.Id);
        }
    }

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
            await ReportBacklogAsync(tenantId, due, cancellationToken);
            return (0, false);
        }

        List<Guid> endpointIds = [.. due.Select(d => d.EndpointId).Distinct()];
        Dictionary<Guid, WebhookEndpoint> endpoints = await db.WebhookEndpoints
            .Where(e => endpointIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, cancellationToken);
        int sent = 0;
        foreach (WebhookDelivery delivery in due)
        {
            if (!endpoints.TryGetValue(delivery.EndpointId, out WebhookEndpoint? endpoint) || !endpoint.IsEnabled)
            {
                delivery.Cancel("Webhook kapatıldı.");
                metrics.Attempted(delivery.Status, delivery.IsTest);
                continue;
            }

            if (!delivery.IsTest && (modules.FindBusinessEvent(delivery.EventType) is not { } declared
                || !await license.AllowsAsync(tenantId, declared.ModuleKey, write: false, cancellationToken)))
            {
                delivery.Cancel("Olayın modülü firmada kapalı.");
                metrics.Attempted(delivery.Status, delivery.IsTest);
                continue;
            }

            await sender.SendAsync(endpoint, delivery, WebhookRules.MaxAttempts, cancellationToken);
            sent++;
            if (!delivery.IsTest && endpoint.RecordResult(delivery.Status == WebhookDeliveryStatus.Succeeded, time.GetUtcNow()))
            {
                metrics.AutoDisabled();
                await OnAutoDisabledAsync(tenantId, endpoint, cancellationToken);
            }
        }

        await ReportBacklogAsync(tenantId, due, cancellationToken);
        return (sent, hasMore);
    }

    // Bu turun sonuçları henüz kaydedilmedi (zamanlayıcı kaydeder): işlenenler veritabanından değil bellekten sayılır.
    private async Task ReportBacklogAsync(Guid tenantId, List<WebhookDelivery> due, CancellationToken cancellationToken)
    {
        try
        {
            List<Guid> dueIds = [.. due.Select(d => d.Id)];
            var rest = await db.WebhookDeliveries.AsNoTracking()
                .Where(d => d.Status == WebhookDeliveryStatus.Pending && !dueIds.Contains(d.Id))
                .GroupBy(d => 1)
                .Select(g => new { Count = g.LongCount(), Oldest = g.Min(d => d.CreatedAt) })
                .SingleOrDefaultAsync(cancellationToken);
            List<DateTimeOffset> kept = [.. due.Where(d => d.Status == WebhookDeliveryStatus.Pending).Select(d => d.CreatedAt)];
            long count = (rest?.Count ?? 0) + kept.Count;
            if (rest is not null)
            {
                kept.Add(rest.Oldest);
            }

            metrics.ReportBacklog(tenantId, count, kept.Count == 0 ? null : kept.Min());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Ölçüm yan iştir; hatası işi düşürmez ve gönderim sonuçlarının kaydını engellemez.
            logger.LogWarning(exception, "Bekleyen webhook teslimleri ölçülemedi (tenant {TenantId}).", tenantId);
        }
    }
}
