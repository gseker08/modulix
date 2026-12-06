namespace Modulix.Shared.Logistics;

// Kabul edilmiş CRM teklifinden taşıma talebi açma köprüsü (ADR-0038, "tekliften taşıma talebi"). Fiyat, indirim ve koşul bu sözleşmede hiç
// yer almaz: navlun hassas alandır ve talepte tutulmaz.

/// <summary>Teklifin açılmış taşıma talebi (yalnızca çağıranın görebildikleri).</summary>
public sealed record ExistingTransportRequestDto(Guid Id, string? PickupCity, string? DeliveryCity, DateOnly? PickupDate, string Status);

/// <summary>
/// Önizleme: teklif no, revizyon, başlık, müşteri, teslimat adresi ve kalem adları ile talebe ön doldurulacak yük tanımı ve not.
/// <paramref name="CustomerLinked"/> false ise talep açılamaz (teklifin müşterisi ortak müşteri kaydıyla eşleşmemiş).
/// </summary>
public sealed record TransportRequestFromQuotePreviewDto(
    Guid QuoteId,
    string QuoteNumber,
    int RevisionNo,
    string Title,
    Guid? CustomerPartyId,
    string? CustomerName,
    bool CustomerLinked,
    string? DeliveryAddress,
    IReadOnlyList<string> LineNames,
    string CargoDescription,
    string Notes,
    IReadOnlyList<ExistingTransportRequestDto> ExistingRequests);

/// <summary>
/// Talep açma isteği. Müşteri tekliften gelir (istekte yoktur). <paramref name="RequestKey"/> 8-32 harf/rakamdır; aynı anahtarla yeniden gönderim
/// ikinci talep açmaz (409). Boş bırakılan <c>CargoDescription</c> ve <c>Notes</c> tekliften ön doldurulur.
/// </summary>
public sealed record CreateTransportRequestFromQuoteRequest(
    string? RequestKey = null,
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
