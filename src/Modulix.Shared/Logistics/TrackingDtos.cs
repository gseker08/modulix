namespace Modulix.Shared.Logistics;

/// <summary>Sevkiyatın müşteri takip bağlantısı durumu (oturumlu ekran): özellik açık mı, etkin bağlantı var mı. Belirteç ya da özet dönmez.
/// <paramref name="NotifyEnabled"/>: müşteriye durum e-postası açık mı; <paramref name="NotifyEmail"/> yalnız sevkiyat yazma iznine sahip olana döner.</summary>
public sealed record TrackingLinkStatusDto(bool Enabled, bool Active, DateTimeOffset? CreatedAt, bool NotifyEnabled = false, string? NotifyEmail = null);

/// <summary>Bağlantı üretme isteği (gövde isteğe bağlı): <paramref name="NotifyEmail"/> doluysa durum değişince müşteriye e-posta gider.</summary>
public sealed record TrackingLinkIssueRequest(string? NotifyEmail);

/// <summary>Takip e-postası adresi değiştirme isteği; <paramref name="Email"/> boşsa bildirim kapanır.</summary>
public sealed record TrackingNotifyRequest(string? Email);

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
