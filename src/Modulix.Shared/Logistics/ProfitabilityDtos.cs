namespace Modulix.Shared.Logistics;

/// <summary>Para birimiyle birlikte tutar (kur çevrimi yoktur; ADR-0038 K11).</summary>
public sealed record MoneyDto(string Currency, decimal Amount);

/// <summary>Kârlılık raporunun sefer satırı. Para birimi karışıksa (<see cref="IsMixed"/>) marj hesaplanmaz, tutarlar para birimi başına listelenir.</summary>
public sealed record TripProfitRowDto(
    Guid TripId,
    string Number,
    DateOnly PlannedStart,
    Guid? CarrierPartyId,
    string? CarrierName,
    bool Subcontracted,
    int ShipmentCount,
    int UnpricedShipmentCount,
    int PendingExpenseCount,
    string? Currency,
    bool IsMixed,
    decimal? Freight,
    decimal? Cost,
    decimal? Margin,
    decimal? MarginPercent,
    IReadOnlyList<MoneyDto> FreightByCurrency,
    IReadOnlyList<MoneyDto> CostByCurrency);

/// <summary>Para birimi başına toplam (yalnız tek para birimli seferlerden).</summary>
public sealed record ProfitTotalDto(string Currency, int TripCount, decimal Freight, decimal Cost, decimal Margin, decimal? MarginPercent);

public sealed record TripProfitabilityDto(
    DateOnly From,
    DateOnly To,
    int Page,
    int PageSize,
    int TotalCount,
    int MixedCount,
    int NoAmountCount,
    IReadOnlyList<TripProfitRowDto> Items,
    IReadOnlyList<ProfitTotalDto> Totals);

/// <summary>
/// Müşteri x para birimi satırı: tüm navlun, doğrudan (tek müşterili seferlerden) maliyet ve marj, ortak seferlerden dağıtılan navlun ve maliyet ile
/// toplam marj ayrı alanlardır.
/// </summary>
public sealed record CustomerProfitRowDto(
    Guid CustomerPartyId,
    string? Name,
    string Currency,
    int ShipmentCount,
    decimal Freight,
    int DirectTripCount,
    decimal? DirectCost,
    decimal? DirectMargin,
    decimal? DirectMarginPercent,
    int UnallocatedTripCount,
    int AllocatedTripCount,
    decimal? AllocatedFreight,
    decimal? AllocatedCost,
    decimal? TotalMargin,
    decimal? TotalMarginPercent);

/// <summary>
/// <see cref="Allocation"/> istekte açıkça verilen dağıtım tipidir (none, freight, weight, equal); verilmediyse <c>trip</c>: her sefer kendi tipiyle,
/// tipi olmayan sefer <see cref="DefaultAllocation"/> (firma ayarı) ile dağıtılmıştır.
/// </summary>
public sealed record CustomerProfitabilityDto(DateOnly From, DateOnly To, IReadOnlyList<CustomerProfitRowDto> Items, string Allocation, string DefaultAllocation);

/// <summary>
/// Güzergâh (alış/teslim şehir + ülke) x para birimi satırı; maliyet ve marj yalnız tek güzergâhlı seferlerden (doğrudan) gelir.
/// <see cref="LaneCount"/> aynı rotalı etkin güzergâh kaydı sayısıdır; <see cref="LaneId"/> yalnız tek kayıt varsa doludur (güzergâh okuma izni yoksa 0 ve boş).
/// </summary>
public sealed record RouteProfitRowDto(
    string OriginCity,
    string OriginCountry,
    string DestinationCity,
    string DestinationCountry,
    string Currency,
    int ShipmentCount,
    decimal Freight,
    int DirectTripCount,
    decimal? DirectCost,
    decimal? DirectMargin,
    decimal? DirectMarginPercent,
    int UnallocatedTripCount,
    Guid? LaneId,
    int LaneCount,
    int AllocatedTripCount,
    decimal? AllocatedFreight,
    decimal? AllocatedCost,
    decimal? TotalMargin,
    decimal? TotalMarginPercent);

public sealed record RouteProfitabilityDto(DateOnly From, DateOnly To, IReadOnlyList<RouteProfitRowDto> Items, string Allocation, string DefaultAllocation);
