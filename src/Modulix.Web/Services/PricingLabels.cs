namespace Modulix.Web.Services;

/// <summary>Fiyatlandırma sabit listelerinin Türkçe etiketleri (ADR-0018); anahtarlar sunucudaki PricingRules ile aynıdır.</summary>
public static class PricingLabels
{
    private static readonly (string Key, string Label)[] ScopeSource =
        [("Default", "Varsayılan"), ("Customer", "Müşteriye özel"), ("Segment", "Segment / kanal")];

    private static readonly (string Key, string Label)[] TierMethodSource =
        [("Volume", "Hacim (tüm miktar tek kademe fiyatından)"), ("Graduated", "Kademeli (her aralık kendi fiyatından)"), ("Flat", "Sabit tutar (bant başına tek tutar)")];

    private static readonly (string Key, string Label)[] ListStatusSource =
        [("Draft", "Taslak"), ("Published", "Yayımlandı"), ("Archived", "Arşiv")];

    private static readonly (string Key, string Label)[] RateSourceSource =
        [("Manual", "Elle giriş"), ("CentralBank", "Merkez bankası"), ("Import", "İçe aktarma")];

    private static readonly (string Key, string Label)[] MethodSource =
    [
        ("Amount", "Tutar"), ("PercentOfList", "Liste fiyatının yüzdesi"), ("MarkupCurrentCost", "Güncel maliyet üstü kâr yüzdesi"),
        ("MarginCurrentCost", "Güncel maliyete göre marj yüzdesi"), ("MarkupStandardCost", "Standart maliyet üstü kâr yüzdesi"),
        ("MarginStandardCost", "Standart maliyete göre marj yüzdesi"),
    ];

    private static readonly (string Key, string Label)[] RoundingPolicySource =
        [("None", "Yok"), ("Up", "Yukarı"), ("Down", "Aşağı"), ("Nearest", "En yakına")];

    private static readonly (string Key, string Label)[] RoundingOptionSource =
        [("EndsIn", "Şununla biter"), ("MultipleOf", "Şunun katı")];

    private static readonly (string Key, string Label)[] QuantitySellingSource =
        [("NoControl", "Denetim yok"), ("Whole", "Yalnızca tam sayı"), ("WholeAndFractional", "Tam ve kesirli")];

    private static readonly (string Key, string Label)[] ErrorHintSource =
    [
        ("price-not-found", "Bu ürün, tarih, para birimi ve miktar için yayımlanmış bir fiyat yok."),
        ("price-conflict", "Aynı öncelikte birden fazla fiyat listesi çakışıyor; bir liste seçin."),
        ("tax-rate-not-found", "Ürünün vergi kategorisi için geçerli oran tanımlı değil."),
        ("exchange-rate-not-found", "Gösterim para birimi için kayıtlı kur yok."),
        ("product-not-sellable", "Ürün bu tarihte satışa uygun değil."),
    ];

    public const string MethodGroup = "crm.pricing-method";
    public const string RoundingPolicyGroup = "crm.pricing-rounding";
    public const string RoundingOptionGroup = "crm.pricing-rounding-option";
    public const string QuantitySellingGroup = "crm.pricing-quantity";
    public const string ScopeGroup = "crm.pricelist-scope";
    public const string TierMethodGroup = "crm.pricelist-tier";
    public const string ListStatusGroup = "crm.pricelist-status";
    public const string ErrorHintGroup = "crm.priceCalculator.error";
    public const string RateSourceGroup = "crm.rate-source";

    // Türkçe ad kaynak metindir (ADR-0034); etkin dilin sözlüğünde `{grup}.{anahtar küçük harf}` yoksa o gösterilir.
    // Özellik olarak tanımlıdır: metinler sınıf yüklenirken değil, her okunuşta çözülür (sözlük sonradan yüklenir).
    public static IReadOnlyList<(string Key, string Label)> Scopes => Translate(ScopeGroup, ScopeSource);

    public static IReadOnlyList<(string Key, string Label)> TierMethods => Translate(TierMethodGroup, TierMethodSource);

    public static IReadOnlyList<(string Key, string Label)> ListStatuses => Translate(ListStatusGroup, ListStatusSource);

    public static IReadOnlyList<(string Key, string Label)> Methods => Translate(MethodGroup, MethodSource);

    public static IReadOnlyList<(string Key, string Label)> RoundingPolicies => Translate(RoundingPolicyGroup, RoundingPolicySource);

    public static IReadOnlyList<(string Key, string Label)> RoundingOptions => Translate(RoundingOptionGroup, RoundingOptionSource);

    public static IReadOnlyList<(string Key, string Label)> QuantitySellings => Translate(QuantitySellingGroup, QuantitySellingSource);

    /// <summary>Maliyet tabanlı yöntemler maliyet görme izni ister ve yüzdeyi <c>costPercent</c> olarak gönderir.</summary>
    public static bool IsCostBased(string? method) => method is "MarkupCurrentCost" or "MarginCurrentCost" or "MarkupStandardCost" or "MarginStandardCost";

    /// <summary>Hesap hatası açıklamaları (anahtar: hata kodu); <see cref="ErrorHint"/> bunlardan okur.</summary>
    public static IReadOnlyList<(string Key, string Label)> ErrorHints => Translate(ErrorHintGroup, ErrorHintSource);

    // Kur kaynakları Vergi ve kur ekranındadır (ADR-0034, dilim 9b).
    public static IReadOnlyList<(string Key, string Label)> RateSources => Translate(RateSourceGroup, RateSourceSource);

    private static IReadOnlyList<(string Key, string Label)> Translate(string group, (string Key, string Label)[] source) =>
        [.. source.Select(x => (x.Key, CrmText.Of(group, x.Key, x.Label)))];

    public static string Label(IReadOnlyList<(string Key, string Label)> list, string? key) =>
        list.FirstOrDefault(x => x.Key == key).Label ?? key ?? "—";

    public static string ListBadge(string? status) => status switch
    {
        "Published" => "success",
        "Archived" => "muted",
        _ => "info",
    };

    /// <summary>Hesap hatası anahtarlarının kullanıcıya dönük açıklaması; bilinmeyen anahtar sunucu iletisiyle gösterilir.</summary>
    public static string? ErrorHint(string? code) =>
        code is null ? null : ErrorHints.FirstOrDefault(x => x.Key == code).Label;
}
