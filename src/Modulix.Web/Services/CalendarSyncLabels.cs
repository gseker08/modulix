using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>Takvim eşitleme panelinin istemci mantığı: bağlantı durumunu gösterilecek duruma çevirir.</summary>
public static class CalendarSyncLabels
{
    /// <summary>
    /// Panel durumu: "hidden" (ayar kapalı), "not-configured" (sağlayıcı tanımsız), "none" (bağlı değil),
    /// "connected" (bağlı), "reconnect" (izin yenilenmeli), "disconnect-only" (ayar kapalı ya da sağlayıcı tanımsız ama
    /// eski bağlantı duruyor: kullanıcı yalnızca kesebilir). Başka sağlayıcı tanımlı olsa da bağlantının kendi sağlayıcısı
    /// tanımsızsa yeniden bağlanılamaz; o durumda da "disconnect-only" döner.
    /// </summary>
    public static string State(CalendarSyncStatusDto status) =>
        status.Connected && (!status.Enabled || !status.Configured || !OwnProviderConfigured(status)) ? "disconnect-only"
        : !status.Enabled ? "hidden"
        : !status.Configured ? "not-configured"
        : !status.Connected ? "none"
        : status.NeedsReconnect ? "reconnect"
        : "connected";

    /// <summary>Eşitlemenin yönü: firma takvimden güncellemeyi açtıysa çift yön, değilse tek yön.</summary>
    public static string Direction(CalendarSyncStatusDto status) =>
        Texts.Get(status.Inbound ? "crm.calendar-sync.direction.two-way" : "crm.calendar-sync.direction.one-way");

    /// <summary>Panelin altındaki açıklama: neyin hangi yönde aktarıldığı.</summary>
    public static string ScopeNote(CalendarSyncStatusDto status) =>
        Texts.Get(status.Inbound ? "crm.calendar-sync.scope-note.two-way" : "crm.calendar-sync.scope-note");

    /// <summary>Modulix takviminden aktivite oluşturma açıksa ve bağlantı çalışıyorsa bilgi metni; değilse null.</summary>
    public static string? CreateNote(CalendarSyncStatusDto status) =>
        State(status) == "connected" && status is { CreatesFromCalendar: true, NeedsExtraPermission: false, ModulixCalendarMissing: false }
            ? Texts.Get("crm.calendar-sync.create-note")
            : null;

    /// <summary>Modulix takvimine ilişkin uyarılar; yeniden bağlanma durumunda üstteki uyarı yeterlidir.</summary>
    public static IEnumerable<string> ModulixWarnings(CalendarSyncStatusDto status)
    {
        if (State(status) != "connected")
        {
            yield break;
        }

        if (status.NeedsExtraPermission)
        {
            yield return Texts.Get("crm.calendar-sync.needs-permission");
        }

        if (status.ModulixCalendarMissing)
        {
            yield return Texts.Get("crm.calendar-sync.error.modulix-calendar-missing");
        }
    }

    /// <summary>Son hata ayrıca uyarı olarak çizilmeli mi: kayıp takvim uyarısı zaten gösteriliyorsa yinelenmez.</summary>
    public static bool ShowsSyncError(CalendarSyncStatusDto status) =>
        State(status) == "connected" && !string.IsNullOrEmpty(status.LastSyncError)
        && !(status.ModulixCalendarMissing && status.LastSyncError == "modulix-calendar-missing");

    /// <summary>Bağlanma düğmesi çizilecek (bu kurulumda yapılandırılmış) sağlayıcılar.</summary>
    public static IEnumerable<string> ConfiguredProviders(CalendarSyncStatusDto status) =>
        status.Providers?.Where(p => p.Configured).Select(p => p.Key) ?? [];

    /// <summary>Sağlayıcı anahtarının ekranda gösterilen adı.</summary>
    public static string ProviderName(string? provider) => Texts.Get(provider switch
    {
        "google" => "crm.calendar-sync.provider.google",
        "microsoft" => "crm.calendar-sync.provider.microsoft",
        _ => "crm.calendar-sync.provider.unknown",
    });

    /// <summary>Sağlayıcının bağlanma düğmesi metni.</summary>
    public static string ConnectText(string provider) =>
        Texts.Get(provider == "microsoft" ? "crm.calendar-sync.connect.microsoft" : "crm.calendar-sync.connect");

    private static bool OwnProviderConfigured(CalendarSyncStatusDto status) =>
        status.Providers?.FirstOrDefault(p => p.Key == status.Provider) is not { Configured: false };

    /// <summary>Son eşitleme hatasının sabit kodunu uyarı metnine çevirir; bilinmeyen kod genel metni alır.</summary>
    public static string SyncError(string? code) => Texts.Get(code switch
    {
        "invalid-grant" => "crm.calendar-sync.error.invalid-grant",
        "token-unreadable" => "crm.calendar-sync.error.token-unreadable",
        "token-refresh-failed" => "crm.calendar-sync.error.token-refresh-failed",
        "rate-limited" => "crm.calendar-sync.error.rate-limited",
        "provider-unavailable" => "crm.calendar-sync.error.provider-unavailable",
        "event-rejected" => "crm.calendar-sync.error.event-rejected",
        "provider-forbidden" => "crm.calendar-sync.error.provider-forbidden",
        "inbound-read-failed" => "crm.calendar-sync.error.inbound-read-failed",
        "inbound-backlog" => "crm.calendar-sync.error.inbound-backlog",
        "modulix-calendar-failed" => "crm.calendar-sync.error.modulix-calendar-failed",
        "modulix-calendar-missing" => "crm.calendar-sync.error.modulix-calendar-missing",
        _ => "crm.calendar-sync.error.unknown",
    });
}
