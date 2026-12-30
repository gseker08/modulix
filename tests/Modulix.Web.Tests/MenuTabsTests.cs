using System.Reflection;
using Modulix.Shared.Accounting;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Contracts;
using Modulix.Shared.Crm;
using Modulix.Shared.Fleet;
using Modulix.Shared.Hr;
using Modulix.Shared.Logistics;
using Modulix.Shared.Marketing;
using Modulix.Shared.Orders;
using Modulix.Shared.Support;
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
    public void Full_access_shows_nine_hr_rows_and_five_warehouse_rows()
    {
        AppNavigation nav = Nav(Modules, AllPermissions);

        Assert.Equal(
            ["hr.company", "hr.people", "hr.self", "hr.leave-admin", "hr.expense-claims", "hr.assets", "hr.onboarding", "hr.content-admin", "hr.payroll"],
            nav.MenuSections(AppCatalog.Hr).SelectMany(s => s.Entries).Select(e => e.App.Id));
        Assert.Equal(
            ["warehouse.dashboard", "warehouse.structure", "warehouse.dock-hub", "warehouse.stock", "warehouse.customs"],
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

    private static AppNavigation AdminNav(string[] permissions, bool platformAdmin = false)
    {
        SessionState session = new(new ApiClient(new HttpClient()));
        Set(session, nameof(SessionState.Access), new MyAccessResponse([CrmAccess.ModuleKey], permissions));
        Set(session, nameof(SessionState.User), new MeResponse(Guid.NewGuid(), "a@example.com", "Test", Guid.NewGuid(), [], platformAdmin));
        return new AppNavigation(session);
    }

    private static string[] FullAdmin =>
        [.. CoreAccess.AdministrationPermissions
            .Concat(AppCatalog.All.Where(a => a.Id == AppCatalog.Admin || a.ParentId == AppCatalog.Admin || a.HostId == AppCatalog.Admin)
                .SelectMany(a => (a.AnyPermission ?? []).Append(a.Permission)).OfType<string>())
            .Distinct()];

    [Fact]
    public void Full_access_shows_fourteen_admin_rows_and_six_platform_rows()
    {
        AppNavigation nav = AdminNav(FullAdmin, platformAdmin: true);

        Assert.Equal(
            ["admin.home", "admin.users", "admin.roles", "admin.org", "admin.organization", "admin.definitions", "admin.customization",
                "admin.automation-hub", "admin.messaging", "admin.integrations", "admin.logs", AppCatalog.SystemJobs, AppCatalog.DataManagement,
                "admin.system-announcements"],
            nav.MenuSections(AppCatalog.Admin).SelectMany(s => s.Entries).Select(e => e.App.Id));
        Assert.Equal(
            ["platform.home", "platform.tenants", "platform.licensing", "platform.catalogs", "platform.system-announcements", "platform.events"],
            nav.MenuSections(AppCatalog.Platform).SelectMany(s => s.Entries).Select(e => e.App.Id));
        Assert.Equal(
            ["admin.companies", "admin.business-units", "admin.positions", "admin.teams"],
            nav.TabsFor("yonetim/ekipler")!.Tabs.Select(t => t.App.Id));
        Assert.Equal(
            ["platform.sectors", "platform.industries", "platform.gtip", "platform.regime-profiles"],
            nav.TabsFor("platform/gtip")!.Tabs.Select(t => t.App.Id));
        Assert.Equal(["admin.settings", "admin.usage"], nav.Tabs("admin.organization").Select(t => t.App.Id));
    }

    [Fact]
    public void Holiday_permission_alone_shows_definitions_with_a_single_tab()
    {
        AppNavigation nav = AdminNav([CoreAccess.ManageHolidays]);

        Assert.Equal("yonetim/resmi-tatiller", Row(nav, AppCatalog.Admin, "admin.definitions")!.Link);
        Assert.Equal(["admin.holidays"], nav.TabsFor("yonetim/resmi-tatiller")!.Tabs.Select(t => t.App.Id));
        Assert.Null(nav.TabsFor("yonetim/doviz-kurlari"));
    }

    [Fact]
    public void Templates_has_no_tab_bar_when_administration_is_not_visible()
    {
        AppNavigation nav = AdminNav([CoreAccess.ReadTemplates]);

        Assert.Null(nav.TabsFor("yonetim/sablonlar"));
        Assert.Equal([AppCatalog.Templates], nav.Roots().Select(r => r.Id));
        Assert.Null(nav.Context("yonetim/sablonlar")!.Tab);
    }

    [Fact]
    public void Templates_is_a_tab_of_the_messaging_row_when_administration_is_visible()
    {
        AppNavigation nav = AdminNav([CoreAccess.ManageTemplates, CoreAccess.ReadEmail, CoreAccess.ReadCommunication]);

        TabSet tabs = nav.TabsFor("yonetim/sablonlar")!;
        Assert.Equal("admin.messaging", tabs.Host.Id);
        Assert.Equal([AppCatalog.Templates, AppCatalog.Email, "admin.communication"], tabs.Tabs.Select(t => t.App.Id));
        Assert.Null(Row(nav, AppCatalog.Admin, AppCatalog.Templates));
        MenuContext menu = nav.Context("yonetim/sablonlar")!;
        Assert.Equal((AppCatalog.Admin, "admin.messaging", AppCatalog.Templates), (menu.Root.Id, menu.Active.Id, menu.Tab!.Id));
    }

    [Fact]
    public void Platform_tabs_are_not_visible_without_platform_administrator()
    {
        // Yetki: platform ev sahipleri ve sekmeleri yalnızca platform yöneticisine görünür.
        AppNavigation nav = AdminNav(FullAdmin);

        Assert.Null(nav.TabsFor("platform/planlar"));
        Assert.Empty(nav.Tabs("platform.licensing"));
        Assert.DoesNotContain(nav.Roots(), r => r.Id == AppCatalog.Platform);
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

    private static readonly string[] CrmModules =
        [CrmAccess.ModuleKey, ContractsAccess.ModuleKey, OrdersAccess.ModuleKey, MarketingAccess.ModuleKey];

    private static string[] FullCrm =>
        [.. AppCatalog.All.Where(a => a.ModuleKey is not null && CrmModules.Contains(a.ModuleKey))
            .SelectMany(a => (a.AnyPermission ?? []).Append(a.Permission).Concat(a.AllPermissions ?? [])).OfType<string>().Distinct()];

    private static List<string> CrmRows(AppNavigation nav) =>
        [.. nav.MenuSections(AppCatalog.Crm).SelectMany(s => s.Entries).Select(e => e.App.Id)];

    [Fact]
    public void Full_access_shows_twenty_eight_crm_rows()
    {
        AppNavigation nav = Nav(CrmModules, FullCrm);

        Assert.Equal(28, CrmRows(nav).Count);
        Assert.Equal(
            ["crm.leads", "crm.opportunities", "crm.quotes", "crm.contracts-hub", "orders.list", "crm.sales-resources", "crm.outreach"],
            nav.MenuSections(AppCatalog.Crm).Single(s => s.Group!.Id == AppCatalog.CrmSalesGroup).Entries.Select(e => e.App.Id));
        Assert.Equal("sozlesmeler?gorunum=sales", Row(nav, AppCatalog.Crm, "crm.contracts-hub")!.Link);
        Assert.Equal(["crm.lead-scoring", "crm.assignment-rules"], nav.Tabs("crm.lead-rules").Select(t => t.App.Id));
        Assert.Equal(
            ["crm.settings", "contracts.settings", "orders.settings", "marketing.settings"],
            nav.TabsFor("modul-ayarlari/orders")!.Tabs.Select(t => t.App.Id));

        TabSet renewals = nav.TabsFor("sozlesmeler/yenileme")!;
        Assert.Equal(("crm.contract-tracking", "contracts.renewals"), (renewals.Host.Id, renewals.Active.Id));
        Assert.Equal(["contracts.renewals", "contracts.commitments", "contracts.signatures"], renewals.Tabs.Select(t => t.App.Id));
        Assert.Null(nav.TabsFor($"sozlesmeler/{Guid.NewGuid()}"));
    }

    [Fact]
    public void Crm_alone_has_no_guest_hosts()
    {
        // Tenant izolasyonu: izin olsa da etkin firmada kapalı modülün satırı ve sekmesi yoktur.
        AppNavigation nav = Nav([CrmAccess.ModuleKey], FullCrm);

        Assert.DoesNotContain(CrmRows(nav), id => id is "crm.contracts-hub" or "crm.contract-tracking" or "crm.campaigns-hub" or "crm.boards");
        Assert.Equal(["crm.settings"], nav.TabsFor("modul-ayarlari/crm")!.Tabs.Select(t => t.App.Id));
        Assert.Null(nav.TabsFor("sozlesmeler"));
    }

    [Fact]
    public void Contracts_without_crm_keeps_its_own_menu_without_tabs()
    {
        AppNavigation nav = Nav([ContractsAccess.ModuleKey], FullCrm);

        Assert.Null(nav.TabsFor("sozlesmeler"));
        Assert.Contains(nav.Roots(), r => r.Id == AppCatalog.Contracts);
        Assert.NotNull(Row(nav, AppCatalog.Contracts, "contracts.list"));
        Assert.Null(nav.Context("sozlesmeler")!.Tab);
    }

    [Fact]
    public void Quote_rule_permission_alone_shows_approval_rules_with_two_tabs()
    {
        // Yetki: yalnızca izni olan sekmeler görünür.
        AppNavigation nav = Nav(CrmModules, [CrmAccess.QuoteRulesManage]);

        Assert.Equal(["crm.quote-rules", "crm.quote-delegations"], nav.TabsFor("crm/teklif-kurallari")!.Tabs.Select(t => t.App.Id));
        Assert.Null(nav.TabsFor("sozlesmeler/onay-kurallari"));
    }

    [Fact]
    public void Every_tab_host_has_members_and_every_screen_keeps_its_route()
    {
        List<AppDefinition> hosts = [.. AppCatalog.All.Where(AppNavigation.IsTabHost)];

        Assert.All(hosts, h => Assert.Contains(AppCatalog.All,
            a => (a.MenuParentId == h.Id && a.ParentId == h.ParentId) || a.Hosted?.ParentEntryId == h.Id));
        Assert.All(AppCatalog.All.Where(a => a.MenuParentId is not null), a => Assert.NotNull(a.Route));
    }

    private static readonly string[] OperationModules =
        [AccountingAccess.ModuleKey, SupportAccess.ModuleKey, LogisticsAccess.ModuleKey, FleetAccess.ModuleKey];

    private static string[] FullOperations =>
        [.. AppCatalog.All.Where(a => a.ModuleKey is not null && OperationModules.Contains(a.ModuleKey))
            .SelectMany(a => (a.AnyPermission ?? []).Append(a.Permission).Concat(a.AllPermissions ?? [])).OfType<string>().Distinct()];

    private static IEnumerable<string> Rows(AppNavigation nav, string rootId) =>
        nav.MenuSections(rootId).SelectMany(s => s.Entries).Select(e => e.App.Id);

    [Fact]
    public void Full_access_shows_accounting_support_logistics_and_fleet_rows()
    {
        AppNavigation nav = Nav(OperationModules, FullOperations);

        Assert.Equal(
            ["accounting.accounts", "accounting.sales-invoices", "accounting.purchase-invoices", "accounting.returns", "accounting.cash",
                "accounting.books", "accounting.e-document-settings"],
            Rows(nav, AppCatalog.Accounting));
        Assert.Equal(["support.tickets", "support.new", "support.insights", "support.setup"], Rows(nav, AppCatalog.Support));
        Assert.Equal(
            ["logistics.dashboard", "logistics.requests", "logistics.shipments", "logistics.trips", "logistics.costs", "logistics.driver-hub",
                "logistics.definitions"],
            Rows(nav, AppCatalog.Logistics));
        Assert.Equal(["fleet.vehicle-hub", "fleet.maintenance"], Rows(nav, AppCatalog.Fleet));
        Assert.Equal(
            ["support.settings", "support.routing", "support.sla", "support.policy-settings"],
            nav.TabsFor("modul-ayarlari/support")!.Tabs.Select(t => t.App.Id));
        Assert.Equal(
            ["logistics.places", "logistics.lanes", "logistics.carrier-terms"],
            nav.TabsFor("lojistik/yerler")!.Tabs.Select(t => t.App.Id));

        // Aynı Razor sayfasına giden her adres kendi sekmesini etkin gösterir.
        Assert.Equal("accounting.purchase-refunds", nav.TabsFor("muhasebe/alis-para-iadeleri")!.Active.Id);
        Assert.Equal("logistics.credentials", nav.TabsFor("lojistik/surucu-belgeleri")!.Active.Id);
        Assert.Equal("fleet.credentials", nav.TabsFor("filo/belgeler")!.Active.Id);
    }

    [Theory]
    [InlineData(AccountingAccess.ModuleKey, AccountingAccess.SalesReturnsRead, "accounting.returns", "accounting.sales-returns")]
    [InlineData(LogisticsAccess.ModuleKey, LogisticsAccess.ExpensesRead, "logistics.costs", "logistics.expenses")]
    [InlineData(SupportAccess.ModuleKey, SupportAccess.SlaManage, "support.setup", "support.sla")]
    public void One_permission_shows_the_host_with_a_single_tab(string module, string permission, string hostId, string tabId)
    {
        // Yetki: yalnızca izni olan sekme görünür (kârlılık üç izni birden ister).
        AppNavigation nav = Nav([module], [permission]);

        Assert.Equal(nav.Find(tabId)!.Route, Row(nav, module, hostId)!.Link);
        Assert.Equal([tabId], nav.Tabs(hostId).Select(t => t.App.Id));
    }

    [Fact]
    public void Closed_operation_modules_have_no_rows_or_tabs()
    {
        // Tenant izolasyonu: izin olsa da etkin firmada kapalı modülün satırı ve sekmesi yoktur.
        AppNavigation nav = Nav(Modules, FullOperations);

        Assert.Empty(Rows(nav, AppCatalog.Accounting));
        Assert.Empty(Rows(nav, AppCatalog.Support));
        Assert.Empty(Rows(nav, AppCatalog.Logistics));
        Assert.Empty(Rows(nav, AppCatalog.Fleet));
        Assert.Null(nav.TabsFor("muhasebe/yevmiye"));
        Assert.Null(nav.TabsFor("modul-ayarlari/support"));
        Assert.Null(nav.TabsFor("filo/belgeler"));
    }

    [Fact]
    public void Every_tab_host_has_at_least_two_members_from_its_own_menu_and_no_member_has_two_hosts()
    {
        List<AppDefinition> hosts = [.. AppCatalog.All.Where(AppNavigation.IsTabHost)];

        Assert.All(hosts, host =>
        {
            List<AppDefinition> members = [.. AppCatalog.All.Where(a => a.MenuParentId == host.Id || a.Hosted?.ParentEntryId == host.Id)];

            Assert.True(members.Count >= 2, host.Id);
            Assert.All(members, member =>
            {
                string rootId = member.ParentId ?? member.Id;
                AppDefinition root = AppCatalog.All.Single(a => a.Id == rootId);
                Assert.True(member.ParentId == host.ParentId || root.HostId == host.ParentId, member.Id);
                Assert.DoesNotContain(hosts, other => other.Id != host.Id
                    && (member.MenuParentId == other.Id || member.Hosted?.ParentEntryId == other.Id));
            });
        });
    }
}
