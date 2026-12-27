using Modulix.Core.Contracts.Records;

namespace Modulix.Modules.Orders.Contracts.Shipping;

/// <summary>Teslimatın kalemi: ad, planlanan miktar ve birim. Fiyat ve tutar yoktur.</summary>
public sealed record ShippableDeliveryLine(string Name, decimal Quantity, string? UnitName)
{
    public Guid OrderLineId { get; init; }

    /// <summary>Kalemin CRM ürünü; serbest kalemde boştur.</summary>
    public Guid? ProductId { get; init; }

    /// <summary>Fiziksel teslim edilen (ürün türü) kalem mi?</summary>
    public bool Deliverable { get; init; }
}

/// <summary>Taşımaya verilebilecek teslimatın görünümü: sipariş ve teslimat numarası, durum bayrakları, müşteri, teslim adresi, planlanan gün, kalemler.</summary>
public sealed record ShippableDelivery(
    Guid OrderId,
    string OrderNumber,
    bool OrderApproved,
    Guid DeliveryId,
    string DeliveryNumber,
    bool DeliveryPlanned,
    Guid? PartyId,
    string? CustomerName,
    string? DeliveryAddress,
    DateOnly PlannedDate,
    IReadOnlyList<ShippableDeliveryLine> Lines)
{
    /// <summary>Teslimat teslim edildi mi?</summary>
    public bool DeliveryDelivered { get; init; }

    /// <summary>Yeniden planlama zincirinde bu teslimattan önceki teslimatlar (yakından uzağa).</summary>
    public IReadOnlyList<Guid> PreviousDeliveryIds { get; init; } = [];
}

/// <summary>
/// Sipariş teslimatının taşıma için okunuşu (ADR-0044). Sipariş modülü kapalıysa "bulunamadı" döner; görünürlük ve veri kapsamı sipariş kayıt
/// boru hattında doğrulanır (<c>orders.read</c>). Tutar izni aranmaz ve tutar döndürülmez.
/// </summary>
public interface IShippableDeliverySource
{
    Task<RecordResult<ShippableDelivery>> GetAsync(Guid deliveryId, CancellationToken cancellationToken);

    /// <summary>Çağıran siparişi görebiliyor mu (modül açık, <c>orders.read</c> ve veri kapsamı)?</summary>
    Task<bool> CanSeeOrderAsync(Guid orderId, CancellationToken cancellationToken);
}
