using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Takvim eşitleme panelinin durum seçimi.</summary>
public class CalendarSyncLabelsTests
{
    [Theory]
    [InlineData(false, true, false, false, "hidden")]
    [InlineData(false, true, true, true, "disconnect-only")]
    [InlineData(true, false, true, false, "disconnect-only")]
    [InlineData(true, false, false, false, "not-configured")]
    [InlineData(true, true, false, false, "none")]
    [InlineData(true, true, true, false, "connected")]
    [InlineData(true, true, true, true, "reconnect")]
    public void State_DurumuSecer(bool enabled, bool configured, bool connected, bool needsReconnect, string expected) =>
        Assert.Equal(expected, CalendarSyncLabels.State(
            new CalendarSyncStatusDto(enabled, configured, connected, null, null, null, needsReconnect, null, null)));

    [Theory]
    [InlineData("invalid-grant", "crm.calendar-sync.error.invalid-grant")]
    [InlineData("token-unreadable", "crm.calendar-sync.error.token-unreadable")]
    [InlineData("token-refresh-failed", "crm.calendar-sync.error.token-refresh-failed")]
    [InlineData("rate-limited", "crm.calendar-sync.error.rate-limited")]
    [InlineData("provider-unavailable", "crm.calendar-sync.error.provider-unavailable")]
    [InlineData("event-rejected", "crm.calendar-sync.error.event-rejected")]
    [InlineData("provider-forbidden", "crm.calendar-sync.error.provider-forbidden")]
    [InlineData("baska-kod", "crm.calendar-sync.error.unknown")]
    [InlineData(null, "crm.calendar-sync.error.unknown")]
    public void SyncError_KoduMetneCevirir(string? code, string key) =>
        Assert.Equal(Texts.Get(key), CalendarSyncLabels.SyncError(code));
}
