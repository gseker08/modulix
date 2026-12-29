namespace Modulix.Shared.Crm;

// Fiyat listeleri, vergi, kur, paket bileşeni ve indirim politikası (ADR-0018).
// Fiyat listesi: Scope Default | Customer | Segment; Status Draft | Published | Archived (yayımlanan değişmez); TierMethod Volume | Graduated | Flat (Flat: kademenin fiyatı bant için sabit tutardır, miktarla çarpılmaz).
// Birim fiyat ürünün TEMEL BİRİMİ başınadır; kademe aralığı [alt, üst) temel birim miktarıdır.

public sealed record TaxRateDto(Guid Id, long Version, string Code, string Name, decimal RatePercent, DateOnly ValidFrom, DateOnly? ValidTo, bool IsActive);

public sealed record SaveTaxRateRequest(
    string Code, string Name, decimal RatePercent, DateOnly ValidFrom, DateOnly? ValidTo = null, bool IsActive = true, long? Version = null);

public sealed record PriceListDto(
    Guid Id,
    long Version,
    string Name,
    string Currency,
    string Scope,
    Guid? CompanyId,
    string? Segment,
    DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidTo,
    string Status,
    string TierMethod,
    DateTimeOffset? PublishedAt,
    string? SegmentField = null);

public sealed record SavePriceListRequest(
    string Name,
    string Currency = "TRY",
    string Scope = "Default",
    Guid? CompanyId = null,
    string? Segment = null,
    DateTimeOffset? ValidFrom = null,
    DateTimeOffset? ValidTo = null,
    string Status = "Draft",
    string TierMethod = "Volume",
    long? Version = null);

public sealed record PriceListItemDto(
    Guid Id,
    long Version,
    Guid PriceListId,
    Guid ProductId,
    string? ProductCode,
    string? ProductName,
    decimal MinQuantity,
    decimal? MaxQuantity,
    decimal UnitPrice,
    bool IsFree,
    Guid? UnitId = null,
    string? UnitCode = null,
    string PricingMethod = "Amount",
    decimal? Percent = null,
    decimal? CostPercent = null,
    string RoundingPolicy = "None",
    string? RoundingOption = null,
    decimal? RoundingAmount = null,
    string QuantitySelling = "NoControl",
    Guid? DiscountListId = null);

public sealed record SavePriceListItemRequest(
    Guid PriceListId, Guid ProductId, decimal MinQuantity, decimal UnitPrice, decimal? MaxQuantity = null, bool IsFree = false, long? Version = null,
    Guid? UnitId = null, string PricingMethod = "Amount", decimal? Percent = null, decimal? CostPercent = null,
    string RoundingPolicy = "None", string? RoundingOption = null, decimal? RoundingAmount = null, string QuantitySelling = "NoControl",
    Guid? DiscountListId = null);

public sealed record DiscountListDto(
    Guid Id, long Version, string Name, string Kind, string? Currency, bool IsActive, int RangeCount);

public sealed record SaveDiscountListRequest(string Name, string Kind = "Percent", string? Currency = null, bool IsActive = true, long? Version = null);

public sealed record DiscountListRangeDto(
    Guid Id, long Version, Guid DiscountListId, decimal BeginQuantity, decimal? EndQuantity, decimal Value);

public sealed record SaveDiscountListRangeRequest(
    Guid DiscountListId, decimal BeginQuantity, decimal Value, decimal? EndQuantity = null, long? Version = null);

public sealed record ProductComponentDto(Guid Id, long Version, Guid PackageId, Guid ComponentId, string? ComponentCode, string? ComponentName, decimal Quantity, bool IsOptional = false);

public sealed record SaveProductComponentRequest(Guid PackageId, Guid ComponentId, decimal Quantity = 1m, long? Version = null, bool IsOptional = false);

public sealed record ProductRelationshipDto(
    Guid Id, long Version, Guid ProductId, Guid RelatedProductId, string? RelatedProductCode, string? RelatedProductName,
    string Type, string Direction, DateOnly? ValidTo);

public sealed record SaveProductRelationshipRequest(
    Guid ProductId, Guid RelatedProductId, string Type = "CrossSell", string Direction = "OneWay", DateOnly? ValidTo = null, long? Version = null);

public sealed record ProductFamilyPropertyDto(
    Guid Id, long Version, Guid FamilyId, string Key, string Name, string DataType, string? DefaultValue, bool IsRequired, bool IsHidden,
    decimal? MinValue, decimal? MaxValue, int? MaxLength, int SortOrder, bool IsActive);

public sealed record SaveProductFamilyPropertyRequest(
    Guid FamilyId, string Name, string DataType = "Text", string? DefaultValue = null, bool IsRequired = false, bool IsHidden = false,
    decimal? MinValue = null, decimal? MaxValue = null, int? MaxLength = null, int SortOrder = 0, bool IsActive = true, long? Version = null);

public sealed record ProductFamilyPropertyOptionDto(Guid Id, long Version, Guid PropertyId, string Key, string Label, int SortOrder, bool IsActive);

public sealed record SaveProductFamilyPropertyOptionRequest(Guid PropertyId, string Label, int SortOrder = 0, bool IsActive = true, long? Version = null);

public sealed record ProductFamilyPropertyOverrideDto(
    Guid Id, long Version, Guid FamilyId, Guid PropertyId, string? DefaultValue, bool? IsRequired, bool? IsHidden);

public sealed record SaveProductFamilyPropertyOverrideRequest(
    Guid FamilyId, Guid PropertyId, string? DefaultValue = null, bool? IsRequired = null, bool? IsHidden = null, long? Version = null);

public sealed record EffectiveFamilyPropertyOptionDto(Guid Id, string Key, string Label, int SortOrder, bool IsActive);

public sealed record EffectiveFamilyPropertyDto(
    Guid PropertyId, string Key, string Name, string DataType, string? DefaultValue, bool IsRequired, bool IsHidden,
    decimal? MinValue, decimal? MaxValue, int? MaxLength, int SortOrder, bool IsActive,
    Guid SourceFamilyId, string SourceFamilyName, bool IsInherited, bool IsOverridden, Guid? OverrideId,
    IReadOnlyList<EffectiveFamilyPropertyOptionDto> Options);

public sealed record DiscountPolicyDto(
    Guid Id,
    long Version,
    string Name,
    decimal? Percent,
    decimal? Amount,
    string? Currency,
    int Priority,
    bool Stackable,
    decimal? MaxTotalPercent,
    decimal? ApprovalAbovePercent,
    DateOnly? ValidFrom,
    DateOnly? ValidTo,
    bool IsActive,
    string? CustomerGroup = null,
    bool AutoApply = false);

public sealed record SaveDiscountPolicyRequest(
    string Name,
    decimal? Percent = null,
    decimal? Amount = null,
    string? Currency = null,
    int Priority = 0,
    bool Stackable = true,
    decimal? MaxTotalPercent = null,
    decimal? ApprovalAbovePercent = null,
    DateOnly? ValidFrom = null,
    DateOnly? ValidTo = null,
    bool IsActive = true,
    long? Version = null,
    string? CustomerGroup = null,
    bool AutoApply = false);

/// <summary>Fiyat hesabı isteği (POST /api/crm/pricing/calculate). Sunucu her seferinde baştan hesaplar; istemci toplamlarına güvenmez.</summary>
public sealed record PriceCalculationRequestDto(
    Guid ProductId,
    decimal Quantity,
    string Currency,
    Guid? UnitId = null,
    DateTimeOffset? At = null,
    Guid? PriceListId = null,
    Guid? CompanyId = null,
    string? Segment = null,
    IReadOnlyList<Guid>? DiscountPolicyIds = null,
    decimal? ManualDiscountPercent = null,
    string? DisplayCurrency = null);

public sealed record PricedComponentDto(Guid ProductId, string Code, string Name, decimal BaseQuantity, bool IsOptional = false);

public sealed record DisplayAmountsDto(string Currency, decimal Rate, DateOnly RateDate, decimal Net, decimal Tax, decimal Gross);

public sealed record PriceCalculationDto(
    Guid ProductId,
    string ProductCode,
    string ProductName,
    decimal Quantity,
    Guid UnitId,
    decimal BaseQuantity,
    string Currency,
    Guid PriceListId,
    long PriceListVersion,
    string PriceListName,
    decimal ListTotal,
    bool IsFree,
    decimal DiscountedTotal,
    decimal EffectiveDiscountPercent,
    bool DiscountCapApplied,
    bool RequiresApproval,
    decimal TaxRatePercent,
    bool PriceIncludesTax,
    decimal Net,
    decimal Tax,
    decimal Gross,
    IReadOnlyList<Guid> DiscountPolicyIds,
    IReadOnlyList<PricedComponentDto> Components,
    DisplayAmountsDto? Display,
    DateTimeOffset CalculatedAt,
    IReadOnlyList<string> Explanation,
    Guid? VolumeDiscountListId = null,
    string? VolumeDiscountListName = null,
    decimal VolumeDiscountPercent = 0,
    decimal VolumeDiscountAmount = 0,
    decimal VolumeDiscountTotal = 0);

/// <summary>Fiyat hesabı hatası: <c>code</c> kararlı bir anahtardır (price-not-found, price-conflict, tax-rate-not-found, …).</summary>
public sealed record PriceCalculationErrorDto(string Code, string Message);

/// <summary>Fiyat kalemi önizleme isteği (POST /api/crm/pricing/price-list-items/preview): kalem alanları kaydedilmeden hesaplanır. Yöntem maliyet tabanlıysa yüzde <c>CostPercent</c>'ten okunur.</summary>
public sealed record PriceItemPreviewRequestDto(
    Guid PriceListId,
    Guid ProductId,
    string PricingMethod,
    decimal? Percent = null,
    decimal? CostPercent = null,
    Guid? UnitId = null,
    string RoundingPolicy = "None",
    string? RoundingOption = null,
    decimal? RoundingAmount = null);

/// <summary>Önizleme sonucu: kalem birimi fiyatı, temel birim fiyatı ve yuvarlama farkı; yöntem metni maliyet ya da liste fiyatı tutarı içermez.</summary>
public sealed record PriceItemPreviewDto(decimal ItemUnitPrice, decimal BaseUnitPrice, decimal RoundingDifference, string MethodDescription);

/// <summary>Önerilen ilişkili ürün: <paramref name="Direction"/> "Forward" (ürün → ilişkili) ya da "Reverse" (çift yönlü ilişkinin ters okuması).</summary>
public sealed record RelatedProductItemDto(Guid RelationshipId, Guid ProductId, string Code, string Name, string Direction, DateOnly? ValidTo);

/// <summary>Bir ilişki türündeki öneriler (<paramref name="Type"/>: UpSell, CrossSell, Accessory, Substitute).</summary>
public sealed record RelatedProductGroupDto(string Type, IReadOnlyList<RelatedProductItemDto> Items);

/// <summary>Ürünün tür gruplu "Öneriler" yanıtı; boş türler dönmez.</summary>
public sealed record RelatedProductsDto(Guid ProductId, IReadOnlyList<RelatedProductGroupDto> Groups);
