namespace Modulix.Shared.Settings;

// Kuruluş ve modül ayarları (Y6) sözleşmeleri: /api/settings. Okuma her üyeye açıktır; yazma core.settings.manage ister.

public enum SettingKind
{
    Text = 1,
    MultilineText = 2,
    Email = 3,
    Phone = 4,
    Choice = 5,
    Company = 6,
}

public sealed record SettingOptionDto(string Value, string Label);

/// <summary>
/// Bir ayar ve aktif firmadaki değeri. <see cref="Version"/>: kaydedilmemiş ayar için 0; kaydederken geri gönderilir,
/// arada başkası kaydetmişse 409.
/// <see cref="Section"/>: grup içindeki bölüm adı (yoksa null).
/// </summary>
public sealed record SettingDto(
    string Key,
    string ModuleKey,
    string Group,
    string Label,
    string? Description,
    SettingKind Kind,
    int MaxLength,
    bool Required,
    IReadOnlyList<SettingOptionDto> Options,
    string DefaultValue,
    string Value,
    long Version,
    string? Section = null);

/// <summary><see cref="Logo"/>: firmanın logosu varsa bilgisi; görüntü <c>/api/settings/logo?v={Version}</c> adresindedir.</summary>
public sealed record SettingsResponse(IReadOnlyList<SettingDto> Settings, TenantLogoDto? Logo = null);

public sealed record TenantLogoDto(string ContentType, int Size, long Version)
{
    public const int MaxBytes = 256 * 1024;

    public string Url => $"api/settings/logo?v={Version}";
}

public sealed record SettingWriteDto(string Value, long Version);

/// <summary>Ayar anahtarı → yeni değer ve okunduğu sürüm. Hepsi birlikte kaydedilir ya da hiçbiri.</summary>
public sealed record SaveSettingsRequest(IReadOnlyDictionary<string, SettingWriteDto> Values);

/// <summary>Vurgu rengi önizlemesi (E8): kaydetmeden önce rengin açık ya da koyu temada okunup okunmadığı. Hiçbir şey yazmaz.</summary>
public sealed record AccentPreviewRequest(string Color, bool Dark);

/// <summary>Önizleme sonucu: geçerli mi, en düşük kontrast (hesaplanabildiyse), gereken en az kontrast ve geçmiyorsa hata metni.</summary>
public sealed record AccentPreviewResponse(bool Valid, double? Contrast, double MinContrast, string? Message);

/// <summary>Çekirdeğin ayar anahtarları; arayüz bunlarla okur.</summary>
public static class SettingKeys
{
    public const string DisplayName = "core.profile.display-name";
    public const string LegalName = "core.profile.legal-name";
    public const string TaxOffice = "core.profile.tax-office";
    public const string TaxNumber = "core.profile.tax-number";
    public const string Address = "core.profile.address";
    public const string Phone = "core.profile.phone";
    public const string Email = "core.profile.email";
    public const string TimeZone = "core.regional.time-zone";
    public const string Currency = "core.regional.currency";
    public const string Format = "core.regional.format";
    public const string Language = "core.regional.language";
    public const string AccentLight = "core.appearance.accent-light";
    public const string AccentDark = "core.appearance.accent-dark";
    public const string RequireTwoFactor = "core.security.require-two-factor";

    /// <summary>Kullanıcılar kendi e-posta imzasını tanımlayabilsin (ADR-0066).</summary>
    public const string UserSignaturesEnabled = "core.signatures.user-enabled";

    /// <summary>Firmanın çalışma günleri ve mesai saatleri (ADR-0049 dilim 6c).</summary>
    public const string WorkDays = "core.calendar.work-days";

    public const string WorkHours = "core.calendar.work-hours";

    /// <summary>Fatura kuru kuralı (ADR-0049 dilim 5d devamı): <c>previous-day</c> (varsayılan) ya da <c>same-day</c>.</summary>
    public const string InvoiceRateRule = "core.exchange-rates.invoice-rule";

    /// <summary>Otomasyon acil durdurma anahtarı (ADR-0027): "false" ise firmanın hiçbir kuralı çalışmaz.</summary>
    public const string AutomationEnabled = "core.automation.enabled";

    /// <summary>Yapay zekâ erişimi: "Hayır" ise firmada yapay zekâ özellikleri kapalıdır (varsayılan kapalı; açık rıza).</summary>
    public const string AiEnabled = "core.ai.enabled";

    /// <summary>Dış yapay zekâ asistanı bağlayıcısı (ADR-0047 Ek A): "true" ise üyeler kişisel erişim anahtarı üretebilir (varsayılan kapalı).</summary>
    public const string AiConnectorEnabled = "core.ai-connector.enabled";

    /// <summary>Asistan önerileri (ADR-0047 dilim 4): "true" ise bağlı asistan öneri bırakabilir (varsayılan kapalı).</summary>
    public const string AiProposalsEnabled = "core.ai-connector.proposals.enabled";

    /// <summary>Yönetici hiyerarşisi kipi (ADR-0070): <c>off</c> (varsayılan) ya da <c>manager</c>.</summary>
    public const string HierarchyMode = "core.hierarchy.mode";

    /// <summary>Yönetici hiyerarşisi derinliği (ADR-0070): 1-100, varsayılan 3.</summary>
    public const string HierarchyDepth = "core.hierarchy.depth";

    /// <summary>Başarılı girişler denetim kaydına yazılsın mı (ADR-0075): varsayılan "true".</summary>
    public const string AuditSignIns = "core.audit.sign-ins";
}
