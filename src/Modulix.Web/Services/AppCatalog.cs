using Modulix.Shared.Accounting;
using Modulix.Shared.Access;
using Modulix.Shared.Contracts;
using Modulix.Shared.Crm;
using Modulix.Shared.Fleet;
using Modulix.Shared.Hr;
using Modulix.Shared.Logistics;
using Modulix.Shared.Marketing;
using Modulix.Shared.Orders;
using Modulix.Shared.Reporting;
using Modulix.Shared.Support;
using Modulix.Shared.Warehouse;

namespace Modulix.Web.Services;

public enum AppTone
{
    Indigo,
    Teal,
}

/// <summary>
/// Bir ekranın başka bir uygulamanın (ev sahibi) menüsünde görünüşü: hangi bölümde, hangi adla ve hangi sırada.
/// Yalnızca menü yerleşimidir; ekranın modülü, izni ve route'u değişmez.
/// </summary>
/// <param name="Group">Ev sahibi uygulamanın bölümü (<see cref="AppCatalog.Groups"/>); menüsü gruplanmayan ev sahibinde (ör. Yönetim) <c>null</c>.</param>
/// <param name="Name">Ev sahibinin menüsündeki ad; <c>null</c> ise ekranın kendi adı.</param>
/// <param name="Order">Bölüm içindeki sıra.</param>
/// <param name="Route">Ev sahibinin menüsündeki bağlantı (ör. hazır bir görünümle açan sorgu); <c>null</c> ise ekranın kendi route'u. Aktif ekran yine route yolundan bulunur.</param>
/// <param name="ParentEntryId">Verilirse ekran ev sahibinin menüsünde ayrı satır olmaz; bu menü satırının (kimlik) altında sayılır, o ekran aktifken o satır işaretlenir (satır sekme ev sahibiyse ekran onun sekmesidir).</param>
public sealed record HostPlacement(string? Group, string? Name, int Order, string? Route = null, string? ParentEntryId = null);

/// <summary>
/// Henüz ekranı olmayan, gelecekte eklenecek uygulama: panelde pasif ("Yakında") kart olarak görünür, tıklanınca bir şey yapmaz,
/// menüsü ve route'u yoktur. Gerçek uygulama katalogda tanımlanınca (<see cref="AppCatalog.All"/>) bu listeden çıkarılır.
/// </summary>
public sealed record PlannedApp(string Id, string Name, string Icon);

/// <summary>
/// Paneldeki "Kısayollar" satırı: sık yapılan bir işleme doğrudan giden bağlantı. Görünürlük uygulamalarla aynı kurala bağlıdır
/// (modül açık + izin; <see cref="AppNavigation.Shortcuts"/>); gizlemek yetkilendirme değildir, hedef ekran ve sunucu yine denetler.
/// </summary>
/// <param name="Id">Benzersiz kısayol kimliği (çevirisi <c>nav.shortcut.{id}</c>).</param>
/// <param name="Name">Kullanıcıya görünen ad (Türkçe kaynak metin).</param>
/// <param name="Icon">İkon adı (<c>AppIcon</c>).</param>
/// <param name="Route">Tabana göreli hedef adres.</param>
/// <param name="Order">Sıra.</param>
/// <param name="ModuleKey">Tenant için açık olması gereken modül; çekirdek ekranı için <c>null</c>.</param>
/// <param name="Permission">Gereken izin.</param>
/// <param name="AnyPermission">Bunlardan en az biri gerekir.</param>
public sealed record AppShortcut(
    string Id,
    string Name,
    string Icon,
    string Route,
    int Order,
    string? ModuleKey = null,
    string? Permission = null,
    IReadOnlyList<string>? AnyPermission = null);

/// <summary>
/// Uygulama menüsünün (Modulix paneli) ve sol menünün ortak tanımı. <see cref="ParentId"/> boşsa ana uygulama (modül
/// ya da alan), doluysa onun alt uygulamasıdır. Görünürlük <see cref="AppNavigation"/> ile oturumdan hesaplanır;
/// menüde gizlemek yetkilendirme değildir, route ve sunucu denetimleri aynen geçerlidir.
/// </summary>
/// <param name="Id">Benzersiz uygulama kimliği.</param>
/// <param name="ParentId">Üst uygulamanın kimliği; ana uygulamada <c>null</c>.</param>
/// <param name="Name">Kullanıcıya görünen ad.</param>
/// <param name="Icon">İkon adı (<c>AppIcon</c>).</param>
/// <param name="Route">Tabana göreli route; ana uygulamada yalnızca kendi giriş ekranı varsa verilir. Route'u olmayan alt uygulama "sekme ev sahibi"dir: menüde tek satırdır, ona <paramref name="MenuParentId"/> ile bağlı ekranlar sayfada sekme olur.</param>
/// <param name="Order">Aynı düzeydeki sıralama.</param>
/// <param name="ModuleKey">Tenant için açık olması gereken modül; alan (Yönetim, Platform) için <c>null</c>.</param>
/// <param name="Permission">Gereken izin; <c>null</c> ise <paramref name="AnyPermission"/> ya da yalnızca modül denetlenir.</param>
/// <param name="AnyPermission">Bunlardan en az biri gerekir.</param>
/// <param name="PlatformOnly">Yalnızca platform yöneticisi görür.</param>
/// <param name="ExactMatch">Aktif sayfa yalnızca route tam eşleşince bu uygulamadır (genel bakış ekranları).</param>
/// <param name="Tone">Panel ikonunun rengi.</param>
/// <param name="Group">Uygulamanın panelde altında listelendiği başlık (<see cref="AppCatalog.Groups"/>): ana uygulamada alan başlığı, alt uygulamada kendi uygulamasının içindeki bölüm; <c>null</c> ise gruplanmaz.</param>
/// <param name="HostId">Ana uygulamada: bu uygulamanın ekranlarını kendi menüsünde gösteren uygulama (ör. CRM). Ev sahibi görünürse bu uygulama panelde ayrı kart olmaz; görünmüyorsa (ör. tenant'ta CRM yok) eskisi gibi ayrı uygulama olarak kalır. Kendi route'u olan (tek ekranlı) uygulama ev sahibi görünse de paneldeki kartını korur.</param>
/// <param name="Hosted">Ev sahibinin menüsündeki yeri: alt uygulamada o ekranın satırı, kendi route'u olan ana uygulamada ise uygulamanın kendisi tek satır olur; <c>null</c> ise ev sahibinin menüsünde görünmez.</param>
/// <param name="Description">Ana uygulamada: paneldeki kartta adın altında görünen kısa açıklama (Türkçe kaynak metin; çevirisi <c>nav.app.{id}.desc</c>).</param>
/// <param name="MenuParentId">Alt uygulamada: bu ekran menüde ayrı satır olmaz, belirtilen ekranın (aynı uygulamada) altında sayılır; route'u çalışmaya devam eder. Belirtilen tanım sekme ev sahibiyse ekran onun sekmesidir.</param>
/// <param name="AllPermissions">Bunların hepsi gerekir (birden çok alanı birleştiren ekranlar).</param>
/// <param name="AlsoRoutes">Route dışında bu ekranın etkin sayıldığı adres kökleri (başka yerde duran yeni/ayrıntı sayfaları).</param>
public sealed record AppDefinition(
    string Id,
    string? ParentId,
    string Name,
    string Icon,
    string? Route,
    int Order,
    string? ModuleKey = null,
    string? Permission = null,
    IReadOnlyList<string>? AnyPermission = null,
    bool PlatformOnly = false,
    bool ExactMatch = false,
    AppTone Tone = AppTone.Indigo,
    string? Group = null,
    string? HostId = null,
    HostPlacement? Hosted = null,
    string? MenuParentId = null,
    string? Description = null,
    IReadOnlyList<string>? AllPermissions = null,
    IReadOnlyList<string>? AlsoRoutes = null);

/// <summary>
/// Panelde ana uygulamaları ya da sol menüde bir uygulamanın ekranlarını bir araya getiren başlık. Yalnızca görsel
/// kümelemedir: modül sahipliğini, izinleri ve route'ları etkilemez; hiçbir ekranı görünmeyen grup çıkmaz.
/// </summary>
/// <param name="Id">Benzersiz grup kimliği.</param>
/// <param name="Name">Kullanıcıya görünen başlık.</param>
/// <param name="Order">Gruplar arası sıralama.</param>
/// <param name="Icon">Sol menüde bölüm başlığının, panelde kategori satırının ikonu.</param>
/// <param name="Footer">Sol menüde kaydırma alanının altına sabitlenen bölüm (ör. CRM Ayarları).</param>
public sealed record AppGroup(string Id, string Name, int Order, string? Icon = null, bool Footer = false);

/// <summary>
/// Projedeki gerçek modül ve ekranların tanımı. Yeni modül ya da ekran eklemek bu listeye satır eklemektir; panel ve
/// sol menü başka yerde sabit yazılmaz. Ekranı olmayan uygulama (ör. Lojistik; CRM'in Takvim, Kanal ve İş Ortakları,
/// Müşteri Başlangıç Planları ekranları) buraya eklenmez: boş menü bağlantısı yoktur.
/// </summary>
public static class AppCatalog
{
    public const string Crm = "crm";
    public const string Contracts = "contracts";
    public const string Orders = "orders";
    public const string Support = "support";
    public const string Marketing = "marketing";
    public const string Warehouse = "warehouse";

    public const string Fleet = "fleet";

    public const string Accounting = "accounting";

    public const string Hr = "hr";

    public const string Logistics = "logistics";
    public const string Reports = "reports";
    public const string Approvals = "approvals";
    public const string Templates = "templates";
    public const string Email = "email";
    public const string DataManagement = "data-management";
    public const string SystemJobs = "system-jobs";
    public const string Admin = "admin";
    public const string Platform = "platform";

    public const string SalesGroup = "sales";
    public const string ServiceGroup = "service";
    public const string OperationsGroup = "operations";
    public const string ManagementGroup = "management";

    public const string CrmWorkspaceGroup = "crm.workspace";
    public const string CrmCustomersGroup = "crm.customers";
    public const string CrmSalesGroup = "crm.sales";
    public const string CrmCatalogGroup = "crm.catalog";
    public const string CrmMarketingGroup = "crm.marketing";
    public const string CrmAfterSalesGroup = "crm.aftersales";
    public const string CrmReportsGroup = "crm.reports";
    public const string CrmSettingsGroup = "crm.settings";

    /// <summary>Bir modülün ayar ekranı. Çekirdeğin ayarları burada değil, Yönetim'de "Kuruluş ayarları"ndadır.</summary>
    public static string ModuleSettingsRoute(string moduleKey) => $"modul-ayarlari/{moduleKey}";

    /// <summary>Hem ana uygulamaların hem de bir uygulamanın sol menü bölümlerinin başlıkları; bir tanım <c>Group</c> ile birini seçer.</summary>
    public static IReadOnlyList<AppGroup> Groups { get; } =
    [
        new(SalesGroup, "Satış ve müşteri", 10, "handshake"),
        new(ServiceGroup, "Müşteri hizmetleri", 20, "headset"),
        new(OperationsGroup, "Operasyon", 25, "route"),
        new(ManagementGroup, "Yönetim", 30, "settings"),

        new(CrmWorkspaceGroup, "Çalışma Alanım", 10, "home"),
        new(CrmCustomersGroup, "Müşteriler", 20, "users"),
        new(CrmSalesGroup, "Satış", 30, "trending-up"),
        new(CrmCatalogGroup, "Ürün ve Fiyatlandırma", 40, "tag"),
        new(CrmMarketingGroup, "Pazarlama", 50, "globe"),
        new(CrmAfterSalesGroup, "Satış Sonrası", 60, "repeat"),
        new(CrmReportsGroup, "Satış Raporları", 70, "dashboard"),
        new(CrmSettingsGroup, "CRM Ayarları", 100, "wrench", Footer: true),
    ];

    /// <summary>
    /// Yol haritasındaki uygulamalar (panelde pasif kart). Ekranı olan bir uygulama <see cref="All"/>'a eklendiğinde buradan silinir.
    /// </summary>
    public static IReadOnlyList<PlannedApp> Planned { get; } =
    [
    ];

    /// <summary>"Onay bekleyenler" kısayolu: panelde yanında kullanıcıyı bekleyen onay sayısı gösterilir.</summary>
    public const string PendingApprovalsShortcut = "approvals.pending";

    /// <summary>Paneldeki kısayollar. Yeni kısayol bu listeye satır eklemektir; hedefi var olan bir ekrandır.</summary>
    public static IReadOnlyList<AppShortcut> Shortcuts { get; } =
    [
        new("crm.new-company", "Yeni firma ekle", "building", "crm/firmalar?yeni=1", 10, CrmAccess.ModuleKey, CrmAccess.CompaniesWrite),
        new("support.new-ticket", "Destek talebi oluştur", "message-square", "destek/talepler/yeni", 20, SupportAccess.ModuleKey, SupportAccess.TicketsCreate),
        new("logistics.shipments", "Sevkiyat takibi", "truck", "lojistik/sevkiyatlar", 30, LogisticsAccess.ModuleKey, LogisticsAccess.ShipmentsRead),
        new(PendingApprovalsShortcut, "Onay bekleyenler", "check-circle", "onaylar", 40, AnyPermission: [CoreAccess.RequestApprovals, CoreAccess.DecideApprovals, CoreAccess.ManageApprovals]),
    ];

    public static IReadOnlyList<AppDefinition> All { get; } =
    [
        new(Crm, null, "CRM", "handshake", null, 10, ModuleKey: CrmAccess.ModuleKey, Group: SalesGroup, Description: "Müşteri ilişkilerini yönetin, fırsatları takip edin."),

        // Çalışma Alanım: kullanıcının üzerinde işlem bekleyen işler. "Onay bekleyen işlerim" teklif ve sözleşme onaylarını tek listede toplar;
        // karar ekranları (teklif onayları, sözleşme onayları) menüde ayrı satır değildir, bu satırın altında sayılır.
        new("crm.dashboard", Crm, "Pano", "dashboard", "crm/pano", 5, CrmAccess.ModuleKey, AnyPermission: SalesAccess.MyDayAny, Group: CrmWorkspaceGroup),
        new("crm.activities", Crm, "Aktiviteler", "activity", "crm/aktiviteler", 10, CrmAccess.ModuleKey, CrmAccess.ActivitiesRead, Tone: AppTone.Teal, Group: CrmWorkspaceGroup, AlsoRoutes: ["crm/eslesmeyen-epostalar"]),
        new("crm.approvals", Crm, "Onay bekleyen işlerim", "check-circle", "crm/onay-bekleyenler", 20, CrmAccess.ModuleKey, AnyPermission: [CrmAccess.QuotesApprove, ContractsAccess.ContractsApprove], Tone: AppTone.Teal, Group: CrmWorkspaceGroup),
        new("crm.quote-approvals", Crm, "Teklif onayları", "check-circle", "crm/teklif-onaylari", 21, CrmAccess.ModuleKey, CrmAccess.QuotesApprove, Tone: AppTone.Teal, Group: CrmWorkspaceGroup, MenuParentId: "crm.approvals"),

        // Müşteriler
        new("crm.companies", Crm, "Firmalar", "building", "crm/firmalar", 10, CrmAccess.ModuleKey, CrmAccess.CompaniesRead, Group: CrmCustomersGroup),
        new("crm.contacts", Crm, "Kişiler", "user", "crm/kisiler", 20, CrmAccess.ModuleKey, CrmAccess.ContactsRead, Tone: AppTone.Teal, Group: CrmCustomersGroup),

        // Satış
        new("crm.leads", Crm, "Müşteri adayları", "inbox", "crm/leadler", 10, CrmAccess.ModuleKey, CrmAccess.LeadsRead, Group: CrmSalesGroup, AlsoRoutes: ["crm/lead-formlari"]),
        new("crm.opportunities", Crm, "Fırsatlar", "target", "crm/firsatlar", 20, CrmAccess.ModuleKey, CrmAccess.OpportunitiesRead, Group: CrmSalesGroup, AlsoRoutes: ["crm/firsat-raporu"]),
        new("crm.competitors", Crm, "Rakipler", "shield", "crm/rakipler", 25, CrmAccess.ModuleKey, CrmAccess.CompetitorsRead, Tone: AppTone.Teal, Group: CrmSalesGroup, MenuParentId: "crm.sales-resources"),
        new("crm.sales-documents", Crm, "Satış belgeleri", "file-text", "crm/satis-belgeleri", 26, CrmAccess.ModuleKey, CrmAccess.SalesDocumentsRead, Tone: AppTone.Teal, Group: CrmSalesGroup, MenuParentId: "crm.sales-resources"),
        new("crm.my-work", Crm, "İş listem", "check-circle", "crm/is-listem", 15, CrmAccess.ModuleKey, AnyPermission: [CrmAccess.LeadsRead, CrmAccess.OpportunitiesRead], Tone: AppTone.Teal, Group: CrmWorkspaceGroup),
        new("crm.sequences", Crm, "Satış sıraları", "repeat", "crm/satis-siralari", 27, CrmAccess.ModuleKey, SequenceAccess.Read, Tone: AppTone.Teal, Group: CrmSalesGroup, MenuParentId: "crm.outreach"),
        new("crm.assignment-rules", Crm, "Atama kuralları", "user-check", "crm/atama-kurallari", 40, CrmAccess.ModuleKey, CrmAccess.AssignmentRulesRead, Tone: AppTone.Teal, Group: CrmSettingsGroup, MenuParentId: "crm.lead-rules"),
        new("crm.quick-campaigns", Crm, "Hızlı kampanyalar", "megaphone", "crm/hizli-kampanyalar", 29, CrmAccess.ModuleKey, CrmAccess.QuickCampaignsRead, Tone: AppTone.Teal, Group: CrmSalesGroup, MenuParentId: "crm.outreach"),
        new("crm.quotes", Crm, "Teklifler", "file-text", "crm/teklifler", 30, CrmAccess.ModuleKey, CrmAccess.QuotesRead, Group: CrmSalesGroup, AlsoRoutes: ["crm/teklif-raporu"]),

        // Ürün ve Fiyatlandırma
        new("crm.products", Crm, "Ürün ve hizmetler", "package", "crm/urunler", 10, CrmAccess.ModuleKey, CrmAccess.ProductsRead, Group: CrmCatalogGroup),
        new("crm.price-lists", Crm, "Fiyat listeleri", "list", "crm/fiyat-listeleri", 20, CrmAccess.ModuleKey, CrmAccess.PricesRead, Tone: AppTone.Teal, Group: CrmCatalogGroup, MenuParentId: "crm.pricing"),
        new("crm.discount-lists", Crm, "İndirim listeleri", "list", "crm/indirim-listeleri", 25, CrmAccess.ModuleKey, CrmAccess.PricesRead, Tone: AppTone.Teal, Group: CrmCatalogGroup, MenuParentId: "crm.pricing"),
        new("crm.discounts", Crm, "İndirim kuralları", "zap", "crm/indirimler", 30, CrmAccess.ModuleKey, CrmAccess.PricesRead, Tone: AppTone.Teal, Group: CrmCatalogGroup, MenuParentId: "crm.pricing"),
        new("crm.surcharge-rules", Crm, "Ek ücret kuralları", "zap", "crm/ek-ucret-kurallari", 35, CrmAccess.ModuleKey, CrmAccess.PricesRead, Tone: AppTone.Teal, Group: CrmCatalogGroup, MenuParentId: "crm.pricing"),
        new("crm.price-calculator", Crm, "Fiyat hesaplama", "search", "crm/fiyat-hesapla", 40, CrmAccess.ModuleKey, CrmAccess.PricesRead, Group: CrmCatalogGroup),

        // Satış Raporları
        new("crm.sales-overview", Crm, "Satış durumları görünümü", "dashboard", "crm/satis-gorunumu", 10, CrmAccess.ModuleKey, SalesAccess.ReportsRead, Group: CrmReportsGroup, MenuParentId: "crm.sales-reports"),
        new("crm.sales-targets", Crm, "Satış hedefleri", "target", "crm/satis-hedefleri", 20, CrmAccess.ModuleKey, SalesAccess.TargetsRead, Tone: AppTone.Teal, Group: CrmReportsGroup, MenuParentId: "crm.targets-forecasts"),
        new("crm.sales-forecasts", Crm, "Satış tahmini", "trending-up", "crm/satis-tahmini", 30, CrmAccess.ModuleKey, SalesAccess.ForecastsRead, Group: CrmReportsGroup, MenuParentId: "crm.targets-forecasts"),
        new("crm.sales-analysis", Crm, "Satış analizi", "percent", "crm/satis-analizi", 40, CrmAccess.ModuleKey, SalesAccess.ReportsRead, Tone: AppTone.Teal, Group: CrmReportsGroup, MenuParentId: "crm.sales-reports"),
        new("crm.sales-team", Crm, "Ekip performansı", "users", "crm/ekip-performansi", 50, CrmAccess.ModuleKey, SalesAccess.ReportsRead, Group: CrmReportsGroup, MenuParentId: "crm.sales-reports"),
        new("crm.sales-data-quality", Crm, "Veri kalitesi", "shield", "crm/veri-kalitesi", 55, CrmAccess.ModuleKey, SalesAccess.ReportsRead, Tone: AppTone.Teal, Group: CrmReportsGroup, MenuParentId: "crm.sales-reports"),
        new("crm.my-reports", Crm, "Raporlarım", "file-text", ReportRoutes.CrmMine, 60, CrmAccess.ModuleKey, ReportAccess.Read, Group: CrmReportsGroup, MenuParentId: "crm.sales-reports"),

        // CRM Ayarları: CRM'e özgü kurallar ve tanımlar (yönetici işi; raporlar ve günlük kullanılan ekranlar burada değil).
        new("crm.settings", Crm, "Genel CRM ayarları", "wrench", ModuleSettingsRoute(CrmAccess.ModuleKey), 5, CrmAccess.ModuleKey, CoreAccess.ManageSettings, Group: CrmSettingsGroup, MenuParentId: "crm.module-settings"),
        new("crm.quote-rules", Crm, "Teklif kuralları", "shield", "crm/teklif-kurallari", 10, CrmAccess.ModuleKey, CrmAccess.QuoteRulesManage, Group: CrmSettingsGroup, MenuParentId: "crm.approval-rules"),
        new("crm.quote-delegations", Crm, "Onay vekâletleri", "users", "crm/onay-vekaletleri", 20, CrmAccess.ModuleKey, CrmAccess.QuoteRulesManage, Group: CrmSettingsGroup, MenuParentId: "crm.approval-rules"),
        new("crm.lead-scoring", Crm, "Müşteri adayı puanı", "trending-up", "crm/aday-puani", 30, CrmAccess.ModuleKey, CrmAccess.LeadScoringManage, Group: CrmSettingsGroup, MenuParentId: "crm.lead-rules"),
        new("crm.product-categories", Crm, "Ürün aileleri", "layers", "crm/urun-kategorileri", 40, CrmAccess.ModuleKey, CrmAccess.ProductsRead, Group: CrmSettingsGroup, MenuParentId: "crm.catalog-definitions"),
        new("crm.units", Crm, "Birim grupları", "sliders", "crm/birimler", 50, CrmAccess.ModuleKey, CrmAccess.ProductsRead, Group: CrmSettingsGroup, MenuParentId: "crm.catalog-definitions"),
        new("crm.tax-rates", Crm, "Vergi oranları", "landmark", "crm/vergi-kur", 60, CrmAccess.ModuleKey, CrmAccess.PricesRead, Group: CrmSettingsGroup, MenuParentId: "crm.catalog-definitions"),

        // Sekme ev sahipleri (bkz. İK): menüde tek satır; bağlı ekranlar (CRM'in ve konuk modüllerin) sayfada sekmedir.
        // Konuk modülün ev sahibi o modül kapalıyken görünmez; "Panolar" en az bir panosu görünüyorsa görünür.
        new("crm.contracts-hub", Crm, "Satış sözleşmeleri", "file-text", null, 40, ContractsAccess.ModuleKey, Group: CrmSalesGroup),
        new("crm.sales-resources", Crm, "Satış kaynakları", "shield", null, 60, CrmAccess.ModuleKey, Group: CrmSalesGroup),
        new("crm.outreach", Crm, "Sıralar ve kampanyalar", "repeat", null, 70, CrmAccess.ModuleKey, Group: CrmSalesGroup),
        new("crm.pricing", Crm, "Fiyat ve indirimler", "list", null, 20, CrmAccess.ModuleKey, Group: CrmCatalogGroup),
        new("crm.campaigns-hub", Crm, "Kampanyalar", "target", null, 20, MarketingAccess.ModuleKey, Group: CrmMarketingGroup),
        new("crm.contract-tracking", Crm, "Sözleşme takibi", "calendar", null, 10, ContractsAccess.ModuleKey, Group: CrmAfterSalesGroup),
        new("crm.sales-reports", Crm, "Satış raporları", "dashboard", null, 10, CrmAccess.ModuleKey, Group: CrmReportsGroup),
        new("crm.targets-forecasts", Crm, "Hedef ve tahmin", "target", null, 20, CrmAccess.ModuleKey, Group: CrmReportsGroup),
        new("crm.boards", Crm, "Panolar", "dashboard", null, 60, Group: CrmReportsGroup),
        new("crm.module-settings", Crm, "Modül ayarları", "wrench", null, 5, CrmAccess.ModuleKey, Group: CrmSettingsGroup),
        new("crm.approval-rules", Crm, "Onay kuralları", "shield", null, 10, CrmAccess.ModuleKey, Group: CrmSettingsGroup),
        new("crm.lead-rules", Crm, "Müşteri adayı kuralları", "trending-up", null, 30, CrmAccess.ModuleKey, Group: CrmSettingsGroup),
        new("crm.catalog-definitions", Crm, "Katalog tanımları", "layers", null, 40, CrmAccess.ModuleKey, Group: CrmSettingsGroup),

        // Sözleşmeler, Siparişler ve Pazarlama kendi modülleri, izinleri ve route'larıyla ayrı uygulamalar olarak kalır;
        // CRM görünürse ekranları CRM'in menüsünde (Hosted) gösterilir, görünmüyorsa eskisi gibi ayrı uygulamadır.
        new(Contracts, null, "Sözleşmeler", "file-pen-line", null, 20, ModuleKey: ContractsAccess.ModuleKey, Tone: AppTone.Teal, Group: SalesGroup, HostId: Crm, Description: "Sözleşmeleri hazırlayın, onay ve yenilemeleri izleyin."),
        new("contracts.dashboard", Contracts, "Pano", "dashboard", "sozlesmeler/ozet", 5, ContractsAccess.ModuleKey, ContractsAccess.ContractsRead, ExactMatch: true, Hosted: new(CrmReportsGroup, "Sözleşme panosu", 60, ParentEntryId: "crm.boards")),
        new("contracts.list", Contracts, "Sözleşmeler", "file-text", "sozlesmeler", 10, ContractsAccess.ModuleKey, ContractsAccess.ContractsRead, Hosted: new(CrmSalesGroup, "Satış sözleşmeleri", 40, Route: "sozlesmeler?gorunum=sales", ParentEntryId: "crm.contracts-hub")),
        new("contracts.templates", Contracts, "Şablonlar", "layers", "sozlesmeler/sablonlar", 20, ContractsAccess.ModuleKey, ContractsAccess.ContractsRead, Hosted: new(CrmSalesGroup, "Sözleşme şablonları", 45, ParentEntryId: "crm.contracts-hub")),
        new("contracts.approvals", Contracts, "Onaylar", "check-circle", "sozlesmeler/onaylar", 30, ContractsAccess.ModuleKey, ContractsAccess.ContractsApprove, Tone: AppTone.Teal, Hosted: new(CrmWorkspaceGroup, "Sözleşme onayları", 30, ParentEntryId: "crm.approvals")),
        new("contracts.signatures", Contracts, "İmzalar", "check-circle", "sozlesmeler/imzalar", 35, ContractsAccess.ModuleKey, ContractsAccess.ContractsRead, Hosted: new(CrmAfterSalesGroup, "Sözleşme imzaları", 30, ParentEntryId: "crm.contract-tracking")),
        new("contracts.commitments", Contracts, "Taahhütler", "clipboard-list", "sozlesmeler/taahhutler", 36, ContractsAccess.ModuleKey, ContractsAccess.ContractsRead, Tone: AppTone.Teal, Hosted: new(CrmAfterSalesGroup, null, 20, ParentEntryId: "crm.contract-tracking")),
        new("contracts.renewals", Contracts, "Yenilemeler", "calendar", "sozlesmeler/yenileme", 37, ContractsAccess.ModuleKey, ContractsAccess.ContractsRead, Hosted: new(CrmAfterSalesGroup, "Yenileme takibi", 10, ParentEntryId: "crm.contract-tracking")),
        new("contracts.settings", Contracts, "Sözleşme ayarları", "wrench", ModuleSettingsRoute(ContractsAccess.ModuleKey), 90, ContractsAccess.ModuleKey, CoreAccess.ManageSettings, Hosted: new(CrmSettingsGroup, null, 90, ParentEntryId: "crm.module-settings")),
        new("contracts.approval-rules", Contracts, "Onay kuralları", "shield", "sozlesmeler/onay-kurallari", 40, ContractsAccess.ModuleKey, ContractsAccess.ApprovalsManage, Hosted: new(CrmSettingsGroup, "Sözleşme onay kuralları", 80, ParentEntryId: "crm.approval-rules")),

        new(Orders, null, "Siparişler", "shopping-bag", null, 25, ModuleKey: OrdersAccess.ModuleKey, Group: SalesGroup, HostId: Crm, Description: "Siparişleri ve operasyon işlerini takip edin."),
        new("orders.dashboard", Orders, "Pano", "dashboard", "siparisler/ozet", 5, OrdersAccess.ModuleKey, OrdersAccess.OrdersRead, ExactMatch: true, Hosted: new(CrmReportsGroup, "Sipariş panosu", 70, ParentEntryId: "crm.boards")),
        new("orders.list", Orders, "Siparişler", "package", "siparisler", 10, OrdersAccess.ModuleKey, OrdersAccess.OrdersRead, Hosted: new(CrmSalesGroup, "Satış siparişleri", 50), AlsoRoutes: ["depo/siparisten"]),
        new("orders.jobs", Orders, "Operasyon işleri", "clipboard-list", "siparisler/isler", 20, OrdersAccess.ModuleKey, OrdersAccess.OrdersRead, Tone: AppTone.Teal, Hosted: new(CrmAfterSalesGroup, null, 40)),
        new("orders.settings", Orders, "Sipariş ayarları", "wrench", ModuleSettingsRoute(OrdersAccess.ModuleKey), 90, OrdersAccess.ModuleKey, CoreAccess.ManageSettings, Hosted: new(CrmSettingsGroup, null, 95, ParentEntryId: "crm.module-settings")),

        new(Support, null, "Destek", "headset", null, 27, ModuleKey: SupportAccess.ModuleKey, Tone: AppTone.Teal, Group: ServiceGroup, Description: "Talep, bildirim ve destek süreçlerini yönetin."),
        // Sekme ev sahipleri (bkz. İK): menüde tek satır, bağlı ekranlar sayfada sekmedir.
        new("support.insights", Support, "Raporlar", "list", null, 30, SupportAccess.ModuleKey),
        new("support.setup", Support, "Destek ayarları", "wrench", null, 40, SupportAccess.ModuleKey),
        new("support.tickets", Support, "Talepler", "inbox", "destek/talepler", 10, SupportAccess.ModuleKey, SupportAccess.TicketsRead),
        new("support.new", Support, "Yeni talep", "clipboard-list", "destek/talepler/yeni", 20, SupportAccess.ModuleKey, SupportAccess.TicketsCreate, ExactMatch: true),
        new("support.settings", Support, "Kuyruklar ve kategoriler", "wrench", "destek/ayarlar", 90, SupportAccess.ModuleKey, SupportAccess.SettingsManage, MenuParentId: "support.setup"),
        new("support.routing", Support, "Öncelik ve yönlendirme", "list", "destek/yonlendirme", 91, SupportAccess.ModuleKey, SupportAccess.SettingsManage, MenuParentId: "support.setup"),
        new("support.sla", Support, "SLA ve eskalasyon", "shield", "destek/sla", 92, SupportAccess.ModuleKey, SupportAccess.SlaManage, MenuParentId: "support.setup"),
        new("support.reports", Support, "Raporlar", "list", "destek/raporlar", 92, SupportAccess.ModuleKey, SupportAccess.ReportsRead, MenuParentId: "support.insights"),
        new("support.complaints", Support, "Şikâyet inceleme", "shield", "destek/sikayetler", 93, SupportAccess.ModuleKey, SupportAccess.ReportsRead, MenuParentId: "support.insights"),
        new("support.policy-settings", Support, "Politika ayarları", "wrench", ModuleSettingsRoute(SupportAccess.ModuleKey), 94, SupportAccess.ModuleKey, CoreAccess.ManageSettings, MenuParentId: "support.setup"),

        new(Marketing, null, "Pazarlama", "megaphone", null, 28, ModuleKey: MarketingAccess.ModuleKey, Group: SalesGroup, HostId: Crm, Description: "Segmentleri ve kampanyaları yönetin, sonuçları izleyin."),
        new("marketing.segments", Marketing, "Segmentler", "list", "pazarlama/segmentler", 10, MarketingAccess.ModuleKey, MarketingAccess.SegmentsRead, Hosted: new(CrmMarketingGroup, null, 10)),
        new("marketing.journeys", Marketing, "Yolculuklar", "shuffle", "pazarlama/yolculuklar", 15, MarketingAccess.ModuleKey, MarketingAccess.JourneysRead, Hosted: new(CrmMarketingGroup, null, 15)),
        new("marketing.campaigns", Marketing, "Kampanyalar", "target", "pazarlama/kampanyalar", 20, MarketingAccess.ModuleKey, MarketingAccess.CampaignsRead, Tone: AppTone.Teal, Hosted: new(CrmMarketingGroup, null, 20, ParentEntryId: "crm.campaigns-hub")),
        new("marketing.report", Marketing, "Kampanya raporu", "dashboard", "pazarlama/rapor", 30, MarketingAccess.ModuleKey, MarketingAccess.ReportsRead, Hosted: new(CrmMarketingGroup, "Kampanya sonuçları", 30, ParentEntryId: "crm.campaigns-hub")),
        new("marketing.settings", Marketing, "Pazarlama ayarları", "wrench", ModuleSettingsRoute(MarketingAccess.ModuleKey), 90, MarketingAccess.ModuleKey, CoreAccess.ManageSettings, Hosted: new(CrmSettingsGroup, null, 96, ParentEntryId: "crm.module-settings")),

        // Depo ve antrepo (ADR-0032): şimdilik yapı tanımı (tesis, alan, lokasyon seviyesi, lokasyon); stok ve gümrük ekranları sonraki dilimlerle gelir.
        new(Warehouse, null, "Depo ve Antrepo", "warehouse", null, 40, ModuleKey: WarehouseAccess.ModuleKey, Group: OperationsGroup, Description: "Depo ve antrepo operasyonlarını yönetin."),
        new("warehouse.dashboard", Warehouse, "Pano", "dashboard", "depo", 5, WarehouseAccess.ModuleKey, WarehouseAccess.FacilitiesRead, ExactMatch: true, AlsoRoutes: ["depo/pano"]),
        new("warehouse.structure", Warehouse, "Depo yapısı", "building", null, 10, WarehouseAccess.ModuleKey),
        new("warehouse.stock", Warehouse, "Stok", "package", null, 60, WarehouseAccess.ModuleKey),
        new("warehouse.customs", Warehouse, "Gümrük", "shield", null, 70, WarehouseAccess.ModuleKey),
        new("warehouse.facilities", Warehouse, "Tesisler", "building", "depo/tesisler", 10, WarehouseAccess.ModuleKey, WarehouseAccess.FacilitiesRead, MenuParentId: "warehouse.structure"),
        new("warehouse.zones", Warehouse, "Alanlar", "layers", "depo/alanlar", 20, WarehouseAccess.ModuleKey, WarehouseAccess.ZonesRead, Tone: AppTone.Teal, MenuParentId: "warehouse.structure"),
        new("warehouse.location-levels", Warehouse, "Lokasyon seviyeleri", "sliders", "depo/lokasyon-seviyeleri", 30, WarehouseAccess.ModuleKey, WarehouseAccess.LocationLevelsRead, MenuParentId: "warehouse.structure"),
        new("warehouse.locations", Warehouse, "Lokasyonlar", "map-pin", "depo/lokasyonlar", 40, WarehouseAccess.ModuleKey, WarehouseAccess.LocationsRead, Tone: AppTone.Teal, MenuParentId: "warehouse.structure"),
        new("warehouse.power-of-attorneys", Warehouse, "Vekâletler", "file-text", "depo/vekaletler", 75, WarehouseAccess.ModuleKey, WarehouseAccess.AttorneysRead, MenuParentId: "warehouse.customs"),
        new("warehouse.stock-items", Warehouse, "Stok kartları", "package", "depo/stok-kartlari", 60, WarehouseAccess.ModuleKey, WarehouseAccess.StockItemsRead, Tone: AppTone.Teal, MenuParentId: "warehouse.stock"),
        new("warehouse.lots", Warehouse, "Partiler", "package", "depo/partiler", 62, WarehouseAccess.ModuleKey, WarehouseAccess.LotsRead, MenuParentId: "warehouse.stock"),
        new("warehouse.stock-movements", Warehouse, "Stok hareketleri", "repeat", "depo/hareketler", 64, WarehouseAccess.ModuleKey, WarehouseAccess.MovementsRead, Tone: AppTone.Teal, MenuParentId: "warehouse.stock"),
        new("warehouse.stock-balances", Warehouse, "Stok bakiyeleri", "list", "depo/bakiyeler", 66, WarehouseAccess.ModuleKey, WarehouseAccess.MovementsRead, MenuParentId: "warehouse.stock"),
        new("warehouse.customs-declarations", Warehouse, "Beyannameler", "clipboard-list", "depo/beyannameler", 70, WarehouseAccess.ModuleKey, WarehouseAccess.DeclarationsRead, MenuParentId: "warehouse.customs"),
        new("warehouse.regime-bindings", Warehouse, "Rejim profilleri", "shield", "depo/rejim-profilleri", 80, WarehouseAccess.ModuleKey, WarehouseAccess.RegimesRead, Tone: AppTone.Teal, MenuParentId: "warehouse.customs"),
        // Rampa randevuları: menüde tek satır, "Randevular" ve "Rampalar" sayfada sekmedir.
        new("warehouse.dock-hub", Warehouse, "Rampa randevuları", "calendar", null, 55, WarehouseAccess.ModuleKey),
        new("warehouse.dock-appointments", Warehouse, "Randevular", "calendar", "depo/rampa-randevulari", 10, WarehouseAccess.ModuleKey, WarehouseAccess.AppointmentsRead, MenuParentId: "warehouse.dock-hub"),
        new("warehouse.docks", Warehouse, "Rampalar", "warehouse", "depo/rampalar", 20, WarehouseAccess.ModuleKey, WarehouseAccess.DocksRead, Tone: AppTone.Teal, MenuParentId: "warehouse.dock-hub"),
        new(Logistics, null, "Lojistik", "route", null, 42, ModuleKey: LogisticsAccess.ModuleKey, Group: OperationsGroup, Description: "Sevkiyat, teslimat ve lojistik operasyonlarını kontrol edin."),
        // Sekme ev sahipleri (bkz. İK): menüde tek satır, bağlı ekranlar sayfada sekmedir.
        new("logistics.costs", Logistics, "Masraf ve kârlılık", "wallet", null, 9, LogisticsAccess.ModuleKey),
        new("logistics.driver-hub", Logistics, "Sürücüler", "user", null, 10, LogisticsAccess.ModuleKey),
        new("logistics.definitions", Logistics, "Tanımlar", "map-pin", null, 12, LogisticsAccess.ModuleKey),
        new("logistics.dashboard", Logistics, "Pano", "dashboard", "lojistik/pano", 2, LogisticsAccess.ModuleKey, AnyPermission: LogisticsAccess.DashboardAny, ExactMatch: true),
        new("logistics.places", Logistics, "Yerler", "map-pin", "lojistik/yerler", 12, LogisticsAccess.ModuleKey, AnyPermission: LogisticsAccess.PlacesReadAny, Tone: AppTone.Teal, MenuParentId: "logistics.definitions"),
        new("logistics.requests", Logistics, "Taşıma talepleri", "inbox", "lojistik/talepler", 4, LogisticsAccess.ModuleKey, LogisticsAccess.RequestsRead),
        new("logistics.shipments", Logistics, "Sevkiyatlar", "truck", "lojistik/sevkiyatlar", 6, LogisticsAccess.ModuleKey, LogisticsAccess.ShipmentsRead),
        new("logistics.trips", Logistics, "Seferler", "map-pin", "lojistik/seferler", 8, LogisticsAccess.ModuleKey, LogisticsAccess.TripsRead, Tone: AppTone.Teal),
        new("logistics.expenses", Logistics, "Masraflar", "wallet", "lojistik/masraflar", 9, LogisticsAccess.ModuleKey, LogisticsAccess.ExpensesRead, MenuParentId: "logistics.costs"),
        new("logistics.profitability", Logistics, "Kârlılık", "trending-up", "lojistik/karlilik", 10, LogisticsAccess.ModuleKey, AllPermissions: [LogisticsAccess.FreightRead, LogisticsAccess.TripsRead, LogisticsAccess.ExpensesRead], MenuParentId: "logistics.costs"),
        new("logistics.drivers", Logistics, "Sürücüler", "user", "lojistik/suruculer", 10, LogisticsAccess.ModuleKey, LogisticsAccess.DriversRead, MenuParentId: "logistics.driver-hub"),
        new("logistics.carrier-terms", Logistics, "Taşıyıcı anlaşmaları", "file-text", "lojistik/tasiyici-anlasmalari", 20, LogisticsAccess.ModuleKey, LogisticsAccess.CarriersRead, Tone: AppTone.Teal, MenuParentId: "logistics.definitions"),
        new("logistics.lanes", Logistics, "Güzergâhlar", "route", "lojistik/guzergahlar", 18, LogisticsAccess.ModuleKey, LogisticsAccess.LanesRead, Tone: AppTone.Teal, MenuParentId: "logistics.definitions"),
        new("logistics.credentials", Logistics, "Sürücü belgeleri", "calendar", "lojistik/surucu-belgeleri", 30, LogisticsAccess.ModuleKey, LogisticsAccess.DriversRead, Tone: AppTone.Indigo, MenuParentId: "logistics.driver-hub"),
        new(Hr, null, "İnsan Kaynakları", "id-card", null, 50, ModuleKey: HrAccess.ModuleKey, Tone: AppTone.Teal, Group: ManagementGroup, Description: "Çalışan, izin ve masraf süreçlerini yönetin."),
        // Sekme ev sahipleri (route'suz alt uygulama): menüde tek satır; MenuParentId ile bağlı ekranlar sayfada sekme olarak görünür.
        // Ev sahibinin kendi izni yoktur; en az bir sekmesi görünüyorsa görünür.
        new("hr.company", Hr, "Şirket içi", "bell", null, 5, HrAccess.ModuleKey),
        new("hr.people", Hr, "Çalışanlar", "users", null, 10, HrAccess.ModuleKey),
        new("hr.self", Hr, "Kendi işlemlerim", "user", null, 40, HrAccess.ModuleKey),
        new("hr.leave-admin", Hr, "İzin yönetimi", "calendar", null, 50, HrAccess.ModuleKey),
        new("hr.onboarding", Hr, "İşe giriş ve çıkış", "user-check", null, 130, HrAccess.ModuleKey),
        new("hr.content-admin", Hr, "İçerik yönetimi", "file-text", null, 150, HrAccess.ModuleKey),
        new("hr.payroll", Hr, "Bordro", "coins", null, 200, HrAccess.ModuleKey),
        new("hr.employees", Hr, "Çalışanlar", "users", "ik/calisanlar", 10, HrAccess.ModuleKey, HrAccess.EmployeesRead, MenuParentId: "hr.people"),
        new("hr.directory", Hr, "Rehber", "phone", "ik/rehber", 20, HrAccess.ModuleKey, HrAccess.EmployeesRead, Tone: AppTone.Teal, MenuParentId: "hr.people"),
        new("hr.org-chart", Hr, "Organizasyon şeması", "layers", "ik/organizasyon-semasi", 30, HrAccess.ModuleKey, HrAccess.EmployeesRead, MenuParentId: "hr.people"),
        new("hr.my-leaves", Hr, "İzinlerim", "calendar", "ik/izinlerim", 40, HrAccess.ModuleKey, HrAccess.LeavesRequest, Tone: AppTone.Teal, MenuParentId: "hr.self"),
        new("hr.leave-requests", Hr, "İzin talepleri", "check-circle", "ik/izin-talepleri", 50, HrAccess.ModuleKey, AnyPermission: [HrAccess.LeavesApprove, HrAccess.LeavesManage], MenuParentId: "hr.leave-admin"),
        new("hr.leave-balances", Hr, "İzin hakları", "star", "ik/izin-haklari", 60, HrAccess.ModuleKey, HrAccess.LeavesManage, Tone: AppTone.Teal, MenuParentId: "hr.leave-admin"),
        new("hr.holidays", Hr, "Resmî tatiller", "sun", "ik/resmi-tatiller", 70, HrAccess.ModuleKey, CoreAccess.ManageHolidays, MenuParentId: "hr.leave-admin"), // liste Core'dadır (ADR-0049 dilim 6a)
        new("hr.my-expenses", Hr, "Masraflarım", "wallet", "ik/masraflarim", 80, HrAccess.ModuleKey, HrAccess.ExpensesRequest, Tone: AppTone.Teal, MenuParentId: "hr.self"),
        new("hr.my-payslips", Hr, "Pusulalarım", "wallet", "ik/pusulalarim", 85, HrAccess.ModuleKey, HrAccess.PayrollOwnPayslips, Tone: AppTone.Teal, MenuParentId: "hr.self"),
        new("hr.my-assets", Hr, "Zimmetlerim", "package", "ik/zimmetlerim", 100, HrAccess.ModuleKey, HrAccess.AssetsRead, Tone: AppTone.Teal, MenuParentId: "hr.self"),
        new("hr.assets", Hr, "Demirbaşlar", "clipboard-list", "ik/demirbaslar", 110, HrAccess.ModuleKey, HrAccess.AssetsManage),
        new("hr.my-tasks", Hr, "Görevlerim", "check-circle", "ik/gorevlerim", 120, HrAccess.ModuleKey, HrAccess.ChecklistsRead, Tone: AppTone.Teal, MenuParentId: "hr.self"),
        new("hr.checklists", Hr, "İşe giriş ve çıkış", "user-check", "ik/giris-cikis", 130, HrAccess.ModuleKey, HrAccess.ChecklistsManage, MenuParentId: "hr.onboarding"),
        new("hr.checklist-templates", Hr, "Süreç şablonları", "clipboard-list", "ik/surec-sablonlari", 140, HrAccess.ModuleKey, HrAccess.ChecklistsManage, Tone: AppTone.Teal, MenuParentId: "hr.onboarding"),
        new("hr.announcements", Hr, "Duyurular", "bell", "ik/duyurular", 5, HrAccess.ModuleKey, HrAccess.AnnouncementsRead, Tone: AppTone.Teal, MenuParentId: "hr.company"),
        new("hr.surveys", Hr, "Anketler", "clipboard-list", "ik/anketler", 6, HrAccess.ModuleKey, HrAccess.SurveysRespond, Tone: AppTone.Teal, MenuParentId: "hr.company"),
        new("hr.blog", Hr, "Blog", "file-text", "ik/blog", 7, HrAccess.ModuleKey, HrAccess.BlogRead, Tone: AppTone.Teal, MenuParentId: "hr.company"),
        new("hr.gallery", Hr, "Galeri", "image", "ik/galeri", 8, HrAccess.ModuleKey, HrAccess.GalleryRead, Tone: AppTone.Teal, MenuParentId: "hr.company"),
        new("hr.my-posts", Hr, "Yazılarım", "pencil", "ik/yazilarim", 9, HrAccess.ModuleKey, HrAccess.BlogWrite, Tone: AppTone.Teal, MenuParentId: "hr.company"),
        new("hr.blog-admin", Hr, "Blog yönetimi", "file-text", "ik/blog-yonetimi", 170, HrAccess.ModuleKey, HrAccess.BlogManage, MenuParentId: "hr.content-admin"),
        new("hr.gallery-admin", Hr, "Galeri yönetimi", "image", "ik/galeri-yonetimi", 180, HrAccess.ModuleKey, HrAccess.GalleryManage, MenuParentId: "hr.content-admin"),
        new("hr.survey-admin", Hr, "Anket yönetimi", "clipboard-list", "ik/anket-yonetimi", 160, HrAccess.ModuleKey, HrAccess.SurveysManage, MenuParentId: "hr.content-admin"),
        new("hr.announcement-admin", Hr, "Duyuru yönetimi", "bell", "ik/duyuru-yonetimi", 150, HrAccess.ModuleKey, HrAccess.AnnouncementsManage, MenuParentId: "hr.content-admin"),
        new("hr.expense-claims", Hr, "Masraf beyanları", "coins", "ik/masraf-beyanlari", 90, HrAccess.ModuleKey, AnyPermission: [HrAccess.ExpensesApprove, HrAccess.ExpensesManage, HrAccess.ExpensesPay]),

        // Bordro (ADR-0063): yalnız hr.payroll.view izinli kullanıcıya görünür; hiçbir varsayılan rol şablonunda (İK uzmanı dahil) bu izin yoktur.
        new("hr.payroll-periods", Hr, "Bordro dönemleri", "coins", "ik/bordro/donemler", 200, HrAccess.ModuleKey, HrAccess.PayrollView, MenuParentId: "hr.payroll"),
        new("hr.salary-cards", Hr, "Ücret kartları", "wallet", "ik/bordro/ucret-kartlari", 210, HrAccess.ModuleKey, HrAccess.PayrollView, Tone: AppTone.Teal, MenuParentId: "hr.payroll"),
        new("hr.payroll-parameters", Hr, "Mevzuat tablosu", "landmark", "ik/bordro/mevzuat", 220, HrAccess.ModuleKey, HrAccess.PayrollView, MenuParentId: "hr.payroll"),

        new(Fleet, null, "Filo", "car-front", null, 45, ModuleKey: FleetAccess.ModuleKey, Group: OperationsGroup, Description: "Araçları, bakımları ve araç belgelerini izleyin."),
        // Sekme ev sahipleri (bkz. İK): menüde tek satır, bağlı ekranlar sayfada sekmedir.
        new("fleet.vehicle-hub", Fleet, "Araçlar", "truck", null, 10, FleetAccess.ModuleKey),
        new("fleet.vehicles", Fleet, "Araçlar", "truck", "filo/araclar", 10, FleetAccess.ModuleKey, FleetAccess.VehiclesRead, MenuParentId: "fleet.vehicle-hub"),
        new("fleet.maintenance", Fleet, "Bakım kayıtları", "wrench", "filo/bakimlar", 20, FleetAccess.ModuleKey, FleetAccess.MaintenanceRead, Tone: AppTone.Teal),
        new("fleet.credentials", Fleet, "Araç belgeleri", "calendar", "filo/belgeler", 30, FleetAccess.ModuleKey, FleetAccess.VehiclesRead, Tone: AppTone.Indigo, MenuParentId: "fleet.vehicle-hub"),

        new(Accounting, null, "Muhasebe", "landmark", null, 48, ModuleKey: AccountingAccess.ModuleKey, Group: ManagementGroup, Description: "Cari hesapları, faturaları, tahsilat ve ödemeleri, hesap planını, yevmiye fişlerini ve mizanı yönetin."),
        // Sekme ev sahipleri (bkz. İK): menüde tek satır, bağlı ekranlar sayfada sekmedir.
        new("accounting.returns", Accounting, "İadeler", "repeat", null, 35, AccountingAccess.ModuleKey),
        new("accounting.cash", Accounting, "Tahsilat ve ödemeler", "wallet", null, 40, AccountingAccess.ModuleKey),
        new("accounting.books", Accounting, "Defter", "layers", null, 60, AccountingAccess.ModuleKey),
        new("accounting.accounts", Accounting, "Cari hesaplar", "users", "muhasebe/cariler", 10, AccountingAccess.ModuleKey, AccountingAccess.AccountsRead),
        new("accounting.sales-invoices", Accounting, "Satış faturaları", "file-text", "muhasebe/satis-faturalari", 20, AccountingAccess.ModuleKey, AccountingAccess.SalesInvoicesRead, Tone: AppTone.Teal),
        new("accounting.purchase-invoices", Accounting, "Alış faturaları", "file-pen-line", "muhasebe/alis-faturalari", 30, AccountingAccess.ModuleKey, AccountingAccess.PurchaseInvoicesRead, Tone: AppTone.Indigo),
        new("accounting.sales-returns", Accounting, "Satıştan iadeler", "repeat", "muhasebe/satis-iadeleri", 35, AccountingAccess.ModuleKey, AccountingAccess.SalesReturnsRead, Tone: AppTone.Teal, MenuParentId: "accounting.returns"),
        new("accounting.purchase-returns", Accounting, "Alıştan iadeler", "repeat", "muhasebe/alis-iadeleri", 36, AccountingAccess.ModuleKey, AccountingAccess.PurchaseReturnsRead, Tone: AppTone.Indigo, MenuParentId: "accounting.returns"),
        new("accounting.receipts", Accounting, "Tahsilatlar", "wallet", "muhasebe/tahsilatlar", 40, AccountingAccess.ModuleKey, AccountingAccess.ReceiptsRead, Tone: AppTone.Teal, MenuParentId: "accounting.cash"),
        new("accounting.disbursements", Accounting, "Ödemeler", "coins", "muhasebe/odemeler", 50, AccountingAccess.ModuleKey, AccountingAccess.DisbursementsRead, Tone: AppTone.Indigo, MenuParentId: "accounting.cash"),
        new("accounting.sales-refunds", Accounting, "Müşteriye para iadeleri", "wallet", "muhasebe/satis-para-iadeleri", 55, AccountingAccess.ModuleKey, AccountingAccess.SalesRefundsRead, Tone: AppTone.Teal, MenuParentId: "accounting.returns"),
        new("accounting.purchase-refunds", Accounting, "Tedarikçiden para iadeleri", "coins", "muhasebe/alis-para-iadeleri", 56, AccountingAccess.ModuleKey, AccountingAccess.PurchaseRefundsRead, Tone: AppTone.Indigo, MenuParentId: "accounting.returns"),
        new("accounting.ledger", Accounting, "Hesap planı", "layers", "muhasebe/hesap-plani", 60, AccountingAccess.ModuleKey, AccountingAccess.LedgerRead, MenuParentId: "accounting.books"),
        new("accounting.journal", Accounting, "Yevmiye fişleri", "clipboard-list", "muhasebe/yevmiye", 70, AccountingAccess.ModuleKey, AccountingAccess.JournalRead, Tone: AppTone.Indigo, MenuParentId: "accounting.books"),
        new("accounting.e-document-settings", Accounting, "e-Belge ayarları", "badge-check", "muhasebe/e-belge-ayarlari", 90, AccountingAccess.ModuleKey, AccountingAccess.EDocumentsRead, Tone: AppTone.Indigo),
        new("accounting.trial-balance", Accounting, "Mizan", "chart-column", "muhasebe/mizan", 80, AccountingAccess.ModuleKey, AccountingAccess.JournalRead, Tone: AppTone.Teal, MenuParentId: "accounting.books"),
        new("accounting.fx-revaluation", Accounting, "Kur değerlemesi", "coins", "muhasebe/kur-degerlemesi", 85, AccountingAccess.ModuleKey, AccountingAccess.JournalPost, Tone: AppTone.Indigo, MenuParentId: "accounting.books"),

        // Rapor merkezi çekirdeğe aittir (modül anahtarı yok; yönetim girdileri gibi yalnızca izne bağlıdır). Tek ekranlı olduğu için alt uygulaması yoktur,
        // kendi route'u vardır; /raporlar altındaki oluşturucu ve çalıştırma ekranları da bu uygulamanın bağlamında kalır.
        new(Reports, null, "Raporlar", "chart-column", "raporlar", 85, Permission: ReportAccess.Read, Tone: AppTone.Teal, Group: ManagementGroup, Description: "Operasyon ve performans raporlarını analiz edin."),

        // Onay merkezi çekirdeğe aittir (ADR-0027 Dilim 4a): modül anahtarı yoktur, yalnızca izne bağlıdır.
        new(Approvals, null, "Onay merkezi", "badge-check", "onaylar", 84, AnyPermission: [CoreAccess.RequestApprovals, CoreAccess.DecideApprovals, CoreAccess.ManageApprovals], Tone: AppTone.Teal, Group: ManagementGroup, Description: "Bekleyen onayları görüntüleyin ve hızlıca sonuçlandırın."),

        // E-posta şablonları ve imzaları çekirdeğe aittir (ADR-0066): tek kök öge; salt okuma izni olan Yönetim bölümünü görmeden bu ögeyi görür.
        new(Templates, null, "Şablonlar", "mail", "yonetim/sablonlar", 83, AnyPermission: [CoreAccess.ReadTemplates, CoreAccess.ManageTemplates, CoreAccess.ManageSignatures], Tone: AppTone.Teal, Group: ManagementGroup, HostId: Admin, Hosted: new(null, null, 10, ParentEntryId: "admin.messaging"), Description: "E-posta şablonlarını ve imzalarını yönetin."),

        // E-posta gönderim ayarları ve kayıtları çekirdeğe aittir (ADR-0067): tek kök öge, yalnız izne bağlıdır.
        new(Email, null, "E-posta", "arrow-left-right", "yonetim/eposta", 82, AnyPermission: [CoreAccess.ReadEmail, CoreAccess.ManageEmail], Tone: AppTone.Teal, Group: ManagementGroup, HostId: Admin, Hosted: new(null, null, 20, ParentEntryId: "admin.messaging"), Description: "Gönderen kimliğini ve e-posta gönderim kayıtlarını yönetin."),

        // Veri yönetimi: CRM mükerrer algılama kuralları (ADR-0013 eki); modül anahtarı ve izne bağlı tek kök öge.
        new(DataManagement, null, "Veri yönetimi", "layers", "yonetim/veri", 81, ModuleKey: CrmAccess.ModuleKey, AnyPermission: [CrmAccess.DuplicateRulesRead, CrmAccess.DuplicateRulesManage, CrmAccess.DuplicateScansRun, CrmAccess.DuplicateScansRead, CrmAccess.BulkDeletesRun, CrmAccess.BulkDeletesRead], Tone: AppTone.Teal, Group: ManagementGroup, HostId: Admin, Hosted: new(null, null, 72), Description: "Mükerrer algılama kurallarını yönetin."),

        // Sistem işleri: zamanlanmış işleri izleme, duraklatma ve geçmiş; çekirdeğe aittir, tek kök öge, yalnız izne bağlıdır.
        new(SystemJobs, null, "Sistem işleri", "clock", "yonetim/sistem-isleri", 80, AnyPermission: [CoreAccess.ReadJobs, CoreAccess.ManageJobs], Tone: AppTone.Teal, Group: ManagementGroup, HostId: Admin, Hosted: new(null, null, 71), Description: "Zamanlanmış işleri izleyin, duraklatın ve çalışma geçmişini görün."),

        new(Admin, null, "Yönetim", "settings", null, 90, AnyPermission: CoreAccess.AdministrationPermissions, Tone: AppTone.Teal, Group: ManagementGroup, Description: "Sistem, kullanıcı ve genel yönetim ayarlarını belirleyin."),
        new("admin.home", Admin, "Genel bakış", "dashboard", "yonetim", 10, AnyPermission: CoreAccess.AdministrationPermissions, ExactMatch: true, AlsoRoutes: ["yonetim/alan-ve-lookup-ayarlari", "yonetim/destek-erisimi"]),
        // Sekme ev sahipleri (bkz. İK): menüde tek satır, bağlı ekranlar sayfada sekmedir.
        new("admin.org", Admin, "Organizasyon", "building", null, 45),
        new("admin.organization", Admin, "Kuruluş", "wrench", null, 50),
        new("admin.definitions", Admin, "Tanımlar", "hash", null, 55),
        new("admin.customization", Admin, "Özelleştirme", "square-pen", null, 60),
        new("admin.automation-hub", Admin, "Otomasyon ve onay", "zap", null, 65),
        new("admin.messaging", Admin, "E-posta ve şablonlar", "mail", null, 67),
        new("admin.integrations", Admin, "Entegrasyonlar", "globe", null, 69),
        new("admin.users", Admin, "Kullanıcılar", "user-check", "yonetim/kullanicilar", 20, Permission: CoreAccess.ManageUsers, Tone: AppTone.Teal),
        new("admin.teams", Admin, "Ekipler", "users", "yonetim/ekipler", 40, Permission: CoreAccess.ManageUsers, MenuParentId: "admin.org"),
        new("admin.business-units", Admin, "Departmanlar", "building", "yonetim/departmanlar", 20, Permission: CoreAccess.ManageUsers, MenuParentId: "admin.org"),
        new("admin.positions", Admin, "Pozisyonlar", "layers", "yonetim/pozisyonlar", 30, Permission: CoreAccess.ManageUsers, MenuParentId: "admin.org"),
        new("admin.roles", Admin, "Roller", "key", "yonetim/roller", 40, Permission: CoreAccess.ManageRoles, Tone: AppTone.Teal),
        new("admin.companies", Admin, "Şirketler", "landmark", "yonetim/sirketler", 10, Permission: CoreAccess.ManageCompanies, MenuParentId: "admin.org"),
        new("admin.settings", Admin, "Kuruluş ayarları", "wrench", "yonetim/ayarlar", 10, Permission: CoreAccess.ManageSettings, Tone: AppTone.Teal, MenuParentId: "admin.organization"),
        new("admin.usage", Admin, "Kullanım ve plan", "dashboard", "yonetim/kullanim", 20, Permission: CoreAccess.ManageSettings, MenuParentId: "admin.organization"),
        new("admin.system-announcements", Admin, "Sistem duyuruları", "megaphone", "yonetim/sistem-duyurulari", 80, AnyPermission: CoreAccess.AdministrationPermissions),
        new("admin.holidays", Admin, "Resmî tatiller", "sun", "yonetim/resmi-tatiller", 10, Permission: CoreAccess.ManageHolidays, MenuParentId: "admin.definitions"),
        new("admin.exchange-rates", Admin, "Döviz kurları", "landmark", "yonetim/doviz-kurlari", 20, Permission: CoreAccess.ManageExchangeRates, MenuParentId: "admin.definitions"), // ADR-0049 dilim 5a; CRM'den taşındı
        new("admin.numbering", Admin, "Belge numaraları", "hash", "yonetim/belge-numaralari", 30, Permission: CoreAccess.ManageNumbering, MenuParentId: "admin.definitions"), // ADR-0049 dilim 2b
        new("admin.webhooks", Admin, "Webhook'lar", "globe", "yonetim/webhooklar", 10, Permission: CoreAccess.ManageWebhooks, MenuParentId: "admin.integrations"), // ADR-0064 dilim 1b
        new("admin.ai-access", Admin, "Yapay zekâ erişimi", "zap", "yonetim/yapay-zeka", 20, Permission: CoreAccess.ManageSettings, MenuParentId: "admin.integrations"),
        // Denetim kaydı, içe aktarmalar ve otomasyon çalışmaları tek girdide, sekmeli (LogTabs). İçe aktarma ve çalışma ayrıntısı
        // sayfalarının adresleri eski yerlerindedir; bu girdi onlarda da etkin kalır.
        new("admin.logs", Admin, "Günlükler", "history", LogTabs.Route, 70, AnyPermission: LogTabs.Permissions,
            AlsoRoutes: ["yonetim/gunluk", "yonetim/otomasyon/calismalar"]),
        new("admin.automation", Admin, "Otomasyon", "zap", "yonetim/otomasyon", 10, Permission: CoreAccess.ReadAutomation, Tone: AppTone.Teal, MenuParentId: "admin.automation-hub"),
        new("admin.approvals", Admin, "Onay süreçleri", "check-circle", "yonetim/onay-surecleri", 20, Permission: CoreAccess.ManageApprovals, MenuParentId: "admin.automation-hub"),
        new("admin.communication", Admin, "İletişim tercihleri", "mail", "yonetim/iletisim-tercihleri", 30, Permission: CoreAccess.ReadCommunication, MenuParentId: "admin.messaging"),
        new("admin.custom-fields", Admin, "Özel alanlar", "square-pen", "yonetim/ozel-alanlar", 10, Permission: CoreAccess.ManageCustomization, Tone: AppTone.Teal, MenuParentId: "admin.customization"),
        new("admin.lists", Admin, "Listeler", "list", "yonetim/listeler", 20, Permission: CoreAccess.ManageCustomization, MenuParentId: "admin.customization"),
        new("admin.sector-profile", Admin, "Sektör profili", "layers", "yonetim/sektor-profili", 50, Permission: CoreAccess.ManageCustomization, Tone: AppTone.Teal, MenuParentId: "admin.customization"),
        new("admin.form-designer", Admin, "Form tasarımı", "clipboard-list", "yonetim/form-tasarimi", 30, Permission: CoreAccess.ManageCustomization, MenuParentId: "admin.customization"),
        new("admin.import-design", Admin, "İçe aktarma tasarımı", "clipboard-list", "yonetim/ice-aktarma-tasarimi", 40, Permission: CoreAccess.ManageCustomization, MenuParentId: "admin.customization"),

        new(Platform, null, "Platform", "shield-check", null, 100, PlatformOnly: true, Group: ManagementGroup, Description: "Firmaları, lisansları ve platform ayarlarını yönetin."),
        new("platform.home", Platform, "Genel bakış", "dashboard", "platform", 10, PlatformOnly: true, ExactMatch: true, AlsoRoutes: ["platform/denetim", "platform/ekip", "platform/saglik", "platform/sure-takvimi"]),
        new("platform.tenants", Platform, "Firmalar", "building", "platform/firmalar", 20, PlatformOnly: true, Tone: AppTone.Teal),
        // Sekme ev sahipleri: menüde tek satır, bağlı ekranlar sayfada sekmedir.
        new("platform.licensing", Platform, "Lisanslama", "tag", null, 30, PlatformOnly: true),
        new("platform.catalogs", Platform, "Kataloglar", "layers", null, 40, PlatformOnly: true),
        new("platform.modules", Platform, "Modül hakları", "toggle", "platform/moduller", 10, PlatformOnly: true, MenuParentId: "platform.licensing"),
        new("platform.plans", Platform, "Planlar", "tag", "platform/planlar", 20, PlatformOnly: true, MenuParentId: "platform.licensing"),
        new("platform.catalog", Platform, "Modül kataloğu", "package", "platform/katalog", 30, PlatformOnly: true, Tone: AppTone.Teal, MenuParentId: "platform.licensing"),
        new("platform.sectors", Platform, "Sektörler", "layers", "platform/sektorler", 10, PlatformOnly: true, MenuParentId: "platform.catalogs"),
        new("platform.industries", Platform, "Firma sektörleri", "briefcase", "platform/firma-sektorleri", 20, PlatformOnly: true, MenuParentId: "platform.catalogs"),
        new("platform.gtip", Platform, "GTİP kataloğu", "clipboard-list", "platform/gtip", 30, PlatformOnly: true, MenuParentId: "platform.catalogs"),
        new("platform.regime-profiles", Platform, "Rejim profilleri", "shield", "platform/rejim-profilleri", 40, PlatformOnly: true, MenuParentId: "platform.catalogs"),
        new("platform.events", Platform, "Olaylar", "zap", "platform/olaylar", 50, PlatformOnly: true),
        new("platform.system-announcements", Platform, "Sistem duyuruları", "megaphone", "platform/sistem-duyurulari", 49, PlatformOnly: true),
    ];
}
