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

    [Fact]
    public void State_KendiSaglayicisiTanimsizsaYalnizKesilir()
    {
        var status = new CalendarSyncStatusDto(true, true, true, "microsoft", null, null, true, null, null,
            [new CalendarProviderStatusDto("google", true), new CalendarProviderStatusDto("microsoft", false)]);

        Assert.Equal("disconnect-only", CalendarSyncLabels.State(status));
        Assert.Equal(["google"], CalendarSyncLabels.ConfiguredProviders(status));
    }

    [Theory]
    [InlineData(false, "crm.calendar-sync.direction.one-way", "crm.calendar-sync.scope-note")]
    [InlineData(true, "crm.calendar-sync.direction.two-way", "crm.calendar-sync.scope-note.two-way")]
    public void Direction_AyaraGoreMetniSecer(bool inbound, string direction, string note)
    {
        var status = new CalendarSyncStatusDto(true, true, true, "google", null, null, false, null, null, Inbound: inbound);

        Assert.Equal(Texts.Get(direction), CalendarSyncLabels.Direction(status));
        Assert.Equal(Texts.Get(note), CalendarSyncLabels.ScopeNote(status));
    }

    [Theory]
    [InlineData("google", "crm.calendar-sync.provider.google")]
    [InlineData("microsoft", "crm.calendar-sync.provider.microsoft")]
    [InlineData(null, "crm.calendar-sync.provider.unknown")]
    public void ProviderName_AdiCevirir(string? provider, string key) =>
        Assert.Equal(Texts.Get(key), CalendarSyncLabels.ProviderName(provider));

    [Theory]
    [InlineData("invalid-grant", "crm.calendar-sync.error.invalid-grant")]
    [InlineData("token-unreadable", "crm.calendar-sync.error.token-unreadable")]
    [InlineData("token-refresh-failed", "crm.calendar-sync.error.token-refresh-failed")]
    [InlineData("rate-limited", "crm.calendar-sync.error.rate-limited")]
    [InlineData("provider-unavailable", "crm.calendar-sync.error.provider-unavailable")]
    [InlineData("event-rejected", "crm.calendar-sync.error.event-rejected")]
    [InlineData("provider-forbidden", "crm.calendar-sync.error.provider-forbidden")]
    [InlineData("modulix-calendar-failed", "crm.calendar-sync.error.modulix-calendar-failed")]
    [InlineData("modulix-calendar-missing", "crm.calendar-sync.error.modulix-calendar-missing")]
    [InlineData("baska-kod", "crm.calendar-sync.error.unknown")]
    [InlineData(null, "crm.calendar-sync.error.unknown")]
    public void SyncError_KoduMetneCevirir(string? code, string key) =>
        Assert.Equal(Texts.Get(key), CalendarSyncLabels.SyncError(code));

    [Fact]
    public void Modulix_BilgiVeUyarilariSecer()
    {
        var status = new CalendarSyncStatusDto(true, true, true, "google", null, null, false, null, null, Inbound: true,
            CreatesFromCalendar: true);

        Assert.Equal(Texts.Get("crm.calendar-sync.create-note"), CalendarSyncLabels.CreateNote(status));
        Assert.Empty(CalendarSyncLabels.ModulixWarnings(status));
        Assert.Null(CalendarSyncLabels.CreateNote(status with { CreatesFromCalendar = false }));

        CalendarSyncStatusDto limited = status with { NeedsExtraPermission = true };
        Assert.Null(CalendarSyncLabels.CreateNote(limited));
        Assert.Equal([Texts.Get("crm.calendar-sync.needs-permission")], CalendarSyncLabels.ModulixWarnings(limited));

        CalendarSyncStatusDto missing = status with { ModulixCalendarMissing = true, LastSyncError = "modulix-calendar-missing" };
        Assert.Equal([Texts.Get("crm.calendar-sync.error.modulix-calendar-missing")], CalendarSyncLabels.ModulixWarnings(missing));
        Assert.False(CalendarSyncLabels.ShowsSyncError(missing));
        Assert.True(CalendarSyncLabels.ShowsSyncError(missing with { LastSyncError = "rate-limited" }));
    }
}
