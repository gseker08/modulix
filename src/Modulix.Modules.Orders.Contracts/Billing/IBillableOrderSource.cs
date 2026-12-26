using Modulix.Core.Contracts.Records;

namespace Modulix.Modules.Orders.Contracts.Billing;

/// <summary>Faturalanabilir sipariş kalemi. Miktar etkin miktardır (iptal düşülmüş); Net etkin miktarın vergisiz tutarıdır.</summary>
public sealed record BillableOrderLine(
    Guid Id,
    int Position,
    string Name,
    string? ProductCode,
    string? UnitName,
    decimal Quantity,
    decimal Net,
    decimal TaxRatePercent,
    Guid? ParentLineId,
    bool IsBillable)
{
    /// <summary>Teslimata göre faturalanabilecek en çok toplam miktar (ürün kalemi ya da ürün bileşenli paket); null ise teslim sınırı yoktur.</summary>
    public decimal? DeliveredLimit { get; init; }
}

/// <summary>Faturalanabilir sipariş görünümü (yalnız Onaylı ve Kapalı siparişler).</summary>
public sealed record BillableOrder(
    Guid Id,
    string Number,
    Guid PartyId,
    string Status,
    string Currency,
    bool PriceIncludesTax,
    IReadOnlyList<BillableOrderLine> Lines);

/// <summary>
/// Siparişin fatura için okunuşu (ADR-0044). Görünürlük ve veri kapsamı sipariş kayıt boru hattında doğrulanır; tutarları görme izni
/// (<c>orders.financials.read</c>) yoksa izin hatası döner.
/// </summary>
public interface IBillableOrderSource
{
    Task<RecordResult<BillableOrder>> GetAsync(Guid orderId, CancellationToken cancellationToken);
}
