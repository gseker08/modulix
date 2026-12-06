using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Webhooks;

/// <summary>İş kuralı ihlali (422); ileti kullanıcıya gösterilir.</summary>
public sealed class WebhookValidationException(ServerMessage message, string? field = null) : Exception(message.Text)
{
    public string? Field { get; } = field;

    /// <summary>Çevrilebilir ileti; <see cref="Exception.Message"/> Türkçe kaynak metindir.</summary>
    public ServerMessage Localized { get; } = message;
}

/// <summary>Eşzamanlı değişiklik (409).</summary>
public sealed class WebhookConflictException(ServerMessage message) : Exception(message.Text)
{
    public ServerMessage Localized { get; } = message;
}

/// <summary>Uç noktaya seçilebilen iş olayı (firmada açık modülün beyanı).</summary>
public sealed record WebhookEventOption(string EventType, string ModuleKey, string DisplayName, int SchemaVersion, IReadOnlyList<string> Fields);

public sealed record WebhookEndpointView(
    Guid Id, string Name, string Url, IReadOnlyList<string> EventTypes, bool IsEnabled, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version)
{
    /// <summary>Art arda hata nedeniyle sistemin kapattığı an; elle kapatılmış ya da açık uç noktada boş.</summary>
    public DateTimeOffset? AutoDisabledAt { get; init; }

    /// <summary>Eski sırrın da geçerli olduğu sürenin sonu (sır yenileme geçişi); geçiş yoksa boş.</summary>
    public DateTimeOffset? PreviousSecretExpiresAt { get; init; }

    /// <summary>Olay başına seçilen alanlar; listede olmayan olayın bütün alanları gider.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> FieldSelection { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
}

public sealed record WebhookDeliveryView(
    Guid Id, Guid EventId, string EventType, WebhookDeliveryStatus Status, int Attempts, DateTimeOffset CreatedAt,
    DateTimeOffset? LastAttemptAt, DateTimeOffset? NextAttemptAt, int? LastStatusCode, string? LastError, bool IsTest);

/// <summary>Uç nokta yazılırken verilen değerler.</summary>
public sealed record WebhookEndpointInput(string? Name, string? Url, IReadOnlyList<string>? EventTypes, bool IsEnabled)
{
    /// <summary>Olay başına gönderilecek alanlar; verilmeyen olayın bütün alanları gider.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? FieldSelection { get; init; }
}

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

    /// <summary>İmza sırrını yeniler; yeni sır yalnızca burada bir kez döner, eskisi 24 saat daha imzaya eklenir.</summary>
    /// <returns>Uç nokta yoksa null.</returns>
    Task<(WebhookEndpointView Endpoint, string Secret)?> RotateSecretAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Başarısız ya da iptal edilmiş teslimi yeniden sıraya alır (uç nokta etkin olmalı).</summary>
    /// <returns>Uç nokta ya da teslim yoksa null.</returns>
    Task<WebhookDeliveryView?> ResendAsync(Guid id, Guid deliveryId, CancellationToken cancellationToken);

    /// <summary>Uç noktanın en yeni teslimleri (en çok 100).</summary>
    /// <returns>Uç nokta yoksa null.</returns>
    Task<IReadOnlyList<WebhookDeliveryView>?> DeliveriesAsync(Guid id, CancellationToken cancellationToken);
}
