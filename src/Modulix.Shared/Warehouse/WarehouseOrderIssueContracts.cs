namespace Modulix.Shared.Warehouse;

/// <summary>Kalemle eşleşen (ürün bağı olan, etkin) stok kartı. <see cref="UnitMatches"/>: stok birimi sipariş birimiyle aynı.</summary>
public sealed record OrderStockIssueItemDto(Guid StockItemId, string Code, string Name, string UnitKey, string UnitName, bool UnitMatches);

/// <summary>Kalem için daha önce çıkmış net miktar (teslimat zinciri), stok birimi bazında.</summary>
public sealed record OrderStockIssuedQuantityDto(string UnitKey, string UnitName, decimal Quantity, bool UnitMatches);

/// <summary>
/// Teslimatın ürün kalemi. <see cref="IssuedQuantity"/> sipariş birimiyle eşleşen net çıkıştır; <see cref="SuggestedQuantity"/> yalnızca
/// eşleşen kartın birimi sipariş birimiyle aynıysa dolar (kalan miktar).
/// </summary>
public sealed record OrderStockIssueLineDto(
    Guid OrderLineId, string Name, Guid? ProductId, decimal PlannedQuantity, string? UnitName, decimal IssuedQuantity, decimal? SuggestedQuantity,
    Guid? SelectedStockItemId, IReadOnlyList<OrderStockIssueItemDto> MatchedItems, IReadOnlyList<OrderStockIssuedQuantityDto> Issued);

/// <summary>Teslimattan depo çıkışı önizlemesi. Fiyat ve tutar yoktur.</summary>
public sealed record OrderStockIssuePreviewDto(
    Guid OrderId, string OrderNumber, Guid DeliveryId, string DeliveryNumber, bool OrderApproved, bool DeliveryOpen, bool DeliveryDelivered,
    string? CustomerName, DateOnly PlannedDate, IReadOnlyList<OrderStockIssueLineDto> Lines);

/// <summary>Bir partinin bir lokasyondaki çıkış yapılabilecek bakiyesi.</summary>
public sealed record OrderStockIssueSourceDto(Guid LotId, string LotNo, string? OwnerName, Guid LocationId, string LocationCode, decimal Quantity);

/// <summary>Stok kartının çıkış kaynakları.</summary>
public sealed record OrderStockIssueSourcesDto(
    Guid StockItemId, string Code, string Name, string UnitKey, string UnitName, IReadOnlyList<OrderStockIssueSourceDto> Sources);

public sealed record OrderStockIssueLineRequest(Guid OrderLineId, Guid LotId, Guid LocationId, decimal Quantity);

/// <summary>Depodan çıkış isteği: satırlar ya hepsi ya hiçbiri yazılır; <see cref="IdempotencyKey"/> zorunludur.</summary>
public sealed record CreateOrderStockIssueRequest(Guid IdempotencyKey, IReadOnlyList<OrderStockIssueLineRequest>? Lines, string? DocumentReference = null);

public sealed record OrderStockIssueResultDto(IReadOnlyList<Guid> MovementIds);

/// <summary>Sipariş ekranındaki "depodan çıktı" satırı: teslimat, kalem ve stok kartı bazında net miktar.</summary>
public sealed record OrderStockIssueSummaryDto(
    Guid DeliveryId, Guid OrderLineId, Guid StockItemId, string StockItemCode, string StockItemName, string UnitKey, string UnitName,
    decimal Quantity, DateTimeOffset LastIssuedAt);
