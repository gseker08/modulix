namespace Modulix.Shared.Logistics;

// Sipariş teslimatından taşıma talebi açma köprüsü (ADR-0038). Fiyat, tutar ve ödeme bu sözleşmede hiç yer almaz.

/// <summary>Siparişin teslimatından açılmış taşıma talebi (yalnızca çağıranın görebildikleri). <paramref name="IsActive"/>: talep sürüyor.</summary>
public sealed record OrderTransportRequestDto(
    Guid Id,
    Guid DeliveryId,
    string Status,
    string? PickupCity,
    string? DeliveryCity,
    DateOnly? PickupDate,
    bool IsActive);

/// <summary>
/// Önizleme: sipariş ve teslimat, müşteri, teslimat adresi, planlanan gün, talebe ön doldurulacak yük tanımı ve not.
/// <paramref name="HasActiveRequest"/> tenant genelidir; <paramref name="ExistingRequests"/> yalnızca çağıranın görebildikleridir.
/// </summary>
public sealed record TransportRequestFromOrderPreviewDto(
    Guid OrderId,
    string OrderNumber,
    Guid DeliveryId,
    string DeliveryNumber,
    bool OrderApproved,
    bool DeliveryPlanned,
    Guid? CustomerPartyId,
    string? CustomerName,
    string? DeliveryAddress,
    DateOnly PlannedDate,
    string CargoDescription,
    string Notes,
    bool HasActiveRequest,
    IReadOnlyList<OrderTransportRequestDto> ExistingRequests);

/// <summary>
/// Talep açma isteği. Müşteri siparişten gelir (istekte yoktur). Boş bırakılan <c>CargoDescription</c> siparişten doldurulur.
/// <c>Notes</c> ve <c>DeliveryAddress</c> istekte hiç yoksa (null) siparişten doldurulur; açıkça boş gönderilirse boş kalır.
/// </summary>
public sealed record CreateTransportRequestFromOrderRequest(
    string? TransportModeKey = null,
    string? PickupCity = null,
    string? PickupCountry = null,
    string? PickupAddress = null,
    string? DeliveryCity = null,
    string? DeliveryCountry = null,
    string? DeliveryAddress = null,
    DateOnly? PickupDate = null,
    DateOnly? DeliveryBy = null,
    Guid? SenderPartyId = null,
    Guid? ReceiverPartyId = null,
    string? CargoDescription = null,
    decimal? WeightKg = null,
    decimal? VolumeM3 = null,
    int? PalletCount = null,
    decimal? LoadingMeters = null,
    bool Hazardous = false,
    string? Notes = null);
