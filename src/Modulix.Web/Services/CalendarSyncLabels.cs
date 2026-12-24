using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>Takvim eşitleme panelinin istemci mantığı: bağlantı durumunu gösterilecek duruma çevirir.</summary>
public static class CalendarSyncLabels
{
    /// <summary>
    /// Panel durumu: "hidden" (ayar kapalı), "not-configured" (sağlayıcı tanımsız), "none" (bağlı değil),
    /// "connected" (bağlı), "reconnect" (izin yenilenmeli), "disconnect-only" (ayar kapalı ya da sağlayıcı tanımsız ama
    /// eski bağlantı duruyor: kullanıcı yalnızca kesebilir).
    /// </summary>
    public static string State(CalendarSyncStatusDto status) =>
        status.Connected && (!status.Enabled || !status.Configured) ? "disconnect-only"
        : !status.Enabled ? "hidden"
        : !status.Configured ? "not-configured"
        : !status.Connected ? "none"
        : status.NeedsReconnect ? "reconnect"
        : "connected";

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
        _ => "crm.calendar-sync.error.unknown",
    });
}
