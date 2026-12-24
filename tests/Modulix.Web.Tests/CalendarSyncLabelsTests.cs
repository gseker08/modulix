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
            new CalendarSyncStatusDto(enabled, configured, connected, null, null, null, needsReconnect)));
}
