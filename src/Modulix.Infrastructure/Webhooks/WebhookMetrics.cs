using System.Diagnostics.Metrics;
using Modulix.Core.Webhooks;

namespace Modulix.Infrastructure.Webhooks;

/// <summary>
/// "Modulix.Webhooks" ölçümleri (ADR-0064): teslim denemeleri ve sonucu, HTTP gönderim süresi, otomatik kapatılan uç nokta ve açılan teslim
/// satırı sayısı. Etiketler yalnızca sonuç (<c>outcome</c>) ve test işaretidir (<c>test</c>); tenant, uç nokta, adres, olay ya da gövde yoktur.
/// Ölçüm dinleyicisinin hatası teslimi bozmasın diye yazımlar korumalıdır.
/// </summary>
public sealed class WebhookMetrics
{
    public const string MeterName = "Modulix.Webhooks";

    private readonly Counter<long> attempts;
    private readonly Histogram<double> duration;
    private readonly Counter<long> autoDisabled;
    private readonly Counter<long> enqueued;

    public WebhookMetrics(IMeterFactory meters)
    {
        Meter meter = meters.Create(MeterName);
        attempts = meter.CreateCounter<long>("modulix.webhooks.deliveries.attempts", description: "Teslim denemeleri ve iptaller (sonuca göre).");
        duration = meter.CreateHistogram<double>("modulix.webhooks.delivery.duration", "s", "HTTP gönderiminin süresi.");
        autoDisabled = meter.CreateCounter<long>("modulix.webhooks.endpoints.auto_disabled", description: "Ardışık hata nedeniyle kapatılan uç nokta sayısı.");
        enqueued = meter.CreateCounter<long>("modulix.webhooks.deliveries.enqueued", description: "Olaydan açılan teslim satırı sayısı.");
    }

    /// <summary>Deneme ya da iptal sonrasında teslimin durumundan sayar.</summary>
    public void Attempted(WebhookDeliveryStatus status, bool isTest) => Safely(() =>
        attempts.Add(1, new KeyValuePair<string, object?>("outcome", Outcome(status)), new KeyValuePair<string, object?>("test", isTest)));

    /// <summary>Taşıyıcıya giden gönderimin süresi.</summary>
    public void Sent(TimeSpan elapsed, WebhookDeliveryStatus status) => Safely(() =>
        duration.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>("outcome", Outcome(status))));

    public void AutoDisabled() => Safely(() => autoDisabled.Add(1));

    public void Enqueued() => Safely(() => enqueued.Add(1));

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
}
