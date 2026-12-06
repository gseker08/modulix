namespace Modulix.Shared.Logistics;

/// <summary>Sevkiyatın müşteri takip bağlantısı durumu (oturumlu ekran): özellik açık mı, etkin bağlantı var mı. Belirteç ya da özet dönmez.</summary>
public sealed record TrackingLinkStatusDto(bool Enabled, bool Active, DateTimeOffset? CreatedAt);

/// <summary>Yeni üretilen bağlantı: ham belirteç yalnız bu yanıtta bir kez görünür. <paramref name="Path"/> = <c>/takip/{firma}#{belirteç}</c>.</summary>
public sealed record TrackingLinkIssuedDto(string Token, string Path);

/// <summary>Herkese açık takip sayfasının istek gövdesi; belirteç adreste değil gövdede taşınır.</summary>
public sealed record TrackingViewRequest(string? Token);

/// <summary>Takip sayfasında gösterilen yer: yalnız şehir ve ülke (adres yok).</summary>
public sealed record TrackingPlaceDto(string? City, string? Country);

/// <summary>Aşama çizelgesi adımı; <paramref name="Key"/> kamu durum anahtarıdır.</summary>
public sealed record TrackingStepDto(string Key, bool Done, bool Current);

/// <summary>
/// Herkese açık takip görünümü (BEYAZ LİSTE; sevkiyatta numara alanı olmadığı için numara yoktur): kamu durumu, şehir/ülke, planlanan ve gerçekleşen tarihler, aşama çizelgesi.
/// Navlun, plaka, sürücü, not, müşteri ya da teslim alan adı, kimlik anahtarı ve TenantId bu türe girmez.
/// </summary>
public sealed record ShipmentTrackingViewDto(
    string Status,
    TrackingPlaceDto Origin,
    TrackingPlaceDto Destination,
    DateOnly? PlannedPickup,
    DateOnly? PlannedDelivery,
    DateTimeOffset? DeliveredAt,
    IReadOnlyList<TrackingStepDto> Steps);
