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
    public const int FieldSelectionMaxLength = 4000;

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

    /// <summary>
    /// Olay başına gönderilecek alanlar (JSON: <c>{ "olay türü": ["alan", ...] }</c>, <see cref="WebhookRules.SerializeFieldSelection"/>).
    /// Boşsa ya da olay listede yoksa olayın bütün alanları gider.
    /// </summary>
    public string? FieldSelection { get; private set; }

    public bool IsEnabled { get; private set; }

    /// <summary>Data Protection ile şifrelenmiş imza sırrı.</summary>
    public string ProtectedSecret { get; private set; } = string.Empty;

    /// <summary>Sır yenilendikten sonra geçiş süresince geçerli kalan eski sır (şifreli); süre dolunca imzaya eklenmez.</summary>
    public string? PreviousProtectedSecret { get; private set; }

    public DateTimeOffset? PreviousSecretExpiresAt { get; private set; }

    /// <summary>Art arda başarısız gönderim denemesi (test hariç); başarılı gönderim sıfırlar.</summary>
    public int ConsecutiveFailures { get; private set; }

    /// <summary>Art arda hata sınırı aşıldığı için sistemin kapattığı an; uç nokta yeniden etkinleştirilince boşalır.</summary>
    public DateTimeOffset? AutoDisabledAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public Guid UpdatedBy { get; private set; }

    /// <summary>Eşzamanlılık belirteci: her değişiklikte bir artar.</summary>
    public long Version { get; private set; }

    public IReadOnlyList<string> EventTypeList => SplitEventTypes(EventTypes);

    public static WebhookEndpoint Create(
        string name, string url, IEnumerable<string> eventTypes, bool isEnabled, string protectedSecret, Guid userId, DateTimeOffset now,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? fieldSelection = null) => new()
    {
        FieldSelection = WebhookRules.SerializeFieldSelection(fieldSelection),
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

    public void Update(
        string name, string url, IEnumerable<string> eventTypes, bool isEnabled, Guid userId, DateTimeOffset now,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? fieldSelection = null)
    {
        FieldSelection = WebhookRules.SerializeFieldSelection(fieldSelection);
        Name = name.Trim();
        Url = url.Trim();
        EventTypes = JoinEventTypes(eventTypes);
        if (isEnabled && !IsEnabled)
        {
            // Yeniden etkinleştirme sayacı ve otomatik kapanma işaretini temizler.
            ConsecutiveFailures = 0;
            AutoDisabledAt = null;
        }

        IsEnabled = isEnabled;
        UpdatedAt = now;
        UpdatedBy = userId;
        Version++;
    }

    /// <summary>Sırrı yeniler: eski sır <see cref="WebhookRules.SecretOverlap"/> süresince imzaya eklenmeye devam eder.</summary>
    public void RotateSecret(string protectedSecret, Guid userId, DateTimeOffset now)
    {
        PreviousProtectedSecret = ProtectedSecret;
        PreviousSecretExpiresAt = now + WebhookRules.SecretOverlap;
        ProtectedSecret = protectedSecret;
        UpdatedAt = now;
        UpdatedBy = userId;
        Version++;
    }

    /// <summary>Geçiş süresi içindeyse eski sır (şifreli), değilse null.</summary>
    public string? ActivePreviousSecret(DateTimeOffset now) =>
        PreviousProtectedSecret is not null && PreviousSecretExpiresAt > now ? PreviousProtectedSecret : null;

    /// <summary>
    /// Gönderim denemesinin sonucunu sayar. Art arda <see cref="WebhookRules.AutoDisableAfterFailures"/> başarısız denemede uç nokta kapatılır.
    /// </summary>
    /// <returns>Bu çağrı uç noktayı kapattıysa true.</returns>
    public bool RecordResult(bool succeeded, DateTimeOffset now)
    {
        if (succeeded)
        {
            ConsecutiveFailures = 0;
            return false;
        }

        ConsecutiveFailures++;
        if (!IsEnabled || ConsecutiveFailures < WebhookRules.AutoDisableAfterFailures)
        {
            return false;
        }

        IsEnabled = false;
        AutoDisabledAt = now;
        Version++;
        return true;
    }

    /// <summary>Olay için seçilmiş alanlar; seçim yoksa null (bütün alanlar).</summary>
    public IReadOnlyList<string>? SelectedFields(string eventType) =>
        WebhookRules.ParseFieldSelection(FieldSelection).TryGetValue(eventType, out IReadOnlyList<string>? fields) ? fields : null;

    public bool Subscribes(string eventType) => EventTypeList.Contains(eventType, StringComparer.Ordinal);

    public static string JoinEventTypes(IEnumerable<string> eventTypes) =>
        string.Join(',', eventTypes.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    public static IReadOnlyList<string> SplitEventTypes(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
