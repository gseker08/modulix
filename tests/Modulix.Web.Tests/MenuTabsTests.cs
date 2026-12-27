using System.Reflection;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Hr;
using Modulix.Shared.Warehouse;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>
/// Menü sekmeleri: route'u olmayan alt uygulama (sekme ev sahibi) menüde tek satırdır, bağlı ekranlar sayfada sekmedir.
/// İzin, modül ve rol menü düzeni sekme düzeyinde uygulanır; gizlemek yetkilendirme değildir.
/// </summary>
public class MenuTabsTests
{
    private static readonly Guid RoleA = Guid.Parse("00000000-0000-0000-0000-00000000000a");

    private static AppNavigation Nav(string[] modules, string[] permissions, params RoleMenuRowDto[] layout)
    {
        SessionState session = new(new ApiClient(new HttpClient()));
        Set(session, nameof(SessionState.Access), new MyAccessResponse(modules, permissions) { MenuLayout = layout });
        Set(session, nameof(SessionState.User), new MeResponse(Guid.NewGuid(), "a@example.com", "Test", Guid.NewGuid(), [], false));
        return new AppNavigation(session);
    }

    private static void Set(SessionState session, string property, object value) =>
        typeof(SessionState).GetProperty(property, BindingFlags.Public | BindingFlags.Instance)!.SetValue(session, value);

    private static readonly string[] Modules = [HrAccess.ModuleKey, WarehouseAccess.ModuleKey];

    private static string[] AllPermissions =>
        [.. AppCatalog.All.Where(a => a.ModuleKey is not null && Modules.Contains(a.ModuleKey))
            .SelectMany(a => (a.AnyPermission ?? []).Append(a.Permission)).OfType<string>().Distinct()];

    private static MenuEntry? Row(AppNavigation nav, string rootId, string id) =>
        nav.MenuSections(rootId).SelectMany(s => s.Entries).SingleOrDefault(e => e.App.Id == id);

    [Fact]
    public void Full_access_shows_nine_hr_rows_and_four_warehouse_rows()
    {
        AppNavigation nav = Nav(Modules, AllPermissions);

        Assert.Equal(
            ["hr.company", "hr.people", "hr.self", "hr.leave-admin", "hr.expense-claims", "hr.assets", "hr.onboarding", "hr.content-admin", "hr.payroll"],
            nav.MenuSections(AppCatalog.Hr).SelectMany(s => s.Entries).Select(e => e.App.Id));
        Assert.Equal(
            ["warehouse.dashboard", "warehouse.structure", "warehouse.stock", "warehouse.customs"],
            nav.MenuSections(AppCatalog.Warehouse).SelectMany(s => s.Entries).Select(e => e.App.Id));
        Assert.Equal("ik/izinlerim", Row(nav, AppCatalog.Hr, "hr.self")!.Link);

        TabSet tabs = nav.TabsFor("ik/izinlerim?yil=2027")!;
        Assert.Equal(("hr.self", "hr.my-leaves"), (tabs.Host.Id, tabs.Active.Id));
        Assert.Equal(["hr.my-leaves", "hr.my-expenses", "hr.my-payslips", "hr.my-assets", "hr.my-tasks"], tabs.Tabs.Select(t => t.App.Id));

        MenuContext menu = nav.Context("ik/pusulalarim")!;
        Assert.Equal(("hr.self", "hr.my-payslips"), (menu.Active.Id, menu.Tab!.Id));
        Assert.Equal(5, menu.Tabs.Count);
    }

    [Fact]
    public void Tabs_and_rows_follow_the_permissions_of_the_user()
    {
        AppNavigation nav = Nav(Modules, [HrAccess.LeavesRequest, HrAccess.ExpensesRequest]);

        Assert.Equal(["hr.my-leaves", "hr.my-expenses"], nav.TabsFor("ik/izinlerim")!.Tabs.Select(t => t.App.Id));
        Assert.Null(Row(nav, AppCatalog.Hr, "hr.people"));
        Assert.Null(nav.TabsFor("ik/rehber"));
        Assert.DoesNotContain(nav.Roots(), r => r.Id == AppCatalog.Warehouse);
    }

    [Fact]
    public void Module_that_is_not_enabled_for_the_tenant_has_no_tabs()
    {
        // Tenant izolasyonu: izin olsa da etkin firmada modül kapalıysa ne satır ne sekme vardır.
        AppNavigation nav = Nav([WarehouseAccess.ModuleKey], AllPermissions);

        Assert.Null(nav.TabsFor("ik/izinlerim"));
        Assert.DoesNotContain(nav.Roots(), r => r.Id == AppCatalog.Hr);
        Assert.Empty(nav.MenuEntries(AppCatalog.Hr));
    }

    [Fact]
    public void Role_layout_hides_and_orders_tabs_and_drops_an_empty_row()
    {
        // Eskiden menüde gizlenmiş ekran sekme olarak da görünmez.
        AppNavigation hidden = Nav(Modules, AllPermissions, new RoleMenuRowDto(RoleA, "hr.announcements", null, true));
        Assert.DoesNotContain("hr.announcements", hidden.TabsFor("ik/anketler")!.Tabs.Select(t => t.App.Id));
        Assert.Equal("ik/anketler", Row(hidden, AppCatalog.Hr, "hr.company")!.Link);

        // Gizlenmiş ekran doğrudan adresle açılırsa etkin sekmesi olmayan çubuk çizilmez.
        Assert.Null(hidden.TabsFor("ik/duyurular"));

        AppNavigation ordered = Nav(Modules, AllPermissions, new RoleMenuRowDto(RoleA, "hr.directory", 1, false));
        Assert.Equal("ik/rehber", Row(ordered, AppCatalog.Hr, "hr.people")!.Link);
        Assert.Equal("hr.directory", ordered.TabsFor("ik/calisanlar")!.Tabs[0].App.Id);

        AppNavigation empty = Nav(Modules, AllPermissions,
            new(RoleA, "hr.checklists", null, true), new(RoleA, "hr.checklist-templates", null, true));
        Assert.Null(Row(empty, AppCatalog.Hr, "hr.onboarding"));
        Assert.DoesNotContain(empty.Screens(AppCatalog.Hr), e => e.App.Id == "hr.checklists");
    }

    [Fact]
    public void Detail_page_has_no_tab_bar_but_keeps_the_host_row_active()
    {
        AppNavigation nav = Nav(Modules, AllPermissions);
        string path = $"ik/calisanlar/{Guid.NewGuid()}";

        Assert.Null(nav.TabsFor(path));
        MenuContext menu = nav.Context(path)!;
        Assert.Equal(("hr.people", "hr.employees"), (menu.Active.Id, menu.Tab!.Id));
    }

    [Fact]
    public void Editable_menus_list_hosts_with_their_tabs_regardless_of_permissions()
    {
        AppNavigation nav = Nav(Modules, []);

        EditableMenu hr = Assert.Single(nav.EditableMenus(), m => m.Root.Id == AppCatalog.Hr);
        Assert.Contains("hr.self", hr.Sections.SelectMany(s => s.Entries).Select(e => e.App.Id));
        Assert.Equal(5, nav.EditableTabs("hr.self").Count);
        Assert.Empty(nav.EditableTabs("hr.assets"));
    }

    [Fact]
    public void Every_tab_host_has_members_and_every_screen_keeps_its_route()
    {
        List<AppDefinition> hosts = [.. AppCatalog.All.Where(AppNavigation.IsTabHost)];

        Assert.All(hosts, h => Assert.Contains(AppCatalog.All, a => a.MenuParentId == h.Id && a.ParentId == h.ParentId));
        Assert.All(AppCatalog.All.Where(a => a.MenuParentId is not null), a => Assert.NotNull(a.Route));
    }
}
