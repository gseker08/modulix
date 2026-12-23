namespace Modulix.Shared.Crm;

// Ürün/hizmet kataloğu (ADR-0018). Maliyet (Cost, CostCurrency) yalnızca crm.product-costs.read iznine sahip kişiye gelir; izni
// olmayanda null/varsayılan döner ve yazılamaz. Durum: Draft, Active, Inactive, Withdrawn (satıştan kaldırılmış, son durum).

public sealed record ProductCategoryDto(Guid Id, long Version, string Name, Guid? ParentId, bool IsActive);

/// <summary>Ürün ailesine doğrudan bağlı ürün sayısı (alt aileler hariç, bütün durumlar); ürünü olmayan aile listede yoktur.</summary>
public sealed record ProductCategoryProductCountDto(Guid CategoryId, int Count);

public sealed record SaveProductCategoryRequest(string Name, Guid? ParentId = null, bool IsActive = true, long? Version = null);

/// <summary>
/// Birim grubu (Dynamics "Unit Group"). <see cref="Key"/> sunucuda addan üretilir ve değişmez. <see cref="HasBase"/> false ise grup eski
/// biçimdedir (temel birimsiz): birimleri üstsüzdür ve katsayıları serbesttir.
/// </summary>
public sealed record UnitGroupDto(Guid Id, long Version, string Key, string Name, bool IsActive, int UnitCount, bool HasBase);

/// <summary>
/// Grup kaydı. <paramref name="BaseUnitCode"/> ve <paramref name="BaseUnitName"/> yalnızca oluştururken verilir ve zorunludur:
/// grup ile temel birimi tek istekte açılır (temel birimin miktarı 1'dir).
/// </summary>
public sealed record SaveUnitGroupRequest(
    string Name, bool IsActive = true, string? BaseUnitCode = null, string? BaseUnitName = null, long? Version = null);

/// <summary>
/// Ölçü birimi. Temel birim (<see cref="IsBase"/>) grup başına birdir; diğer birim aynı gruptaki <see cref="ParentUnitId"/> biriminin
/// <see cref="Quantity"/> katıdır ve <see cref="FactorToBase"/> sunucuda hesaplanır. Ürünlerde kullanılan birimin üst birimi, miktarı ve
/// katsayısı değiştirilemez.
/// </summary>
public sealed record MeasureUnitDto(
    Guid Id, long Version, string Code, string Name, string GroupKey, decimal FactorToBase,
    Guid? UnitGroupId = null, Guid? ParentUnitId = null, decimal Quantity = 1m, bool IsBase = false);

/// <summary>
/// Birim kaydı. <paramref name="UnitGroupId"/> verilirse birim o gruba eklenir ve <paramref name="ParentUnitId"/> temel olmayan birim için zorunludur
/// (<paramref name="FactorToBase"/> yok sayılır, sunucu hesaplar). Verilmezse eski biçim: grup <paramref name="GroupKey"/>'den bulunur ve
/// <paramref name="FactorToBase"/> temel birime katsayıdır.
/// </summary>
public sealed record SaveMeasureUnitRequest(
    string Code, string Name, string? GroupKey = null, decimal FactorToBase = 1m, long? Version = null,
    Guid? UnitGroupId = null, Guid? ParentUnitId = null, decimal Quantity = 1m, bool IsBase = false);

public sealed record ProductDto(
    Guid Id,
    long Version,
    string Code,
    string Name,
    string? Description,
    string Kind,
    string Status,
    Guid? CategoryId,
    string? CategoryName,
    Guid BaseUnitId,
    string? BaseUnitCode,
    string? ExternalCode,
    string? Barcode,
    string? Brand,
    string? Model,
    string? Tags,
    DateOnly? SaleStart,
    DateOnly? SaleEnd,
    string? TaxCategory,
    bool PriceIncludesTax,
    int QuantityPrecision,
    decimal? Cost,
    string? CostCurrency,
    int? ServiceDurationMinutes,
    string? DeliveryMode,
    string ChargeType,
    string? RecurringPeriod,
    decimal? ListPrice = null,
    string? ListPriceCurrency = null,
    decimal? StandardCost = null);

public sealed record SaveProductRequest(
    string Code,
    string Name,
    Guid BaseUnitId,
    string Kind = "Product",
    string Status = "Draft",
    string? Description = null,
    Guid? CategoryId = null,
    string? ExternalCode = null,
    string? Barcode = null,
    string? Brand = null,
    string? Model = null,
    string? Tags = null,
    DateOnly? SaleStart = null,
    DateOnly? SaleEnd = null,
    string? TaxCategory = null,
    bool PriceIncludesTax = false,
    int QuantityPrecision = 0,
    decimal? Cost = null,
    string CostCurrency = "TRY",
    int? ServiceDurationMinutes = null,
    string? DeliveryMode = null,
    string ChargeType = "OneTime",
    string? RecurringPeriod = null,
    long? Version = null,
    decimal? ListPrice = null,
    string? ListPriceCurrency = null,
    decimal? StandardCost = null);

// Sektör profilinin önerdiği katalog kalemleri (GET/POST /api/crm/products/starter-pack): ör. lojistik profilinde masraf kalemleri.
// Exists: aynı kodlu ürün zaten katalogdadır (yüklenmez, değişmez). Tutarlar firmaya aittir; paket yalnızca kartları açar.
public sealed record CatalogStarterItemDto(string Code, string Name, string Kind, bool Exists);

public sealed record CatalogStarterPackDto(IReadOnlyList<CatalogStarterItemDto> Items, int Missing);

public sealed record CatalogStarterPackResultDto(int Created, int Skipped);
