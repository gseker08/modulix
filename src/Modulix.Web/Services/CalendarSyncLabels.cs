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
}
