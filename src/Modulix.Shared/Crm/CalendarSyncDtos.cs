namespace Modulix.Shared.Crm;

/// <summary>
/// Kullanıcının takvim eşitleme durumu; belirteç hiçbir zaman burada dönmez. <see cref="LastSyncError"/> sabit bir koddur: <c>invalid-grant</c>,
/// <c>token-unreadable</c>, <c>token-refresh-failed</c>, <c>rate-limited</c>, <c>provider-unavailable</c>, <c>event-rejected</c>.
/// <see cref="Inbound"/> firmanın takvimden CRM'e güncellemeyi açtığını gösterir. <see cref="CreatesFromCalendar"/> Modulix takviminden aktivite
/// oluşturmanın açık olduğunu, <see cref="NeedsExtraPermission"/> bunun için hesabın kesilip yeniden bağlanması gerektiğini,
/// <see cref="ModulixCalendarMissing"/> Modulix takviminin sağlayıcıda bulunamadığını gösterir.
/// </summary>
public sealed record CalendarSyncStatusDto(
    bool Enabled, bool Configured, bool Connected, string? Provider, string? AccountEmail, DateTimeOffset? ConnectedAt, bool NeedsReconnect,
    DateTimeOffset? LastSyncedAt, string? LastSyncError, IReadOnlyList<CalendarProviderStatusDto>? Providers = null, bool Inbound = false,
    bool CreatesFromCalendar = false, bool NeedsExtraPermission = false, bool ModulixCalendarMissing = false);

/// <summary>Takvim sağlayıcısı (<c>google</c> ya da <c>microsoft</c>) ve bu kurulumda yapılandırılıp yapılandırılmadığı.</summary>
public sealed record CalendarProviderStatusDto(string Key, bool Configured);

/// <summary>Kullanıcının yönlendirileceği sağlayıcı yetkilendirme adresi.</summary>
public sealed record CalendarSyncConnectDto(string AuthorizationUrl);

/// <summary>Sağlayıcıdan dönen kod ve durum.</summary>
public sealed record CompleteCalendarSyncRequest(string? Code, string? State);
