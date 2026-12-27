using System.Reflection;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>"Günlükler" sayfasının sekme görünürlüğü, adres çözümü ve menü girdisi. Gizlemek yetki değildir; sunucu uygular.</summary>
public class LogTabsTests
{
    private static SessionState Session(params string[] permissions)
    {
        var session = new SessionState(new ApiClient(new HttpClient()));
        Set(session, nameof(SessionState.Access), new MyAccessResponse([], permissions));
        Set(session, nameof(SessionState.User), new MeResponse(Guid.NewGuid(), "a@example.com", "Test", Guid.NewGuid(), [], false));
        return session;
    }

    private static void Set(SessionState session, string property, object value) =>
        typeof(SessionState).GetProperty(property, BindingFlags.Public | BindingFlags.Instance)!.SetValue(session, value);

    [Theory]
    [InlineData(CoreAccess.ReadAudit, "denetim")]
    [InlineData(CoreAccess.ReadImports, "ice-aktarmalar")]
    [InlineData(CoreAccess.RunImports, "ice-aktarmalar")]
    [InlineData(CoreAccess.ReadAutomationLogs, "otomasyon")]
    public void Each_permission_shows_only_its_own_tab_and_the_menu_entry(string permission, string slug)
    {
        SessionState session = Session(permission);

        Assert.Equal([slug], LogTabs.Visible(session).Select(t => t.Slug));
        Assert.Contains(new AppNavigation(session).MenuEntries(AppCatalog.Admin), e => e.App.Id == "admin.logs");
    }

    [Fact]
    public void All_permissions_show_the_three_tabs_in_order()
    {
        SessionState session = Session(CoreAccess.ReadAutomationLogs, CoreAccess.RunImports, CoreAccess.ReadAudit);

        Assert.Equal(["denetim", "ice-aktarmalar", "otomasyon"], LogTabs.Visible(session).Select(t => t.Slug));
        Assert.Single(new AppNavigation(session).MenuEntries(AppCatalog.Admin), e => e.App.Id == "admin.logs");
    }

    [Fact]
    public void Unrelated_permission_gives_no_tab_and_no_menu_entry()
    {
        SessionState session = Session(CoreAccess.ReadAutomation);

        Assert.Empty(LogTabs.Visible(session));
        Assert.Null(LogTabs.Resolve("denetim", session));
        Assert.DoesNotContain(new AppNavigation(session).MenuEntries(AppCatalog.Admin), e => e.App.Id == "admin.logs");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("bilinmeyen")]
    [InlineData("denetim")]
    public void Missing_unknown_or_forbidden_slug_falls_back_to_the_first_permitted_tab(string? slug)
    {
        SessionState session = Session(CoreAccess.RunImports, CoreAccess.ReadAutomationLogs);

        Assert.Equal(LogTabs.Imports, LogTabs.Resolve(slug, session));
        Assert.Equal(LogTabs.Automation, LogTabs.Resolve("otomasyon", session));
    }

    [Theory]
    [InlineData("yonetim/denetim", "yonetim/gunlukler/denetim")]
    [InlineData("yonetim/gunluk", "yonetim/gunlukler/ice-aktarmalar")]
    [InlineData("yonetim/otomasyon/calismalar?kural=1", "yonetim/gunlukler/otomasyon")]
    public void Old_addresses_point_to_the_new_tabs(string old, string target) => Assert.Equal(target, LogTabs.LegacyTarget(old));

    [Theory]
    [InlineData(
        "yonetim/otomasyon/calismalar?kural=3f2c0d54-1a2b-4c3d-8e9f-001122334455",
        "yonetim/gunlukler/otomasyon?kural=3f2c0d54-1a2b-4c3d-8e9f-001122334455")]
    [InlineData("yonetim/denetim", "yonetim/gunlukler/denetim")]
    [InlineData("yonetim/gunluk?sayfa=2#ust", "yonetim/gunlukler/ice-aktarmalar?sayfa=2")]
    public void Old_addresses_keep_their_query(string old, string target) => Assert.Equal(target, LogTabs.LegacyHref(old));

    [Theory]
    [InlineData("yonetim/gunlukler/otomasyon")]
    [InlineData("yonetim/gunluk/yeni")]
    [InlineData("yonetim/otomasyon/calismalar/3f2c0d54-0000-0000-0000-000000000000")]
    public void Log_pages_keep_the_single_menu_entry_active(string route) => Assert.Equal("admin.logs", AppNavigation.Resolve(route)!.Id);

    [Fact]
    public void Automation_rule_pages_stay_under_the_automation_entry() =>
        Assert.Equal("admin.automation", AppNavigation.Resolve("yonetim/otomasyon/sablonlar")!.Id);
}
