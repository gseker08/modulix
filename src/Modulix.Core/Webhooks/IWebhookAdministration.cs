namespace Modulix.Core.Webhooks;

/// <summary>İş kuralı ihlali (422); ileti kullanıcıya gösterilir.</summary>
public sealed class WebhookValidationException(string message, string? field = null) : Exception(message)
{
    public string? Field { get; } = field;
}

/// <summary>Eşzamanlı değişiklik (409).</summary>
public sealed class WebhookConflictException(string message) : Exception(message);

/// <summary>Uç noktaya seçilebilen iş olayı (firmada açık modülün beyanı).</summary>
public sealed record WebhookEventOption(string EventType, string ModuleKey, string DisplayName, int SchemaVersion);

public sealed record WebhookEndpointView(
    Guid Id, string Name, string Url, IReadOnlyList<string> EventTypes, bool IsEnabled, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version);

public sealed record WebhookDeliveryView(
    Guid Id, Guid EventId, string EventType, WebhookDeliveryStatus Status, int Attempts, DateTimeOffset CreatedAt,
    DateTimeOffset? LastAttemptAt, DateTimeOffset? NextAttemptAt, int? LastStatusCode, string? LastError, bool IsTest);

/// <summary>Uç nokta yazılırken verilen değerler.</summary>
public sealed record WebhookEndpointInput(string? Name, string? Url, IReadOnlyList<string>? EventTypes, bool IsEnabled);

/// <summary>
/// Firmanın giden webhook uç noktalarının yönetimi (ADR-0064). Yetki uç noktadadır (<c>core.webhooks.manage</c>); tenant oturumdan gelir.
/// Oluşturma, değiştirme ve silme denetim kaydına (<c>core.webhook</c>) yazılır; sır denetim kaydına yazılmaz.
/// </summary>
public interface IWebhookAdministration
{
    Task<IReadOnlyList<WebhookEventOption>> EventOptionsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<WebhookEndpointView>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Uç noktayı açar; düz sır yalnızca burada bir kez döner.</summary>
    Task<(WebhookEndpointView Endpoint, string Secret)> CreateAsync(WebhookEndpointInput input, CancellationToken cancellationToken);

    /// <returns>Uç nokta yoksa null.</returns>
    Task<WebhookEndpointView?> UpdateAsync(Guid id, WebhookEndpointInput input, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Uç noktayı ve teslim geçmişini siler; bekleyen teslimler de gider.</summary>
    /// <returns>Uç nokta yoksa false.</returns>
    Task<bool> DeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Örnek olayı hemen bir kez gönderir (yeniden denemesiz) ve sonucu teslim geçmişine yazar.</summary>
    /// <returns>Uç nokta yoksa null.</returns>
    Task<WebhookDeliveryView?> SendTestAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Uç noktanın en yeni teslimleri (en çok 100).</summary>
    /// <returns>Uç nokta yoksa null.</returns>
    Task<IReadOnlyList<WebhookDeliveryView>?> DeliveriesAsync(Guid id, CancellationToken cancellationToken);
}
