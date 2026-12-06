using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Webhooks;

public enum WebhookDeliveryStatus
{
    /// <summary>Gönderilmeyi ya da yeniden denenmeyi bekliyor.</summary>
    Pending = 0,

    /// <summary>Alıcı 2xx döndü.</summary>
    Succeeded = 1,

    /// <summary>Deneme hakkı bitti; artık gönderilmez.</summary>
    Failed = 2,

    /// <summary>Gönderilmeden kapatıldı (uç nokta kapatıldı ya da olayın modülü firmada kapalı).</summary>
    Cancelled = 3,
}

/// <summary>
/// Bir olayın bir uç noktaya teslimi (ADR-0064). Olayla aynı işlemde açılır (<c>core.webhooks</c> aboneliği); gönderimi işlem dışında
/// <c>core.webhooks-dispatch</c> işi yapar. Aynı olay aynı uç noktaya bir kez açılır (tekil dizin); gövde açılışta sabitlenir, böylece yeniden
/// denemede alıcıya aynı içerik ve aynı <c>webhook-id</c> gider. Alıcının yanıt gövdesi saklanmaz; yalnızca durum kodu ve kısa hata.
/// </summary>
public sealed class WebhookDelivery : ITenantEntity, ICompanyShared
{
    public const int EventTypeMaxLength = 120;
    public const int ErrorMaxLength = 300;

    private WebhookDelivery()
    {
        // EF Core için
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid EndpointId { get; private set; }

    /// <summary>Olay kimliği; alıcıya <c>webhook-id</c> başlığıyla gider ve yeniden denemede değişmez.</summary>
    public Guid EventId { get; private set; }

    public string EventType { get; private set; } = string.Empty;

    public int SchemaVersion { get; private set; }

    /// <summary>Gönderilecek JSON gövdesi.</summary>
    public string Body { get; private set; } = string.Empty;

    public WebhookDeliveryStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset? NextAttemptAt { get; private set; }

    public DateTimeOffset? LastAttemptAt { get; private set; }

    public int? LastStatusCode { get; private set; }

    public string? LastError { get; private set; }

    public bool IsTest { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static WebhookDelivery Create(
        Guid endpointId, Guid eventId, string eventType, int schemaVersion, string body, bool isTest, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        EndpointId = endpointId,
        EventId = eventId,
        EventType = eventType,
        SchemaVersion = schemaVersion,
        Body = body,
        Status = WebhookDeliveryStatus.Pending,
        NextAttemptAt = now,
        IsTest = isTest,
        CreatedAt = now,
    };

    /// <summary>Denemenin sonucunu yazar. Başarısızsa ve hak kaldıysa bir sonraki deneme zamanı <see cref="WebhookRules.RetryDelay"/>'dendir.</summary>
    public void RecordAttempt(int? statusCode, string? error, DateTimeOffset now, int maxAttempts)
    {
        Attempts++;
        LastAttemptAt = now;
        LastStatusCode = statusCode;
        if (statusCode is >= 200 and < 300)
        {
            Status = WebhookDeliveryStatus.Succeeded;
            LastError = null;
            NextAttemptAt = null;
            return;
        }

        LastError = Truncate(error ?? (statusCode is { } code ? $"HTTP {code}" : "Bilinmeyen hata"));
        if (Attempts >= maxAttempts)
        {
            Status = WebhookDeliveryStatus.Failed;
            NextAttemptAt = null;
        }
        else
        {
            NextAttemptAt = now + WebhookRules.RetryDelay(Attempts);
        }
    }

    /// <summary>Elle yeniden gönderme: başarısız ya da iptal edilmiş teslim baştan sıraya girer (aynı gövde, aynı <c>webhook-id</c>).</summary>
    public bool Requeue(DateTimeOffset now)
    {
        if (Status is not (WebhookDeliveryStatus.Failed or WebhookDeliveryStatus.Cancelled))
        {
            return false;
        }

        Status = WebhookDeliveryStatus.Pending;
        Attempts = 0;
        NextAttemptAt = now;
        return true;
    }

    /// <summary>Gönderilmeden kapatır (uç nokta kapalı, modül kapalı).</summary>
    public void Cancel(string reason)
    {
        Status = WebhookDeliveryStatus.Cancelled;
        NextAttemptAt = null;
        LastError = Truncate(reason);
    }

    private static string Truncate(string value) => value.Length <= ErrorMaxLength ? value : value[..ErrorMaxLength];
}
