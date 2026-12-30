using System.Reflection;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Contracts;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using Modulix.Shared.Orders;
using Modulix.Shared.Reporting;
using Modulix.Shared.Support;
using Modulix.Shared.Fleet;
using Modulix.Shared.Hr;
using Modulix.Shared.Logistics;
using Modulix.Shared.Warehouse;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>
/// Sol menü ve uygulama paneli görünürlüğü: modül + izin kesişimi, boş grubun gizlenmesi, ev sahipliği (CRM menüsünde
/// Sözleşme/Sipariş/Pazarlama) ve route çözümü. Menüyü gizlemek yetkilendirme değildir; bunlar yalnızca arayüz görünürlüğü testidir.
/// </summary>
public class AppNavigationTests
{
    private static AppNavigation Nav(string[] modules, string[] permissions, bool platformAdmin = false)
    {
        var session = new SessionState(new ApiClient(new HttpClient()));
        Set(session, nameof(SessionState.Access), new MyAccessResponse(modules, permissions));
        Set(session, nameof(SessionState.User), new MeResponse(Guid.NewGuid(), "a@example.com", "Test", Guid.NewGuid(), [], platformAdmin));
        return new AppNavigation(session);
    }

    private static void Set(SessionState session, string property, object value) =>
        typeof(SessionState).GetProperty(property, BindingFlags.Public | BindingFlags.Instance)!.SetValue(session, value);

    private static string[] SalesUser =>
    [
        CrmAccess.CompaniesRead, CrmAccess.ContactsRead, CrmAccess.LeadsRead, CrmAccess.OpportunitiesRead, CrmAccess.QuotesRead,
        CrmAccess.ActivitiesRead, ContractsAccess.ContractsRead, OrdersAccess.OrdersRead, MarketingAccess.CampaignsRead,
    ];

    private static readonly string[] AllModules = [CrmAccess.ModuleKey, ContractsAccess.ModuleKey, OrdersAccess.ModuleKey, MarketingAccess.ModuleKey];

    private static IEnumerable<string> EntryNames(MenuContext menu, string groupId) =>
        menu.Sections.Where(s => s.Group?.Id == groupId).SelectMany(s => s.Entries).Select(e => e.Name);

    [Fact]
    public void Sablonlar_SaltOkumaIzniYonetimBolumuAcmadanGorunur()
    {
        // E-posta şablonları (ADR-0066): okuma izni "Şablonlar"ı açar, ama Yönetim bölümünü açmaz.
        var readOnly = Nav([], [CoreAccess.ReadTemplates]);
        Assert.Equal([AppCatalog.Templates], readOnly.Roots().Select(r => r.Id));
        Assert.Equal("Şablonlar", readOnly.Find(AppCatalog.Templates)!.Name);
        Assert.DoesNotContain(readOnly.Roots(), r => r.Id == AppCatalog.Admin);

        // İzinsiz kullanıcı görmez; yönetim izni olan hem Şablonlar'ı hem Yönetim'i görür.
        Assert.Empty(Nav([], []).Roots());
        var manager = Nav([], [CoreAccess.ManageTemplates]);
        Assert.Contains(manager.Roots(), r => r.Id == AppCatalog.Templates);
        Assert.Contains(manager.Roots(), r => r.Id == AppCatalog.Admin);

        // Rota (liste, yeni ve ayrıntı) tek ögeye çözülür.
        foreach (string route in new[] { "yonetim/sablonlar", "yonetim/sablonlar/yeni", "yonetim/sablonlar/3f2c0d54-0000-0000-0000-000000000000" })
        {
            Assert.Equal(AppCatalog.Templates, AppNavigation.Resolve(route)!.Id);
        }

        Assert.Single(AppCatalog.All, a => a.Route == "yonetim/sablonlar");
    }

    [Fact]
    public void Eposta_SaltOkumaIzniYonetimBolumuAcmadanGorunur()
    {
        // E-posta yönetimi (ADR-0067): okuma izni "E-posta"yı açar, ama Yönetim bölümünü açmaz.
        var readOnly = Nav([], [CoreAccess.ReadEmail]);
        Assert.Equal([AppCatalog.Email], readOnly.Roots().Select(r => r.Id));
        Assert.Equal("E-posta", readOnly.Find(AppCatalog.Email)!.Name);
        Assert.DoesNotContain(readOnly.Roots(), r => r.Id == AppCatalog.Admin);

        Assert.Empty(Nav([], []).Roots());
        Assert.Contains(Nav([], [CoreAccess.ManageEmail]).Roots(), r => r.Id == AppCatalog.Email);
        Assert.Equal(AppCatalog.Email, AppNavigation.Resolve("yonetim/eposta")!.Id);
        Assert.Single(AppCatalog.All, a => a.Route == "yonetim/eposta");
    }

    private static readonly string[] AdminHosted = [AppCatalog.Templates, AppCatalog.Email, AppCatalog.SystemJobs, AppCatalog.DataManagement, AppCatalog.Sanctions];

    private static string[] AdminHostedPermissions =>
        [CoreAccess.ManageUsers, CoreAccess.ReadTemplates, CoreAccess.ReadEmail, CrmAccess.DuplicateRulesRead, CoreAccess.ReadJobs, CoreAccess.ReadSanctions];

    [Theory]
    [InlineData("yonetim/sablonlar", AppCatalog.Templates)]
    [InlineData("yonetim/sablonlar/yeni", AppCatalog.Templates)]
    [InlineData("yonetim/eposta", AppCatalog.Email)]
    [InlineData("yonetim/veri", AppCatalog.DataManagement)]
    [InlineData("yonetim/sistem-isleri", AppCatalog.SystemJobs)]
    [InlineData("yonetim/yaptirim-taramasi", AppCatalog.Sanctions)]
    public void Yonetimi_goren_kullanicida_tek_ekranli_uygulama_Yonetim_menusunde_acilir(string route, string appId)
    {
        var nav = Nav([CrmAccess.ModuleKey], AdminHostedPermissions);

        var menu = nav.Context(route)!;

        // Şablonlar ve E-posta "E-posta ve şablonlar" satırının sekmesidir; diğerleri kendi satırıdır.
        Assert.Equal((AppCatalog.Admin, appId), (menu.Root.Id, (menu.Tab ?? menu.Active).Id));
        Assert.Equal(AdminHosted.Order(), nav.Screens(AppCatalog.Admin).Select(e => e.App.Id).Where(AdminHosted.Contains).Order());
    }

    [Fact]
    public void Yonetimi_gormeyen_kullanicida_Sablonlar_ayri_uygulama_kalir()
    {
        var nav = Nav([], [CoreAccess.ReadTemplates]);

        var menu = nav.Context("yonetim/sablonlar")!;

        Assert.Equal((AppCatalog.Templates, AppCatalog.Templates), (menu.Root.Id, menu.Active.Id));
        Assert.DoesNotContain(nav.Roots(), r => r.Id == AppCatalog.Admin);
    }

    [Fact]
    public void Ekran_izni_olmayan_yoneticinin_Yonetim_menusunde_o_satir_yoktur()
    {
        // Yetki: Yönetim'i görmek barındırılan ekranları açmaz; her satır kendi izniyle süzülür.
        var ids = Nav([CrmAccess.ModuleKey], [CoreAccess.ManageUsers]).Screens(AppCatalog.Admin).Select(e => e.App.Id).ToList();

        Assert.Contains("admin.users", ids);
        Assert.DoesNotContain(ids, AdminHosted.Contains);
    }

    [Fact]
    public void Veri_yonetimi_CRM_kapali_firmada_Yonetim_menusunde_yoktur()
    {
        // Tenant izolasyonu: satır etkin firmanın açık modüllerine göre süzülür.
        var ids = Nav([], AdminHostedPermissions).Screens(AppCatalog.Admin).Select(e => e.App.Id).ToList();

        Assert.Contains(AppCatalog.Templates, ids);
        Assert.DoesNotContain(AppCatalog.DataManagement, ids);
    }

    [Fact]
    public void Barindirilan_tek_ekranli_uygulamalar_panelde_ayri_kart_kalir()
    {
        var roots = Nav([CrmAccess.ModuleKey, ContractsAccess.ModuleKey], [.. AdminHostedPermissions, CrmAccess.CompaniesRead, ContractsAccess.ContractsRead])
            .Roots().Select(r => r.Id).ToList();

        Assert.All(AdminHosted, id => Assert.Contains(id, roots));
        Assert.DoesNotContain(AppCatalog.Contracts, roots);
    }

    [Fact]
    public void Rol_menu_duzeninde_barindirilan_ekranlar_Yonetim_altinda_tek_kez_listelenir()
    {
        AppNavigation nav = Nav([CrmAccess.ModuleKey], [CoreAccess.ManageRoles]);
        var menus = nav.EditableMenus();

        var admin = menus.Single(m => m.Root.Id == AppCatalog.Admin);
        IEnumerable<string> screens = admin.Sections.SelectMany(s => s.Entries)
            .SelectMany(e => AppNavigation.IsTabHost(e.App) ? nav.EditableTabs(e.App.Id) : [e])
            .Select(e => e.App.Id);
        Assert.Equal(AdminHosted, screens.Where(AdminHosted.Contains));
        Assert.DoesNotContain(menus, m => AdminHosted.Contains(m.Root.Id));
    }

    [Fact]
    public void Roots_list_only_enabled_apps_the_user_can_reach()
    {
        var nav = Nav([CrmAccess.ModuleKey], [CrmAccess.CompaniesRead]);

        Assert.Equal([AppCatalog.Crm], nav.Roots().Select(r => r.Id));
    }

    [Fact]
    public void User_without_any_access_sees_no_apps()
    {
        Assert.Empty(Nav([], []).Roots());
    }

    [Fact]
    public void Module_that_is_not_enabled_for_the_tenant_is_hidden_even_with_permission()
    {
        var nav = Nav([CrmAccess.ModuleKey], [CrmAccess.CompaniesRead, ContractsAccess.ContractsRead]);

        Assert.DoesNotContain(nav.Roots(), r => r.Id == AppCatalog.Contracts);
        Assert.DoesNotContain(nav.MenuEntries(AppCatalog.Crm), e => e.App.Id == "contracts.list");
    }

    [Fact]
    public void Contracts_orders_and_marketing_live_inside_crm_menu_when_crm_is_visible()
    {
        var nav = Nav(AllModules, SalesUser);

        Assert.Equal([AppCatalog.Crm], nav.Roots().Select(r => r.Id));

        var menu = nav.Context("crm/teklifler")!;
        Assert.Equal(AppCatalog.Crm, menu.Root.Id);
        Assert.Equal(["Müşteri adayları", "Fırsatlar", "Teklifler", "Satış sözleşmeleri", "Satış siparişleri"], EntryNames(menu, AppCatalog.CrmSalesGroup));
        Assert.Contains("Kampanyalar", EntryNames(menu, AppCatalog.CrmMarketingGroup));
    }

    [Fact]
    public void Crm_dashboard_is_first_in_the_workspace_for_users_with_sales_reports()
    {
        MenuContext menu = Nav(AllModules, [.. SalesUser, SalesAccess.ReportsRead]).Context("crm/pano")!;

        Assert.Equal(AppCatalog.Crm, menu.Root.Id);
        Assert.Equal("Pano", EntryNames(menu, AppCatalog.CrmWorkspaceGroup).First());
    }

    [Fact]
    public void Crm_dashboard_is_shown_to_a_rep_without_sales_reports_permission_for_my_day()
    {
        // Satış raporu izni olmayan temsilci panoyu yalnızca "Benim günüm" sekmesiyle görür (Hedef merkezi gizlidir).
        MenuContext menu = Nav(AllModules, SalesUser).Context("crm/firmalar")!;
        Assert.Contains("Pano", EntryNames(menu, AppCatalog.CrmWorkspaceGroup));

        // Fırsat, aday, teklif, aktivite ve rapor okuma izinlerinden hiçbiri yoksa pano yoktur.
        MenuContext none = Nav(AllModules, [CrmAccess.CompaniesRead]).Context("crm/firmalar")!;
        Assert.DoesNotContain("Pano", EntryNames(none, AppCatalog.CrmWorkspaceGroup));
    }

    [Fact]
    public void Hosted_screens_keep_their_own_routes_and_resolve_to_the_crm_menu()
    {
        var nav = Nav(AllModules, SalesUser);

        // Sekmeli ekranda etkin satır sekme ev sahibidir, ekran etkin sekmedir.
        foreach (var (path, activeId, tabId) in new[]
        {
            ("sozlesmeler", "crm.contracts-hub", "contracts.list"), ("sozlesmeler/123", "crm.contracts-hub", "contracts.list"),
            ("siparisler", "orders.list", null), ("pazarlama/kampanyalar", "crm.campaigns-hub", "marketing.campaigns"),
        })
        {
            var menu = nav.Context(path)!;
            Assert.Equal(AppCatalog.Crm, menu.Root.Id);
            Assert.Equal(activeId, menu.Active.Id);
            Assert.Equal(tabId, menu.Tab?.Id);
        }
    }

    [Fact]
    public void Contracts_stay_a_separate_app_when_the_tenant_has_no_crm()
    {
        var nav = Nav([ContractsAccess.ModuleKey], [ContractsAccess.ContractsRead]);

        Assert.Equal([AppCatalog.Contracts], nav.Roots().Select(r => r.Id));
        Assert.Equal(AppCatalog.Contracts, nav.Context("sozlesmeler")!.Root.Id);
    }

    [Fact]
    public void Hosted_screen_without_permission_is_not_listed_in_the_crm_menu()
    {
        var nav = Nav(AllModules, [CrmAccess.QuotesRead]);

        var names = nav.MenuEntries(AppCatalog.Crm).Select(e => e.Name).ToList();

        Assert.Contains("Teklifler", names);
        Assert.DoesNotContain("Satış sözleşmeleri", names);
        Assert.DoesNotContain("Satış siparişleri", names);
    }

    [Fact]
    public void Empty_sections_are_hidden()
    {
        var nav = Nav([CrmAccess.ModuleKey], [CrmAccess.CompaniesRead]);

        var menu = nav.Context("crm/firmalar")!;

        Assert.Equal([AppCatalog.CrmCustomersGroup], menu.Sections.Select(s => s.Group?.Id));
    }

    [Fact]
    public void Crm_settings_section_is_pinned_and_lists_only_what_the_user_can_open()
    {
        var plain = Nav(AllModules, SalesUser).Context("crm/teklifler")!;
        // Satış kullanıcısının günlük ekranları (ör. sözleşme şablonları) ayarlarda değildir; yönetici izni yoksa bölüm hiç çıkmaz.
        Assert.DoesNotContain(plain.Sections, s => s.Group?.Id == AppCatalog.CrmSettingsGroup);

        var noContracts = Nav([CrmAccess.ModuleKey], [CrmAccess.QuotesRead]).Context("crm/teklifler")!;
        Assert.DoesNotContain(noContracts.Sections, s => s.Group?.Id == AppCatalog.CrmSettingsGroup);

        var managerNav = Nav(AllModules, [.. SalesUser, CrmAccess.QuoteRulesManage]);
        var manager = managerNav.Context("crm/teklifler")!;
        var settings = Assert.Single(manager.Sections, s => s.Group?.Id == AppCatalog.CrmSettingsGroup);
        Assert.True(settings.Group!.Footer);
        Assert.Contains(settings.Entries, e => e.Name == "Onay kuralları");
        Assert.Contains(managerNav.Tabs("crm.approval-rules"), e => e.Name == "Teklif kuralları");
    }

    [Fact]
    public void Module_settings_open_in_their_own_module_and_core_settings_stay_in_administration()
    {
        var nav = Nav(AllModules, [.. SalesUser, CoreAccess.ManageSettings]);

        var crm = nav.Context(AppCatalog.ModuleSettingsRoute(CrmAccess.ModuleKey))!;
        Assert.Equal((AppCatalog.Crm, "crm.module-settings", "crm.settings"), (crm.Root.Id, crm.Active.Id, crm.Tab!.Id));
        Assert.Contains("Modül ayarları", EntryNames(crm, AppCatalog.CrmSettingsGroup));

        var contracts = nav.Context(AppCatalog.ModuleSettingsRoute(ContractsAccess.ModuleKey))!;
        Assert.Equal((AppCatalog.Crm, "crm.module-settings", "contracts.settings"), (contracts.Root.Id, contracts.Active.Id, contracts.Tab!.Id));

        var core = nav.Context("yonetim/ayarlar")!;
        Assert.Equal((AppCatalog.Admin, "admin.organization", "admin.settings"), (core.Root.Id, core.Active.Id, core.Tab!.Id));
        Assert.Equal("Kuruluş ayarları", core.Tab.Name);
    }

    [Fact]
    public void Administration_links_only_the_settings_of_enabled_modules_for_users_who_can_change_them()
    {
        var crmOnly = Nav([CrmAccess.ModuleKey], [CoreAccess.ManageSettings]);
        Assert.Equal(["crm.settings"], crmOnly.ModuleSettings().Select(s => s.Id));

        var all = Nav([.. AllModules, SupportAccess.ModuleKey], [CoreAccess.ManageSettings]);
        Assert.Equal(5, all.ModuleSettings().Count);

        Assert.Empty(Nav(AllModules, SalesUser).ModuleSettings());
    }

    [Fact]
    public void Every_module_with_settings_has_a_settings_screen_keyed_by_its_module()
    {
        // Ekran ayarları modül anahtarıyla süzer: route'taki anahtar modülünkiyle aynı olmazsa ekran boş açılır.
        var screens = AppCatalog.All.Where(a => a.Route?.StartsWith("modul-ayarlari/", StringComparison.Ordinal) == true).ToList();

        Assert.Equal(
            new[] { CrmAccess.ModuleKey, ContractsAccess.ModuleKey, OrdersAccess.ModuleKey, SupportAccess.ModuleKey, MarketingAccess.ModuleKey }.Order(),
            screens.Select(s => s.ModuleKey!).Order());
        Assert.All(screens, s => Assert.Equal(AppCatalog.ModuleSettingsRoute(s.ModuleKey!), s.Route));
    }

    [Fact]
    public void Data_quality_is_a_sales_report_and_contract_templates_sit_with_sales_screens()
    {
        var nav = Nav(AllModules, [.. SalesUser, SalesAccess.ReportsRead]);

        var menu = nav.Context("crm/veri-kalitesi")!;
        Assert.Equal((AppCatalog.Crm, "crm.sales-reports", "crm.sales-data-quality"), (menu.Root.Id, menu.Active.Id, menu.Tab!.Id));
        Assert.Contains("Veri kalitesi", menu.Tabs.Select(e => e.Name));
        Assert.DoesNotContain(menu.Sections, s => s.Group?.Id == AppCatalog.CrmSettingsGroup);

        var templates = nav.Context("sozlesmeler/sablonlar")!;
        Assert.Equal((AppCatalog.Crm, "crm.contracts-hub", "contracts.templates"), (templates.Root.Id, templates.Active.Id, templates.Tab!.Id));
        Assert.Contains("Satış sözleşmeleri", EntryNames(templates, AppCatalog.CrmSalesGroup));
    }

    [Fact]
    public void My_reports_tab_of_sales_reports_follows_the_report_read_permission()
    {
        var nav = Nav(AllModules, [.. SalesUser, SalesAccess.ReportsRead, ReportAccess.Read]);

        foreach (var path in new[] { "crm/raporlarim", "crm/raporlarim/yeni", $"crm/raporlarim/{Guid.Empty}", $"crm/raporlarim/{Guid.Empty}/duzenle" })
        {
            var menu = nav.Context(path)!;
            Assert.Equal((AppCatalog.Crm, "crm.sales-reports", "crm.my-reports"), (menu.Root.Id, menu.Active.Id, menu.Tab!.Id));
        }

        var without = Nav(AllModules, [.. SalesUser, SalesAccess.ReportsRead]).Context("crm/veri-kalitesi")!;
        Assert.DoesNotContain("Raporlarım", without.Tabs.Select(e => e.Name));
    }

    [Fact]
    public void Platform_apps_are_visible_to_platform_administrators_only()
    {
        Assert.DoesNotContain(Nav([], []).Roots(), r => r.Id == AppCatalog.Platform);
        Assert.Contains(Nav([], [], platformAdmin: true).Roots(), r => r.Id == AppCatalog.Platform);
    }

    [Fact]
    public void Gtip_catalog_screen_is_in_the_platform_menu_for_platform_administrators_only()
    {
        Assert.Contains(Nav([], [], platformAdmin: true).Children(AppCatalog.Platform), c => c.Id == "platform.gtip" && c.Route == "platform/gtip");
        Assert.DoesNotContain(Nav(AllModules, SalesUser).Children(AppCatalog.Platform), c => c.Id == "platform.gtip");
    }

    [Fact]
    public void Regime_profiles_screen_is_in_the_platform_menu_for_platform_administrators_only()
    {
        Assert.Contains(Nav([], [], platformAdmin: true).Children(AppCatalog.Platform), c => c.Id == "platform.regime-profiles" && c.Route == "platform/rejim-profilleri");
        Assert.DoesNotContain(Nav(AllModules, SalesUser).Children(AppCatalog.Platform), c => c.Id == "platform.regime-profiles");
    }

    [Fact]
    public void Deep_link_to_a_screen_the_user_cannot_see_does_not_expose_that_menu()
    {
        var nav = Nav([CrmAccess.ModuleKey], [CrmAccess.CompaniesRead]);

        Assert.Null(nav.Context("destek/talepler"));
    }

    [Fact]
    public void Ticket_detail_keeps_the_support_menu_with_tickets_active()
    {
        var nav = Nav([SupportAccess.ModuleKey], [SupportAccess.TicketsRead, SupportAccess.TicketsCreate]);

        MenuContext detail = nav.Context("destek/talepler/01a2c07b-ab66-7f50-ab0b-6238cb0b25f5")!;
        Assert.Equal(AppCatalog.Support, detail.Root.Id);
        Assert.Equal("support.tickets", detail.Active.Id);
        Assert.Equal("support.new", nav.Context("destek/talepler/yeni")!.Active.Id);
    }

    // Menüsü olmayan sayfalar: oturumsuz ekranlar, modüle bağlı olmayan hesap ekranları ve yalnız yönlendiren eski adresler.
    private static readonly string[] PagesWithoutMenu =
    [
        "abonelik/x", "anket/x", "davet", "eposta-onayla", "giris", "not-found", "sifre-sifirla", "sifremi-unuttum", "takip/x", "teklif/x", "tenant",
        "hesabim", "hesabim/yapay-zeka-onerileri", "hesabim/yapay-zeka-onerileri/x",
        "crm/takvim-esitleme/donus", "yonetim/denetim", "yonetim/faaliyetler",
        // Modül anahtarı adresten gelir; gerçek modüllerin ayar yolu kendi menü kaydına çözülür.
        "modul-ayarlari/x", "modul-ayarlari/x/bolumler",
    ];

    /// <summary>Menü kaydına çözülmeyen sayfada sol menü boşalır (yalnız "Ana sayfa" kalır): yeni sayfa bir kayda bağlanır ya da listeye gerekçesiyle yazılır.</summary>
    [Fact]
    public void Every_page_route_resolves_to_a_menu_entry()
    {
        string[] unresolved =
        [
            .. typeof(AppNavigation).Assembly.GetTypes()
                .SelectMany(t => t.GetCustomAttributes<Microsoft.AspNetCore.Components.RouteAttribute>())
                .Select(r => System.Text.RegularExpressions.Regex.Replace(r.Template, @"\{[^}]*\}", "x").Trim('/'))
                .Where(route => route.Length > 0 && AppNavigation.Resolve(route) is null)
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(PagesWithoutMenu.Order(StringComparer.Ordinal), unresolved);
    }

    [Theory]
    [InlineData("crm/firsat-raporu", "crm.opportunities")]
    [InlineData("crm/teklif-raporu", "crm.quotes")]
    [InlineData("crm/lead-formlari", "crm.leads")]
    [InlineData("crm/eslesmeyen-epostalar", "crm.activities")]
    [InlineData("depo/pano", "warehouse.dashboard")]
    [InlineData("depo/siparisten/01a2c07b-ab66-7f50-ab0b-6238cb0b25f5", "orders.list")]
    [InlineData("platform/saglik", "platform.home")]
    [InlineData("yonetim/destek-erisimi", "admin.home")]
    public void Pages_reached_from_another_screen_keep_that_screens_menu(string route, string expected) =>
        Assert.Equal(expected, AppNavigation.Resolve(route)?.Id);

    [Fact]
    public void Entry_route_of_an_app_without_own_route_is_its_first_menu_screen()
    {
        var nav = Nav(AllModules, SalesUser);

        Assert.Equal("crm/pano", nav.EntryRoute(nav.Find(AppCatalog.Crm)!));
    }

    [Fact]
    public void Detail_pages_keep_the_parent_list_active_and_do_not_activate_sibling_lists()
    {
        var nav = Nav(AllModules, SalesUser);

        Assert.Equal("crm.quotes", nav.Context("crm/teklifler/3fa85f64")!.Active.Id);
        Assert.Equal("contracts.templates", nav.Context("sozlesmeler/sablonlar")!.Tab!.Id);
    }

    [Fact]
    public void Quote_and_contract_approvals_share_one_pending_work_entry()
    {
        var nav = Nav(AllModules, [.. SalesUser, CrmAccess.QuotesApprove, ContractsAccess.ContractsApprove]);

        var menu = nav.Context("crm/teklifler")!;
        var workspace = EntryNames(menu, AppCatalog.CrmWorkspaceGroup).ToList();

        Assert.Equal(["Pano", "Aktiviteler", "İş listem", "Onay bekleyen işlerim"], workspace);

        // Karar ekranlarına doğrudan bağlantı ya da bildirim e-postası gelirse üst satır işaretlenir; sayfalar ayrı satır olmaz.
        foreach (var path in new[] { "crm/teklif-onaylari", "sozlesmeler/onaylar", "crm/onay-bekleyenler" })
        {
            var onApproval = nav.Context(path)!;
            Assert.Equal(AppCatalog.Crm, onApproval.Root.Id);
            Assert.Equal("crm.approvals", onApproval.Active.Id);
        }
    }

    [Fact]
    public void Pending_work_entry_needs_an_approval_permission_from_either_module()
    {
        Assert.DoesNotContain(Nav(AllModules, SalesUser).MenuEntries(AppCatalog.Crm), e => e.App.Id == "crm.approvals");
        Assert.Contains(Nav(AllModules, [CrmAccess.QuotesApprove]).MenuEntries(AppCatalog.Crm), e => e.App.Id == "crm.approvals");
        Assert.Contains(Nav(AllModules, [ContractsAccess.ContractsApprove]).MenuEntries(AppCatalog.Crm), e => e.App.Id == "crm.approvals");
    }

    [Fact]
    public void Contract_approvals_keep_their_own_menu_row_when_the_tenant_has_no_crm()
    {
        var nav = Nav([ContractsAccess.ModuleKey], [ContractsAccess.ContractsApprove]);

        var menu = nav.Context("sozlesmeler/onaylar")!;

        Assert.Equal(AppCatalog.Contracts, menu.Root.Id);
        Assert.Equal("contracts.approvals", menu.Active.Id);
    }

    [Fact]
    public void Sales_contracts_entry_opens_the_sales_view_of_the_shared_contracts_list()
    {
        var nav = Nav(AllModules, SalesUser);

        var entry = nav.MenuEntries(AppCatalog.Crm).Single(e => e.Name == "Satış sözleşmeleri");

        Assert.Equal("sozlesmeler?gorunum=sales", entry.Link);
        Assert.Equal("crm.contracts-hub", entry.App.Id);
        Assert.Equal("contracts.list", nav.Tabs(entry.App.Id)[0].App.Id);
        // Standalone (CRM'siz) uygulamada liste tüm sözleşmeleri açar: bağlantı kısayolun adresini taşımaz.
        Assert.Equal("sozlesmeler", nav.Find("contracts.list")!.Route);
    }

    [Fact]
    public void Warehouse_app_shows_the_facilities_screen_only_with_the_module_and_the_permission()
    {
        var nav = Nav([WarehouseAccess.ModuleKey], [WarehouseAccess.FacilitiesRead]);

        var root = Assert.Single(nav.Roots());
        Assert.Equal((AppCatalog.Warehouse, "Depo ve Antrepo"), (root.Id, root.Name));
        Assert.Equal("depo/tesisler", nav.Find("warehouse.facilities")!.Route);
        Assert.Equal(AppCatalog.Warehouse, nav.Context("depo/tesisler")!.Root.Id);

        // Modül kapalıysa ya da hiçbir depo izni yoksa uygulama görünmez (menüyü gizlemek yetki değildir; sunucu yine denetler).
        Assert.Empty(Nav([], [WarehouseAccess.FacilitiesRead]).Roots());
        Assert.Empty(Nav([WarehouseAccess.ModuleKey], []).Roots());
    }

    [Fact]
    public void Logistics_app_shows_the_drivers_screen_only_with_the_module_and_the_permission()
    {
        var nav = Nav([LogisticsAccess.ModuleKey], [LogisticsAccess.DriversRead]);

        var root = Assert.Single(nav.Roots());
        Assert.Equal((AppCatalog.Logistics, "Lojistik"), (root.Id, root.Name));
        Assert.Equal(["Pano", "Sürücüler", "Sürücü belgeleri"], nav.Screens(AppCatalog.Logistics).Select(e => e.Name)); // belge takibi ve pano sürücü okuma iznine bağlı
        Assert.Equal(AppCatalog.Logistics, nav.Context("lojistik/suruculer")!.Root.Id);
        Assert.Equal(AppCatalog.Logistics, nav.Context("lojistik/surucu-belgeleri")!.Root.Id);

        Assert.Empty(Nav([], [LogisticsAccess.DriversRead]).Roots());
        Assert.Empty(Nav([LogisticsAccess.ModuleKey], []).Roots());

        // Taşıyıcı anlaşmaları kendi iznine bağlıdır: sürücü izni yetmez.
        Assert.Equal(["Pano", "Sürücüler", "Sürücü belgeleri", "Taşıyıcı anlaşmaları"], Nav([LogisticsAccess.ModuleKey], [LogisticsAccess.DriversRead, LogisticsAccess.CarriersRead]).Screens(AppCatalog.Logistics).Select(e => e.Name));
        Assert.Equal(["Taşıyıcı anlaşmaları"], Nav([LogisticsAccess.ModuleKey], [LogisticsAccess.CarriersRead]).Screens(AppCatalog.Logistics).Select(e => e.Name));

        // Pano talep, sevkiyat, sefer ya da sürücü okuma izinlerinden biriyle görünür; taşıyıcı izni yetmez.
        Assert.Equal("Pano", Nav([LogisticsAccess.ModuleKey], [LogisticsAccess.TripsRead]).Screens(AppCatalog.Logistics).First().Name);
        Assert.Equal("lojistik/pano", Nav([LogisticsAccess.ModuleKey], [LogisticsAccess.TripsRead]).Find("logistics.dashboard")!.Route);
    }

    [Fact]
    public void Logistics_profitability_screen_needs_freight_trips_and_expenses_read_together()
    {
        string[] all = [LogisticsAccess.FreightRead, LogisticsAccess.TripsRead, LogisticsAccess.ExpensesRead];
        Assert.Contains("Kârlılık", Nav([LogisticsAccess.ModuleKey], all).Screens(AppCatalog.Logistics).Select(e => e.Name));
        Assert.Equal("lojistik/karlilik", Nav([LogisticsAccess.ModuleKey], all).Find("logistics.profitability")!.Route);
        foreach (string missing in all)
        {
            Assert.DoesNotContain("Kârlılık", Nav([LogisticsAccess.ModuleKey], [.. all.Where(p => p != missing)]).Screens(AppCatalog.Logistics).Select(e => e.Name));
        }

        Assert.DoesNotContain("Kârlılık", Nav([], all).Roots().Select(e => e.Name));
    }

    [Fact]
    public void Logistics_expenses_screen_needs_its_own_read_permission_and_the_module()
    {
        // Masraflar kendi okuma iznine bağlıdır: sefer ya da sürücü izni yetmez; modül kapalıysa hiç görünmez.
        Assert.Equal(["Masraflar"], Nav([LogisticsAccess.ModuleKey], [LogisticsAccess.ExpensesRead]).Screens(AppCatalog.Logistics).Select(e => e.Name));
        var nav = Nav([LogisticsAccess.ModuleKey], [LogisticsAccess.ExpensesRead]);
        Assert.Equal("lojistik/masraflar", nav.Find("logistics.expenses")!.Route);
        Assert.Equal(AppCatalog.Logistics, nav.Context("lojistik/masraflar")!.Root.Id);
        Assert.DoesNotContain("Masraflar", Nav([LogisticsAccess.ModuleKey], [LogisticsAccess.TripsRead, LogisticsAccess.DriversRead]).Screens(AppCatalog.Logistics).Select(e => e.Name));
        Assert.Empty(Nav([], [LogisticsAccess.ExpensesRead]).Roots());
    }

    [Fact]
    public void Fleet_app_shows_the_vehicles_screen_only_with_the_module_and_the_permission()
    {
        var nav = Nav([FleetAccess.ModuleKey], [FleetAccess.VehiclesRead]);

        var root = Assert.Single(nav.Roots());
        Assert.Equal((AppCatalog.Fleet, "Filo"), (root.Id, root.Name));
        Assert.Equal("filo/araclar", nav.Find("fleet.vehicles")!.Route);
        Assert.Equal(AppCatalog.Fleet, nav.Context("filo/araclar")!.Root.Id);
        Assert.Equal(AppCatalog.Fleet, nav.Context("filo/belgeler")!.Root.Id);

        // Modül kapalıysa ya da araç izni yoksa uygulama görünmez (menüyü gizlemek yetki değildir; sunucu yine denetler).
        Assert.Empty(Nav([], [FleetAccess.VehiclesRead]).Roots());
        Assert.Empty(Nav([FleetAccess.ModuleKey], []).Roots());

        // Bakım kayıtları kendi iznine bağlıdır: araç izni yetmez.
        Assert.Equal(["Araçlar", "Araç belgeleri"], nav.Screens(AppCatalog.Fleet).Select(e => e.Name)); // belge takibi araç okuma iznine bağlı
        Assert.Equal(["Araçlar", "Araç belgeleri", "Bakım kayıtları"], Nav([FleetAccess.ModuleKey], [FleetAccess.VehiclesRead, FleetAccess.MaintenanceRead]).Screens(AppCatalog.Fleet).Select(e => e.Name));
    }

    [Fact]
    public void Each_warehouse_screen_follows_its_own_permission()
    {
        var all = Nav(
            [WarehouseAccess.ModuleKey],
            [WarehouseAccess.FacilitiesRead, WarehouseAccess.ZonesRead, WarehouseAccess.LocationLevelsRead, WarehouseAccess.LocationsRead, WarehouseAccess.AttorneysRead, WarehouseAccess.StockItemsRead]);
        Assert.Equal(
            new[] { "depo/tesisler", "depo/alanlar", "depo/lokasyon-seviyeleri", "depo/lokasyonlar" },
            new[] { "warehouse.facilities", "warehouse.zones", "warehouse.location-levels", "warehouse.locations" }.Select(id => all.Find(id)!.Route));

        // Yalnızca alan izni olan kişi yalnızca alanlar ekranını görür.
        var zonesOnly = Nav([WarehouseAccess.ModuleKey], [WarehouseAccess.ZonesRead]);
        Assert.Equal([AppCatalog.Warehouse], zonesOnly.Roots().Select(r => r.Id));
        Assert.Equal(["Alanlar"], zonesOnly.Screens(AppCatalog.Warehouse).Select(e => e.Name));

        // Beyannameler ekranı yalnızca beyanname okuma iznine bağlıdır (K15: warehouse.customs.*); vekâlet ya da stok izni onu açmaz.
        var declarationsOnly = Nav([WarehouseAccess.ModuleKey], [WarehouseAccess.DeclarationsRead]);
        Assert.Equal(["Beyannameler"], declarationsOnly.Screens(AppCatalog.Warehouse).Select(e => e.Name));
        Assert.Equal("depo/beyannameler", declarationsOnly.Find("warehouse.customs-declarations")!.Route);
        Assert.DoesNotContain("Beyannameler", Nav([WarehouseAccess.ModuleKey], [WarehouseAccess.AttorneysRead, WarehouseAccess.StockItemsRead])
            .Screens(AppCatalog.Warehouse).Select(e => e.Name));

        // Rejim profilleri (bağlama) ekranı ayrı izne bağlıdır: beyanname izni onu açmaz, bağlama izni beyannameyi açmaz.
        var regimesOnly = Nav([WarehouseAccess.ModuleKey], [WarehouseAccess.RegimesRead]);
        Assert.Equal(["Rejim profilleri"], regimesOnly.Screens(AppCatalog.Warehouse).Select(e => e.Name));
        Assert.Equal("depo/rejim-profilleri", regimesOnly.Find("warehouse.regime-bindings")!.Route);
        Assert.DoesNotContain("Rejim profilleri", declarationsOnly.Screens(AppCatalog.Warehouse).Select(e => e.Name));
    }

    [Fact]
    public void Hr_app_shows_employees_directory_and_org_chart_only_with_the_module_and_the_permission()
    {
        var nav = Nav([HrAccess.ModuleKey], [HrAccess.EmployeesRead]);

        var root = Assert.Single(nav.Roots());
        Assert.Equal((AppCatalog.Hr, "İnsan Kaynakları"), (root.Id, root.Name));
        Assert.Equal(["Çalışanlar", "Rehber", "Organizasyon şeması"], nav.Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Equal("ik/calisanlar", nav.Find("hr.employees")!.Route);
        Assert.Equal(AppCatalog.Hr, nav.Context("ik/rehber")!.Root.Id);
        Assert.Equal(AppCatalog.Hr, nav.Context("ik/organizasyon-semasi")!.Root.Id);

        // İzin ekranları kendi izinlerine bağlıdır: çalışan "İzinlerim"i, yönetici talepleri, İK hakları ve tatilleri görür.
        Assert.Equal(["Çalışanlar", "Rehber", "Organizasyon şeması", "İzinlerim"],
            Nav([HrAccess.ModuleKey], [HrAccess.EmployeesRead, HrAccess.LeavesRead, HrAccess.LeavesRequest]).Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Contains("İzin talepleri", Nav([HrAccess.ModuleKey], [HrAccess.LeavesApprove]).Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Equal(["İzin talepleri", "İzin hakları"], Nav([HrAccess.ModuleKey], [HrAccess.LeavesManage]).Screens(AppCatalog.Hr).Select(e => e.Name));

        // Tatil listesi Core'dadır (ADR-0049 dilim 6a): İK menüsünde ve Yönetim'de çekirdeğin tatil izniyle görünür; İK izni yetmez.
        Assert.Equal(["İzin talepleri", "İzin hakları", "Resmî tatiller"],
            Nav([HrAccess.ModuleKey], [HrAccess.LeavesManage, CoreAccess.ManageHolidays]).Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Equal("yonetim/resmi-tatiller", Nav([], [CoreAccess.ManageHolidays]).Find("admin.holidays")!.Route);

        // Belge numaraları ekranı (ADR-0049 dilim 2b) yalnızca numaralama izniyle görünür; kuruluş ayarları izni yetmez.
        Assert.Equal("yonetim/belge-numaralari", Nav([], [CoreAccess.ManageNumbering]).Find("admin.numbering")!.Route);
        Assert.Contains("Belge numaraları", Nav([], [CoreAccess.ManageNumbering]).Screens(AppCatalog.Admin).Select(e => e.Name));
        Assert.DoesNotContain("Belge numaraları", Nav([], [CoreAccess.ManageSettings]).Screens(AppCatalog.Admin).Select(e => e.Name));

        // Masraf: çalışan "Masraflarım"ı, onaylayan/İK/finans "Masraf beyanları"nı görür.
        Assert.Equal(["Masraflarım"], Nav([HrAccess.ModuleKey], [HrAccess.ExpensesRead, HrAccess.ExpensesRequest]).Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Equal(["Masraf beyanları"], Nav([HrAccess.ModuleKey], [HrAccess.ExpensesRead, HrAccess.ExpensesPay]).Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Equal("ik/masraf-beyanlari", Nav([HrAccess.ModuleKey], [HrAccess.ExpensesManage]).Find("hr.expense-claims")!.Route);

        // Zimmet: okuma izni "Zimmetlerim"i, yönetim izni "Demirbaşlar"ı açar.
        Assert.Equal(["Zimmetlerim"], Nav([HrAccess.ModuleKey], [HrAccess.AssetsRead]).Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Equal(["Zimmetlerim", "Demirbaşlar"], Nav([HrAccess.ModuleKey], [HrAccess.AssetsRead, HrAccess.AssetsManage]).Screens(AppCatalog.Hr).Select(e => e.Name));

        // İşe giriş/çıkış: okuma "Görevlerim"i, yönetim süreç ve şablon ekranlarını açar.
        Assert.Equal(["Görevlerim"], Nav([HrAccess.ModuleKey], [HrAccess.ChecklistsRead]).Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Equal(["Görevlerim", "İşe giriş ve çıkış", "Süreç şablonları"],
            Nav([HrAccess.ModuleKey], [HrAccess.ChecklistsRead, HrAccess.ChecklistsManage]).Screens(AppCatalog.Hr).Select(e => e.Name));

        // Duyurular: okuma akışı en üstte; yönetim ayrı ekran.
        Assert.Equal(["Duyurular"], Nav([HrAccess.ModuleKey], [HrAccess.AnnouncementsRead]).Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Equal(["Duyurular", "Duyuru yönetimi"],
            Nav([HrAccess.ModuleKey], [HrAccess.AnnouncementsRead, HrAccess.AnnouncementsManage]).Screens(AppCatalog.Hr).Select(e => e.Name));

        // Anketler: yanıtlama ekranı duyuruların ardından; yönetim ayrı ekran.
        Assert.Equal(["Duyurular", "Anketler"], Nav([HrAccess.ModuleKey], [HrAccess.AnnouncementsRead, HrAccess.SurveysRespond]).Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Equal(["Anketler", "Anket yönetimi"],
            Nav([HrAccess.ModuleKey], [HrAccess.SurveysRespond, HrAccess.SurveysManage]).Screens(AppCatalog.Hr).Select(e => e.Name));

        // Blog ve galeri: okuma ekranları iletişim ekranlarının ardından; yönetim ekranları en sonda.
        Assert.Equal(["Blog", "Galeri"], Nav([HrAccess.ModuleKey], [HrAccess.BlogRead, HrAccess.GalleryRead]).Screens(AppCatalog.Hr).Select(e => e.Name));
        Assert.Equal(["Blog", "Galeri", "Blog yönetimi", "Galeri yönetimi"],
            Nav([HrAccess.ModuleKey], [HrAccess.BlogRead, HrAccess.GalleryRead, HrAccess.BlogManage, HrAccess.GalleryManage]).Screens(AppCatalog.Hr).Select(e => e.Name));

        Assert.Empty(Nav([], [HrAccess.EmployeesRead]).Roots());
        Assert.Empty(Nav([HrAccess.ModuleKey], []).Roots());
    }

    [Fact]
    public void Planned_apps_are_listed_as_inert_cards_and_never_as_real_apps()
    {
        // Antrepo, Lojistik ve İnsan Kaynakları artık gerçek uygulamadır (AppCatalog.All); pasif kart olarak kalmaz.
        Assert.Empty(AppCatalog.Planned);

        // Pasif kart: route'u, menüsü ve yetkisi yoktur; gerçek bir uygulama kataloğa girince çakışmamalı.
        var realNames = AppCatalog.All.Where(a => a.ParentId is null).Select(a => a.Name).ToHashSet();
        Assert.All(AppCatalog.Planned, p => Assert.DoesNotContain(p.Name, realNames));
        Assert.DoesNotContain(Nav(AllModules, SalesUser).Roots(), r => AppCatalog.Planned.Any(p => p.Name == r.Name));
    }

    [Fact]
    public void Panel_categories_cover_every_root_app_and_count_only_reachable_ones()
    {
        // Kategori menüsü kartları süzer: kategorisi olmayan ana uygulama yalnızca "Tüm Uygulamalar"da kalırdı.
        var rootGroups = new[] { AppCatalog.SalesGroup, AppCatalog.ServiceGroup, AppCatalog.OperationsGroup, AppCatalog.ManagementGroup };
        Assert.All(AppCatalog.All.Where(a => a.ParentId is null), a => Assert.Contains(a.Group, rootGroups));
        Assert.All(AppCatalog.Groups.Where(g => rootGroups.Contains(g.Id)), g => Assert.NotNull(g.Icon));

        var nav = Nav([CrmAccess.ModuleKey, SupportAccess.ModuleKey], [CrmAccess.CompaniesRead, SupportAccess.TicketsRead, ReportAccess.Read, CoreAccess.DecideApprovals]);
        var groups = nav.Grouped(nav.Roots());

        Assert.Equal([AppCatalog.SalesGroup, AppCatalog.ServiceGroup, AppCatalog.ManagementGroup], groups.Select(g => g.Group?.Id));
        Assert.Equal([AppCatalog.Approvals, AppCatalog.Reports], groups[2].Apps.Select(a => a.Id));

        // Erişilemeyen uygulama sayılmaz: izni olmayan kullanıcıda Yönetim kategorisi hiç çıkmaz.
        var limited = Nav([CrmAccess.ModuleKey, SupportAccess.ModuleKey], [CrmAccess.CompaniesRead]);
        Assert.Equal([AppCatalog.SalesGroup], limited.Grouped(limited.Roots()).Select(g => g.Group?.Id));
    }

    [Fact]
    public void Shortcuts_list_the_ones_the_user_can_use()
    {
        var nav = Nav(
            [CrmAccess.ModuleKey, SupportAccess.ModuleKey, LogisticsAccess.ModuleKey],
            [CrmAccess.CompaniesWrite, SupportAccess.TicketsCreate, LogisticsAccess.ShipmentsRead, CoreAccess.DecideApprovals]);

        Assert.Equal(
            ["crm.new-company", "support.new-ticket", "logistics.shipments", "approvals.pending"],
            nav.Shortcuts().Select(s => s.Id));
    }

    [Fact]
    public void Shortcut_without_permission_is_hidden()
    {
        // Okuma izni yazma kısayolunu açmaz; izni olmayan kullanıcı kısayol görmez.
        var reader = Nav([CrmAccess.ModuleKey, SupportAccess.ModuleKey], [CrmAccess.CompaniesRead, SupportAccess.TicketsRead]);

        Assert.Empty(reader.Shortcuts());
    }

    [Fact]
    public void Shortcut_of_a_module_that_is_not_enabled_for_the_tenant_is_hidden()
    {
        // Tenant izolasyonu: başka firmada açık olan modülün kısayolu, modülü kapalı firmada izin olsa da çıkmaz.
        var nav = Nav([CrmAccess.ModuleKey], [CrmAccess.CompaniesWrite, SupportAccess.TicketsCreate, LogisticsAccess.ShipmentsRead]);

        Assert.Equal(["crm.new-company"], nav.Shortcuts().Select(s => s.Id));
    }

    [Fact]
    public void Shortcut_catalog_is_consistent()
    {
        var ids = AppCatalog.Shortcuts.Select(s => s.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        // Her kısayol var olan bir ekrana gider ve korumasız değildir.
        Assert.All(AppCatalog.Shortcuts, s =>
        {
            Assert.NotNull(AppNavigation.Resolve(s.Route));
            Assert.True(s.Permission is not null || s.AnyPermission is { Count: > 0 }, s.Id);
        });
    }

    private static AppNavigation AdminNav(string[] modules)
    {
        var session = new SessionState(new ApiClient(new HttpClient()));
        Set(session, nameof(SessionState.Access), new MyAccessResponse(modules, [], IsAdministrator: true));
        Set(session, nameof(SessionState.User), new MeResponse(Guid.NewGuid(), "a@example.com", "Test", Guid.NewGuid(), []));
        return new AppNavigation(session);
    }

    [Fact]
    public void Suggested_lists_modules_that_are_not_enabled_for_the_administrator()
    {
        var suggested = AdminNav([CrmAccess.ModuleKey, SupportAccess.ModuleKey]).Suggested().Select(a => a.Id).ToList();

        Assert.Contains(AppCatalog.Logistics, suggested);
        Assert.Contains(AppCatalog.Hr, suggested);
        Assert.DoesNotContain(AppCatalog.Crm, suggested);
        Assert.DoesNotContain(AppCatalog.Support, suggested);
    }

    [Fact]
    public void Suggested_never_lists_core_areas_or_the_platform_app()
    {
        // Modülü olmayan alanlar (Yönetim, Raporlar, Onay merkezi) ve platform uygulaması öneri değildir.
        var suggested = AdminNav([]).Suggested();

        Assert.NotEmpty(suggested);
        Assert.All(suggested, a => Assert.True(a.ParentId is null && a.ModuleKey is not null && !a.PlatformOnly, a.Id));
    }

    [Fact]
    public void Suggested_is_empty_for_a_user_who_is_not_an_administrator()
    {
        // Yetki: modül açtırma kararı yöneticinindir; diğer kullanıcılar kapalı modülleri görmez.
        Assert.Empty(Nav([CrmAccess.ModuleKey], SalesUser).Suggested());
    }

    [Fact]
    public void Suggested_follows_the_modules_of_the_active_tenant_and_grants_no_access()
    {
        // Tenant izolasyonu: öneri yalnızca etkin firmanın açık modüllerinden hesaplanır; her modülü açık firmada öneri yoktur.
        var all = AppCatalog.All.Where(a => a.ModuleKey is not null).Select(a => a.ModuleKey!).Distinct().ToArray();
        Assert.Empty(AdminNav(all).Suggested());

        // Öneri erişim değildir: kapalı modül panelde uygulama olarak listelenmez.
        var nav = AdminNav([CrmAccess.ModuleKey]);
        Assert.DoesNotContain(nav.Roots(), r => nav.Suggested().Any(s => s.Id == r.Id));
    }

    [Fact]
    public void Catalog_is_consistent()
    {
        var ids = AppCatalog.All.Select(a => a.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        var groupIds = AppCatalog.Groups.Select(g => g.Id).ToHashSet();
        Assert.Equal(groupIds.Count, AppCatalog.Groups.Count);

        foreach (var app in AppCatalog.All)
        {
            Assert.True(app.Group is null || groupIds.Contains(app.Group), $"{app.Id}: tanımsız grup {app.Group}");
            if (app.MenuParentId is { } parentId)
            {
                Assert.Contains(AppCatalog.All, a => a.Id == parentId && a.ParentId == app.ParentId);
            }

            if (app.Hosted is { } hosted)
            {
                Assert.True(hosted.Group is null || groupIds.Contains(hosted.Group), $"{app.Id}: tanımsız ev sahibi grubu {hosted.Group}");
                Assert.True(hosted.ParentEntryId is null || AppCatalog.All.Any(a => a.Id == hosted.ParentEntryId), $"{app.Id}: tanımsız üst satır {hosted.ParentEntryId}");
                if (app.ParentId is null)
                {
                    // Kökün kendisi ev sahibinin menüsünde satır oluyorsa ev sahibi ve route'u tanımlı olmalı.
                    Assert.NotNull(app.HostId);
                    Assert.NotNull(app.Route);
                }
                else
                {
                    Assert.NotNull(AppCatalog.All.Single(a => a.Id == app.ParentId).HostId);
                }
            }

            if (app.HostId is not null)
            {
                Assert.Contains(AppCatalog.All, a => a.Id == app.HostId && a.ParentId is null);
            }
        }

        // Her ekranın route'u tektir: iki menü bağlantısı aynı sayfayı göstermez.
        var routes = AppCatalog.All.Where(a => a.Route is not null && !a.Route.Contains('?')).Select(a => a.Route!).ToList();
        Assert.Equal(routes.Count, routes.Distinct().Count());
    }
}
