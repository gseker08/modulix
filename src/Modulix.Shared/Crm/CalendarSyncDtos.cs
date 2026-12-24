namespace Modulix.Shared.Crm;

/// <summary>Kullanıcının takvim eşitleme durumu; belirteç hiçbir zaman burada dönmez.</summary>
public sealed record CalendarSyncStatusDto(
    bool Enabled, bool Configured, bool Connected, string? Provider, string? AccountEmail, DateTimeOffset? ConnectedAt, bool NeedsReconnect);

/// <summary>Kullanıcının yönlendirileceği sağlayıcı yetkilendirme adresi.</summary>
public sealed record CalendarSyncConnectDto(string AuthorizationUrl);

/// <summary>Sağlayıcıdan dönen kod ve durum.</summary>
public sealed record CompleteCalendarSyncRequest(string? Code, string? State);
