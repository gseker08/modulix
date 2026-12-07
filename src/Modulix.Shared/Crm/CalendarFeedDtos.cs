namespace Modulix.Shared.Crm;

/// <summary>Kullanıcının takvim aboneliği durumu; adres ve belirteç hiçbir zaman burada dönmez.</summary>
public sealed record CalendarFeedStatusDto(bool Enabled, bool Active, DateTimeOffset? CreatedAt, DateTimeOffset? ExpiresAt);

/// <summary>Yeni üretilen takvim aboneliği: tam adres yalnız bu yanıtta görünür.</summary>
public sealed record CalendarFeedIssuedDto(string Url, DateTimeOffset ExpiresAt);
