using System.ComponentModel.DataAnnotations;

namespace Modulix.Modules.Crm.Domain;

// Fiyat listeleri, vergi, kur, paket bileşenleri ve indirim politikaları (ADR-0018). Kayıt boru hattından geçer; tenant iş veritabanında (RLS'li).

/// <summary>
/// Vergi oranı. Ürünün <see cref="Product.TaxCategory"/> alanı <see cref="Code"/> ile eşleşir; oran sabit kodlanmaz, tarih aralığıyla tutulur
/// (geçmiş hesaplar eski oranla kalır). Aynı kod için geçerlilik aralıkları çakışamaz.
/// </summary>
public sealed class TaxRate : CrmEntity
{
    public const int CodeMaxLength = 30;
    public const int NameMaxLength = 100;

    public string Code { get; internal set; } = string.Empty;

    public string Name { get; internal set; } = string.Empty;

    /// <summary>Yüzde olarak oran (ör. 20); 0 vergisiz demektir.</summary>
    public decimal RatePercent { get; internal set; }

    /// <summary>Geçerlilik başı (dahil).</summary>
    public DateOnly ValidFrom { get; internal set; }

    /// <summary>Geçerlilik sonu (hariç); boşsa süresiz.</summary>
    public DateOnly? ValidTo { get; internal set; }

    public bool IsActive { get; internal set; } = true;
}

/// <summary>
/// Fiyat listesi başlığı. Yalnızca <c>Published</c> listeler fiyat seçiminde kullanılır; yayımlanmış listenin başlığı değişmez, yalnızca
/// arşivlenebilir. Satırları yayımlıyken düzenlenir; Amount dışı fiyat kayıtta yeniden hesaplanır. Kapsam: <c>Default</c> (tenant varsayılanı), <c>Customer</c> (firmaya özel),
/// <c>Segment</c> (segment/kanal adı eşleşmesi).
/// </summary>
public sealed class PriceList : CrmEntity
{
    public const int NameMaxLength = 150;

    public string Name { get; internal set; } = string.Empty;

    public string Currency { get; internal set; } = "TRY";

    public string Scope { get; internal set; } = PricingRules.ScopeDefault;

    public Guid? CompanyId { get; internal set; }

    public string? Segment { get; internal set; }

    /// <summary><see cref="Segment"/> değerinin ait olduğu fiyat alanı; boşsa müşteri grubu. Sunucu atar.</summary>
    [MaxLength(20)]
    public string? SegmentField { get; internal set; }

    public DateTimeOffset? ValidFrom { get; internal set; }

    public DateTimeOffset? ValidTo { get; internal set; }

    /// <summary><see cref="PricingRules.ListStatuses"/>.</summary>
    public string Status { get; internal set; } = PricingRules.ListDraft;

    /// <summary><see cref="PricingRules.TierMethods"/>.</summary>
    public string TierMethod { get; internal set; } = PricingRules.MethodVolume;

    public DateTimeOffset? PublishedAt { get; internal set; }
}

/// <summary>
/// Fiyat listesi satırı: bir ürünün bir miktar kademesi. Fiyat ürünün <b>temel birimi</b> başınadır; kademe aralığı [Min, Max) temel
/// birim miktarıdır. Ücretsiz satış <see cref="IsFree"/> ile işaretlenir (fiyat 0), eksik fiyattan ayrıdır.
/// </summary>
public sealed class PriceListItem : CrmEntity
{
    public Guid PriceListId { get; internal set; }

    public PriceList? PriceList { get; internal set; }

    public Guid ProductId { get; internal set; }

    public Product? Product { get; internal set; }

    public decimal MinQuantity { get; internal set; }

    public decimal? MaxQuantity { get; internal set; }

    public decimal UnitPrice { get; internal set; }

    public bool IsFree { get; internal set; }

    /// <summary>Kalem birimi (aralık ve fiyat bu birimdedir); boşsa ürünün temel birimi.</summary>
    public Guid? UnitId { get; internal set; }

    public MeasureUnit? Unit { get; internal set; }

    /// <summary><see cref="PricingRules.PricingMethods"/>; Amount dışında fiyat yayımda (yayımlanmış listede satır kaydında) hesaplanıp <see cref="UnitPrice"/>'a dondurulur.</summary>
    public string PricingMethod { get; internal set; } = PricingRules.PricingAmount;

    /// <summary>Yöntem yüzdesi; Amount'ta boştur.</summary>
    public decimal? Percent { get; internal set; }

    /// <summary><see cref="PricingRules.RoundingPolicies"/>.</summary>
    public string RoundingPolicy { get; internal set; } = PricingRules.RoundingNone;

    /// <summary><see cref="PricingRules.RoundingOptions"/>; politika None ise boştur.</summary>
    public string? RoundingOption { get; internal set; }

    public decimal? RoundingAmount { get; internal set; }

    /// <summary><see cref="PricingRules.QuantitySellingOptions"/>.</summary>
    public string QuantitySelling { get; internal set; } = PricingRules.QuantityNoControl;

    /// <summary>Kaleme bağlı hacim indirimi listesi; boşsa indirim yok. Aralıklar kalem birimindedir.</summary>
    public Guid? DiscountListId { get; internal set; }

    public DiscountList? DiscountList { get; internal set; }
}

/// <summary>Hacim indirimi listesi: miktar aralıklarına göre yüzde ya da birim başına tutar indirimi (<see cref="PricingRules.DiscountKinds"/>).</summary>
public sealed class DiscountList : CrmEntity
{
    public const int NameMaxLength = 150;

    public string Name { get; internal set; } = string.Empty;

    /// <summary>Percent ya da Amount.</summary>
    public string Kind { get; internal set; } = PricingRules.DiscountKindPercent;

    /// <summary>Yalnız Amount türünde zorunlu (ISO 4217).</summary>
    public string? Currency { get; internal set; }

    public bool IsActive { get; internal set; } = true;

    public List<DiscountListRange> Ranges { get; } = [];
}

/// <summary>İndirim aralığı: [Begin, End] iki ucu dahil, kalem biriminde miktar; End boşsa "ve üzeri".</summary>
public sealed class DiscountListRange : CrmEntity
{
    public Guid DiscountListId { get; internal set; }

    public decimal BeginQuantity { get; internal set; }

    public decimal? EndQuantity { get; internal set; }

    /// <summary>Percent türünde yüzde (0 &lt; v &lt;= 100), Amount türünde birim başına tutar.</summary>
    public decimal Value { get; internal set; }
}

/// <summary>Paket bileşeni: <see cref="PackageId"/> ürünü, <see cref="ComponentId"/> ürününden <see cref="Quantity"/> (temel birim) içerir. Döngü reddedilir.</summary>
public sealed class ProductComponent : CrmEntity
{
    public Guid PackageId { get; internal set; }

    public Product? Package { get; internal set; }

    public Guid ComponentId { get; internal set; }

    public Product? Component { get; internal set; }

    public decimal Quantity { get; internal set; } = 1m;

    /// <summary>İsteğe bağlı bileşen (varsayılan false = zorunlu). Paket fiyatını etkilemez; teklifte temsilci seçer.</summary>
    public bool IsOptional { get; internal set; }
}

/// <summary>İlişkili ürün sabitleri: tür ve yön.</summary>
public static class ProductRelationshipRules
{
    public const string UpSell = "UpSell";
    public const string CrossSell = "CrossSell";
    public const string Accessory = "Accessory";
    public const string Substitute = "Substitute";
    public const string OneWay = "OneWay";
    public const string TwoWay = "TwoWay";

    public static readonly IReadOnlyList<string> Types = [UpSell, CrossSell, Accessory, Substitute];

    public static readonly IReadOnlyList<string> Directions = [OneWay, TwoWay];
}

/// <summary>
/// İlişkili ürün (Dynamics "Product Relationship"): <see cref="ProductId"/> → <see cref="RelatedProductId"/>, tür ve yön ile.
/// TwoWay ise ilişki iki yönden de geçerlidir (tek satır saklanır). <see cref="ValidTo"/> sonrası öneri dışıdır.
/// </summary>
public sealed class ProductRelationship : CrmEntity
{
    public Guid ProductId { get; internal set; }

    public Product? Product { get; internal set; }

    public Guid RelatedProductId { get; internal set; }

    public Product? RelatedProduct { get; internal set; }

    public string Type { get; internal set; } = ProductRelationshipRules.CrossSell;

    public string Direction { get; internal set; } = ProductRelationshipRules.OneWay;

    public DateOnly? ValidTo { get; internal set; }
}

/// <summary>
/// İndirim politikası: yüzde ya da tutar (tam biri). Öncelik sırasıyla ardışık uygulanır. <see cref="ApprovalAbovePercent"/> aşan etkin
/// indirim onay gerektirir olarak işaretlenir.
/// </summary>
public sealed class DiscountPolicy : CrmEntity
{
    public const int NameMaxLength = 150;

    public string Name { get; internal set; } = string.Empty;

    public decimal? Percent { get; internal set; }

    public decimal? Amount { get; internal set; }

    public string? Currency { get; internal set; }

    public int Priority { get; internal set; }

    public bool Stackable { get; internal set; } = true;

    public decimal? MaxTotalPercent { get; internal set; }

    public decimal? ApprovalAbovePercent { get; internal set; }

    public DateOnly? ValidFrom { get; internal set; }

    public DateOnly? ValidTo { get; internal set; }

    public bool IsActive { get; internal set; } = true;

    /// <summary>Müşteri grubu (<c>crm.customer-group</c>); boşsa politika geneldir, doluysa yalnız grubu eşleşen firmada seçilebilir.</summary>
    public string? CustomerGroup { get; internal set; }

    /// <summary>Gruptaki firmaya yeni teklif açılınca politika kendiliğinden eklenir; yalnız grup doluyken.</summary>
    public bool AutoApply { get; internal set; }
}

public static class PricingRules
{
    public const string ScopeDefault = "Default";
    public const string ScopeCustomer = "Customer";
    public const string ScopeSegment = "Segment";
    public const string ListDraft = "Draft";
    public const string ListPublished = "Published";
    public const string ListArchived = "Archived";
    public const string MethodVolume = "Volume";
    public const string MethodGraduated = "Graduated";
    public const string MethodFlat = "Flat";
    public static IReadOnlyList<string> Scopes { get; } = [ScopeDefault, ScopeCustomer, ScopeSegment];

    public static IReadOnlyList<string> ListStatuses { get; } = [ListDraft, ListPublished, ListArchived];

    public static IReadOnlyList<string> TierMethods { get; } = [MethodVolume, MethodGraduated, MethodFlat];

    public const string DiscountKindPercent = "Percent";
    public const string DiscountKindAmount = "Amount";

    public static IReadOnlyList<string> DiscountKinds { get; } = [DiscountKindPercent, DiscountKindAmount];

    public const string PricingAmount = "Amount";
    public const string PricingPercentOfList = "PercentOfList";
    public const string PricingMarkupCurrentCost = "MarkupCurrentCost";
    public const string PricingMarginCurrentCost = "MarginCurrentCost";
    public const string PricingMarkupStandardCost = "MarkupStandardCost";
    public const string PricingMarginStandardCost = "MarginStandardCost";
    public const string RoundingNone = "None";
    public const string RoundingUp = "Up";
    public const string RoundingDown = "Down";
    public const string RoundingNearest = "Nearest";
    public const string RoundingEndsIn = "EndsIn";
    public const string RoundingMultipleOf = "MultipleOf";
    public const string QuantityNoControl = "NoControl";
    public const string QuantityWhole = "Whole";
    public const string QuantityWholeAndFractional = "WholeAndFractional";

    public static IReadOnlyList<string> PricingMethods { get; } =
        [PricingAmount, PricingPercentOfList, PricingMarkupCurrentCost, PricingMarginCurrentCost, PricingMarkupStandardCost, PricingMarginStandardCost];

    public static IReadOnlyList<string> RoundingPolicies { get; } = [RoundingNone, RoundingUp, RoundingDown, RoundingNearest];

    public static IReadOnlyList<string> RoundingOptions { get; } = [RoundingEndsIn, RoundingMultipleOf];

    public static IReadOnlyList<string> QuantitySellingOptions { get; } = [QuantityNoControl, QuantityWhole, QuantityWholeAndFractional];

    /// <summary>Maliyet tabanlı yöntem (maliyet izni ister).</summary>
    public static bool IsCostBased(string method) =>
        method is PricingMarkupCurrentCost or PricingMarginCurrentCost or PricingMarkupStandardCost or PricingMarginStandardCost;


    /// <summary>Taslak → Yayımlandı → Arşiv; geri dönüş yoktur. Aynı durum geçerlidir (başka alan değişirken).</summary>
    public static bool CanTransition(string from, string to) => from == to || (from, to) switch
    {
        (ListDraft, ListPublished) => true,
        (ListDraft, ListArchived) => true,
        (ListPublished, ListArchived) => true,
        _ => false,
    };
}
