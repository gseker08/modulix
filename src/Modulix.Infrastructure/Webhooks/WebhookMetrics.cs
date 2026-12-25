using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Modulix.Core.Webhooks;

namespace Modulix.Infrastructure.Webhooks;

/// <summary>
/// "Modulix.Webhooks" ölçümleri (ADR-0064): teslim denemeleri ve sonucu, HTTP gönderim süresi, otomatik kapatılan uç nokta ve açılan teslim
/// satırı sayısı; ayrıca bekleyen teslim sayısı ve en eskisinin yaşı. Etiketler yalnızca sonuç (<c>outcome</c>) ve test işaretidir (<c>test</c>);
/// bekleyen ölçerleri etiketsizdir; tenant, uç nokta, adres, olay ya da gövde yoktur. Ölçüm dinleyicisinin hatası teslimi bozmasın diye yazımlar korumalıdır.
/// </summary>
public sealed class WebhookMetrics
{
    public const string MeterName = "Modulix.Webhooks";

    /// <summary>Bu süre boyunca yenilenmeyen tenant bildirimi (askıya alınan, silinen) ölçümden düşer.</summary>
    private static readonly TimeSpan BacklogExpiry = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<Guid, Backlog> backlogs = new();
    private readonly TimeProvider time;
    private readonly Counter<long> attempts;
    private readonly Histogram<double> duration;
    private readonly Counter<long> autoDisabled;
    private readonly Counter<long> enqueued;

    public WebhookMetrics(IMeterFactory meters, TimeProvider time)
    {
        this.time = time;
        Meter meter = meters.Create(MeterName);
        attempts = meter.CreateCounter<long>("modulix.webhooks.deliveries.attempts", description: "Teslim denemeleri ve iptaller (sonuca göre).");
        duration = meter.CreateHistogram<double>("modulix.webhooks.delivery.duration", "s", "HTTP gönderiminin süresi.");
        autoDisabled = meter.CreateCounter<long>("modulix.webhooks.endpoints.auto_disabled", description: "Ardışık hata nedeniyle kapatılan uç nokta sayısı.");
        enqueued = meter.CreateCounter<long>("modulix.webhooks.deliveries.enqueued", description: "Olaydan açılan teslim satırı sayısı.");
        meter.CreateObservableGauge("modulix.webhooks.deliveries.pending", PendingCount, description: "Gönderilmeyi bekleyen teslim sayısı.");
        meter.CreateObservableGauge("modulix.webhooks.deliveries.pending.age", PendingAge, "s", "En eski bekleyen teslimin yaşı.");
    }

    /// <summary>
    /// Tenant'ın bekleyen teslimleri (teslim işi kendi bağlamında ölçer). Ölçerler bütün tenant'ların toplamını ve en büyük yaşı verir;
    /// tenant kimliği yalnızca bellekteki anahtardır, ölçüme yazılmaz.
    /// </summary>
    public void ReportBacklog(Guid tenantId, long count, DateTimeOffset? oldest)
    {
        if (count == 0 || oldest is not { } since)
        {
            backlogs.TryRemove(tenantId, out _);
            return;
        }

        backlogs[tenantId] = new Backlog(count, since, time.GetUtcNow());
    }

    /// <summary>Deneme ya da iptal sonrasında teslimin durumundan sayar.</summary>
    public void Attempted(WebhookDeliveryStatus status, bool isTest) => Safely(() =>
        attempts.Add(1, new KeyValuePair<string, object?>("outcome", Outcome(status)), new KeyValuePair<string, object?>("test", isTest)));

    /// <summary>Taşıyıcıya giden gönderimin süresi.</summary>
    public void Sent(TimeSpan elapsed, WebhookDeliveryStatus status) => Safely(() =>
        duration.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>("outcome", Outcome(status))));

    public void AutoDisabled() => Safely(() => autoDisabled.Add(1));

    public void Enqueued() => Safely(() => enqueued.Add(1));

    private long PendingCount() => LiveBacklogs().Sum(b => b.Count);

    // Yaş gözlem anında hesaplanır: teslim işi dursa bile büyümeye devam eder.
    private double PendingAge()
    {
        DateTimeOffset now = time.GetUtcNow();
        return LiveBacklogs().Select(b => Math.Max(0, (now - b.Oldest).TotalSeconds)).DefaultIfEmpty(0).Max();
    }

    private IEnumerable<Backlog> LiveBacklogs()
    {
        DateTimeOffset expired = time.GetUtcNow() - BacklogExpiry;
        foreach ((Guid tenantId, Backlog backlog) in backlogs)
        {
            if (backlog.ReportedAt <= expired)
            {
                // Araya giren yeni bildirim silinmez: yalnızca okunan kayıt kaldırılır.
                backlogs.TryRemove(new KeyValuePair<Guid, Backlog>(tenantId, backlog));
                continue;
            }

            yield return backlog;
        }
    }

    // Bekleyen kaldıysa yeniden denenecek demektir.
    private static string Outcome(WebhookDeliveryStatus status) => status switch
    {
        WebhookDeliveryStatus.Succeeded => "succeeded",
        WebhookDeliveryStatus.Failed => "failed",
        WebhookDeliveryStatus.Cancelled => "cancelled",
        _ => "retry",
    };

    private static void Safely(Action record)
    {
        try
        {
            record();
        }
        catch (Exception)
        {
            // Ölçüm yan iştir; dinleyici hatası gönderimi ya da teslim kaydını etkilemez.
        }
    }

    private sealed record Backlog(long Count, DateTimeOffset Oldest, DateTimeOffset ReportedAt);
}
