using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Webhooks;

/// <summary>
/// Firmanın giden webhook uç noktası (ADR-0064): seçilen iş olayları (ADR-0039) bu HTTPS adresine imzalı gönderilir. Sır sunucuda üretilir,
/// yalnızca oluşturulurken bir kez gösterilir ve veritabanında Data Protection ile şifreli saklanır (<see cref="ProtectedSecret"/>); hiçbir yanıtta,
/// günlükte ya da denetim kaydında düz yer almaz. Tenant verisidir: Row-Level Security ile korunur, tenant dışa aktarımına ve silmesine girer.
/// </summary>
public sealed class WebhookEndpoint : ITenantEntity, ICompanyShared
{
    public const int NameMaxLength = 100;
    public const int UrlMaxLength = 500;
    public const int EventTypesMaxLength = 2000;

    private WebhookEndpoint()
    {
        // EF Core için
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Url { get; private set; } = string.Empty;

    /// <summary>Seçilen olay türleri, virgülle ayrılmış ve sıralı (ör. <c>crm.lead.converted,crm.opportunity.won</c>).</summary>
    public string EventTypes { get; private set; } = string.Empty;

    public bool IsEnabled { get; private set; }

    /// <summary>Data Protection ile şifrelenmiş imza sırrı.</summary>
    public string ProtectedSecret { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public Guid UpdatedBy { get; private set; }

    /// <summary>Eşzamanlılık belirteci: her değişiklikte bir artar.</summary>
    public long Version { get; private set; }

    public IReadOnlyList<string> EventTypeList => SplitEventTypes(EventTypes);

    public static WebhookEndpoint Create(
        string name, string url, IEnumerable<string> eventTypes, bool isEnabled, string protectedSecret, Guid userId, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        Name = name.Trim(),
        Url = url.Trim(),
        EventTypes = JoinEventTypes(eventTypes),
        IsEnabled = isEnabled,
        ProtectedSecret = protectedSecret,
        CreatedAt = now,
        CreatedBy = userId,
        UpdatedAt = now,
        UpdatedBy = userId,
        Version = 1,
    };

    public void Update(string name, string url, IEnumerable<string> eventTypes, bool isEnabled, Guid userId, DateTimeOffset now)
    {
        Name = name.Trim();
        Url = url.Trim();
        EventTypes = JoinEventTypes(eventTypes);
        IsEnabled = isEnabled;
        UpdatedAt = now;
        UpdatedBy = userId;
        Version++;
    }

    public bool Subscribes(string eventType) => EventTypeList.Contains(eventType, StringComparer.Ordinal);

    public static string JoinEventTypes(IEnumerable<string> eventTypes) =>
        string.Join(',', eventTypes.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    public static IReadOnlyList<string> SplitEventTypes(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
