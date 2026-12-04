namespace Modulix.Core.Platform;

/// <summary>
/// Planın <b>dışladığı</b> modül bölümü (ADR-0062 dilim 2, ADR-0028 "PlanFeatures"): satır yoksa bölüm planda dahildir; böylece yeni
/// beyan edilen bölüm tüm planlarda otomatik dahil olur. Platform geneli plan tanımıdır (RLS dışı, firma verisi değil).
/// </summary>
public sealed class PlanFeature(Guid planId, string featureKey)
{
    public const int KeyMaxLength = 100;

    public Guid PlanId { get; private set; } = planId;

    public string FeatureKey { get; private set; } = featureKey;
}

/// <summary>
/// Firmaya özel bölüm lisansı istisnası (ADR-0062 dilim 2): plan lisansını ezer (<see cref="Allow"/> izin verir, değilse yasaklar).
/// Gerekçe zorunludur; silinmez, geri alınınca <see cref="RevokedAt"/> dolar. Bölüm başına en çok bir geçerli (geri alınmamış) kayıt vardır.
/// Platform tablosudur (<c>LimitOverride</c> gibi): <c>TenantId</c> taşır ama RLS dışıdır, firma okuyup yazamaz.
/// </summary>
public sealed class TenantFeatureOverride
{
    public const int ReasonMaxLength = 500;

    private TenantFeatureOverride()
    {
        // EF Core için
    }

    public TenantFeatureOverride(Guid tenantId, string featureKey, bool allow, string reason, DateTimeOffset now)
    {
        var key = (featureKey ?? string.Empty).Trim();
        if (key.Length is 0 or > PlanFeature.KeyMaxLength)
        {
            throw new ArgumentException("Bölüm anahtarı geçersiz.", nameof(featureKey));
        }

        Id = Guid.CreateVersion7();
        TenantId = tenantId;
        FeatureKey = key;
        Allow = allow;
        Reason = NormalizeReason(reason, "İstisna için gerekçe zorunludur.");
        CreatedAt = now;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string FeatureKey { get; private set; } = string.Empty;

    public bool Allow { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public string? RevokeReason { get; private set; }

    /// <summary>İstisnayı geri alır (kayıt kalır); gerekçe zorunludur.</summary>
    public void Revoke(DateTimeOffset at, string reason)
    {
        if (RevokedAt is not null)
        {
            return;
        }

        RevokeReason = NormalizeReason(reason, "İstisnayı geri almak için gerekçe zorunludur.");
        RevokedAt = at;
    }

    /// <summary>Gerekçeyi kırpar; boşsa ya da uzunsa <see cref="ArgumentException"/> (ParamName "reason").</summary>
    public static string NormalizeReason(string? reason, string emptyMessage)
    {
        var trimmed = (reason ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException(emptyMessage, "reason");
        }

        return trimmed.Length > ReasonMaxLength
            ? throw new ArgumentException($"Gerekçe en çok {ReasonMaxLength} karakter olabilir.", "reason")
            : trimmed;
    }
}

/// <summary>Firmadaki bir bölümün lisans görünümü: planın izni, geçerli istisna ve etkin sonuç.</summary>
public sealed record TenantFeatureLicenseInfo(
    string FeatureKey,
    string ModuleKey,
    string Name,
    bool PlanAllows,
    bool? OverrideAllow,
    string? OverrideReason,
    DateTimeOffset? OverrideCreatedAt,
    bool Licensed);

/// <summary>Firmanın bölüm lisansı özeti. <see cref="PlanKey"/> boşsa geçerli abonelik yoktur (kısıt yok).</summary>
public sealed record TenantFeatureLicenseOverview(string? PlanKey, string? PlanName, IReadOnlyList<TenantFeatureLicenseInfo> Features);

/// <summary>
/// Firma bölüm lisansı istisnası yönetimi (ADR-0062 dilim 2). Hatalar: <see cref="UserAdministrationException"/> (bulunamadı, çakışma),
/// geçersiz alan için <see cref="ArgumentException"/> (ParamName alan adı). Her işlem platform ve firma denetim kaydına yazılır; veri silinmez.
/// </summary>
public interface IFeatureLicenseAdministration
{
    /// <summary>Katalogdaki her bölüm için plan izni, istisna ve etkin sonuç. Firma yoksa NotFound.</summary>
    Task<TenantFeatureLicenseOverview> GetAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// İstisnayı ekler (varsa önceki geçerli istisna geri alınır, aynı işlemde). Bilinmeyen anahtar ve gerekçesizlik için
    /// <see cref="ArgumentException"/>; bağımlılık tutarsızlığı (lisanslıyken bağlı olduğu bölümü yasaklama) için de <see cref="ArgumentException"/>.
    /// </summary>
    Task SetAsync(Guid tenantId, string featureKey, bool allow, string reason, Guid actingUserId, CancellationToken cancellationToken);

    /// <summary>Geçerli istisnayı geri alır (kayıt kalır). Geçerli istisna yoksa çakışma.</summary>
    Task RevokeAsync(Guid tenantId, string featureKey, string reason, Guid actingUserId, CancellationToken cancellationToken);
}
