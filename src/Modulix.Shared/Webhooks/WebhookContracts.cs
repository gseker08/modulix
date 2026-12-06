namespace Modulix.Shared.Webhooks;

/// <summary>Uç noktaya seçilebilen iş olayı (ADR-0064).</summary>
public sealed record WebhookEventOptionDto(string EventType, string ModuleKey, string DisplayName, int SchemaVersion, IReadOnlyList<string>? Fields = null);

public sealed record WebhookEndpointDto(
    Guid Id, string Name, string Url, IReadOnlyList<string> EventTypes, bool IsEnabled, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version,
    DateTimeOffset? AutoDisabledAt = null, DateTimeOffset? PreviousSecretExpiresAt = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? FieldSelection = null);

/// <summary>Oluşturma ve sır yenileme yanıtı: imza sırrı yalnızca burada bir kez döner.</summary>
public sealed record WebhookEndpointCreatedDto(WebhookEndpointDto Endpoint, string Secret);

public sealed record SaveWebhookEndpointRequest(string? Name, string? Url, IReadOnlyList<string>? EventTypes, bool IsEnabled, long Version = 0,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? FieldSelection = null);

/// <summary>Teslim. Durum: Pending, Succeeded, Failed, Cancelled.</summary>
public sealed record WebhookDeliveryDto(
    Guid Id, Guid EventId, string EventType, string Status, int Attempts, DateTimeOffset CreatedAt,
    DateTimeOffset? LastAttemptAt, DateTimeOffset? NextAttemptAt, int? LastStatusCode, string? LastError, bool IsTest);
