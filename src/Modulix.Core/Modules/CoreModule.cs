using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Credentials;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Approvals;
using Modulix.Core.Automation;
using Modulix.Core.Events;
using Modulix.Core.Settings;

namespace Modulix.Core.Modules;

/// <summary>Platformun kendi izinleri. Core modülü her tenant için açıktır, kapatılamaz.</summary>
public sealed class CoreModule : IModule
{
    public const string ModuleKey = "core";

    public static class Permissions
    {
        /// <summary>Kullanıcıları ve üyeliklerin rollerini yönetir.</summary>
        public const string ManageUsers = "core.users.manage";

        public const string ManageRoles = "core.roles.manage";

        /// <summary>Kuruluş ve modül ayarlarını yazar; okumak için izin gerekmez.</summary>
        public const string ManageSettings = "core.settings.manage";

        /// <summary>Firmanın resmî tatil listesini yazar (ADR-0049 dilim 6a); okumak için izin gerekmez.</summary>
        public const string ManageHolidays = "core.holidays.manage";

        /// <summary>Firmanın döviz kurlarını yazar (ADR-0049 dilim 5a); okumak için izin gerekmez.</summary>
        public const string ManageExchangeRates = "core.exchange-rates.manage";

        /// <summary>Belge serilerini yapılandırır ve sayacı ileri alır (ADR-0049 dilim 2a).</summary>
        public const string ManageNumbering = "core.numbering.manage";

        /// <summary>Giden webhook uç noktalarını yönetir, test gönderir ve teslim geçmişini görür (ADR-0064). Seçilen olaylar firmadan dışarı gider.</summary>
        public const string ManageWebhooks = "core.webhooks.manage";

        /// <summary>E-posta şablonlarını görür, önizler, deneme e-postası gönderir ve kendi kişisel şablonlarını yönetir (ADR-0066).</summary>
        public const string ReadTemplates = "core.templates.read";

        /// <summary>Kuruluş ve ekip e-posta şablonlarını oluşturur, değiştirir ve siler (ADR-0066).</summary>
        public const string ManageTemplates = "core.templates.manage";

        /// <summary>Belge şablonuyla kayıttan PDF belge üretir (ADR-0066 d4); ayrıca şablon okuma ve kaydın okuma izni gerekir.</summary>
        public const string GenerateDocuments = "core.templates.generate";

        /// <summary>Kuruluş e-posta imzasını yazar ve kullanıcıların kendi imzasını tanımlama ayarını yönetir (ADR-0066 d1b).</summary>
        public const string ManageSignatures = "core.signatures.manage";

        /// <summary>Firmanın e-posta teslim durumunu ve gönderim kayıtlarını görür (ADR-0067 d1).</summary>
        public const string ReadEmail = "core.email.read";

        /// <summary>Firmanın e-posta gönderen adını ve yanıt adresini yönetir, başarısız e-postayı yeniden gönderir (ADR-0067 d1).</summary>
        public const string ManageEmail = "core.email.manage";

        /// <summary>Firmanın zamanlı işlerini, çalışma geçmişini ve bekleyen işleri görür (sistem işleri).</summary>
        public const string ReadJobs = "core.jobs.read";

        /// <summary>Firmanın zamanlı işlerini duraklatır, sürdürür ve şimdi çalıştırır; okumayı da kapsar (sistem işleri).</summary>
        public const string ManageJobs = "core.jobs.manage";

        /// <summary>Yaptırım listesi durumunu ve olası eşleşmeleri görür (ADR-0085); taraf bilgisi ayrıca taraf okuma izni ve kayıt kapsamı ister.</summary>
        public const string ReadSanctions = "core.sanctions.read";

        /// <summary>Tarafı ya da serbest bir adı yaptırım listelerine karşı elle tarar (ADR-0085).</summary>
        public const string ScreenSanctions = "core.sanctions.screen";

        /// <summary>Olası eşleşmeye karar verir: gerçek ya da yanlış eşleşme (ADR-0085).</summary>
        public const string ReviewSanctions = "core.sanctions.review";

        public const string ReadAudit = "core.audit.read";

        /// <summary>Başkasının bir kayıttaki erişimini ("Erişimi denetle", ADR-0069) sorgular; kendi erişimini sormak için gerekmez. Veri erişimi vermez.</summary>
        public const string CheckAccess = "core.access.check";

        /// <summary>Özelleştirme (Y9): özel alanlar, listeler ve sektör profili.</summary>
        public const string ManageCustomization = "core.customization.manage";

        /// <summary>İşletici şirketleri ve kullanıcıların şirket görevlerini yönetir (ADR-0008).</summary>
        public const string ManageCompanies = "core.companies.manage";

        /// <summary>İletişim tercihlerini, izin geçmişini ve engelleri okur (ADR-0025).</summary>
        public const string ReadCommunication = "core.communication.read";

        /// <summary>Kanıtla izin/ret kaydeder (ADR-0025). Engel koymak ve kaldırmak ayrı izindir.</summary>
        public const string ManageCommunication = "core.communication.manage";

        /// <summary>İletişim noktasını engeller ve engeli gerekçeyle kaldırır (ADR-0025).</summary>
        public const string SuppressCommunication = "core.communication.suppress";

        /// <summary>Kural altyapısı (ADR-0027): kuralları, şablonları ve yetenek kataloğunu görüntüler.</summary>
        public const string ReadAutomation = "core.automation.read";

        /// <summary>Kural taslağı oluşturur, düzenler, siler ve yan etkisiz önizler. Yayınlamak ayrı izindir.</summary>
        public const string ManageAutomation = "core.automation.manage";

        /// <summary>Kuralı yayınlar, açar ve kapatır. Yayınlayan, sahip olmadığı izni gerektiren aksiyonu yayınlayamaz.</summary>
        public const string PublishAutomation = "core.automation.publish";

        /// <summary>Kuralı elle çalıştırır (ADR-0027 Dilim 2).</summary>
        public const string RunAutomation = "core.automation.run";

        /// <summary>Otomasyon çalışma geçmişini görüntüler (ADR-0027 Dilim 2).</summary>
        public const string ReadAutomationLogs = "core.automation-logs.read";

        /// <summary>Otomasyonun bekleyen onaylarını karara bağlar (ADR-0027 Dilim 4).</summary>
        public const string ApproveAutomation = "core.automation.approve";

        /// <summary>Onay talebi açar, kendi taleplerini görür ve geri çeker (ADR-0027 Dilim 4a).</summary>
        public const string RequestApprovals = "core.approvals.request";

        /// <summary>Onaycısı olduğu adımlara karar verir; izin tek başına yetmez, kişi adımın onaycısı olmalıdır.</summary>
        public const string DecideApprovals = "core.approvals.decide";

        /// <summary>Onay süreçlerini tanımlar, bütün talepleri görür ve sahipsiz adımın onaycısını değiştirir.</summary>
        public const string ManageApprovals = "core.approvals.manage";

        /// <summary>Rapor merkezini açar, hazır ve paylaşılan raporları çalıştırır (ADR-0035, dilim 3). Veri erişimi vermez: her rapor çalıştıranın kayıt yetkisiyle çalışır.</summary>
        public const string ReadReports = Modulix.Core.Contracts.Reporting.ReportPermissions.Read;

        /// <summary>Kendi raporlarını oluşturur, düzenler ve siler; rapor oluşturucuyu kullanır.</summary>
        public const string ManageReports = "core.reports.manage";

        /// <summary>Kendi raporunu firmayla ya da seçilen kullanıcılarla paylaşır. Paylaşım veri erişimi kazandırmaz.</summary>
        public const string ShareReports = "core.reports.share";

        /// <summary>Rapor sonucunu CSV olarak dışa aktarır (ADR-0035, dilim 4). Dosya yalnızca sahibine, indirme anında yetki yeniden denetlenerek verilir.</summary>
        public const string ExportReports = Modulix.Core.Contracts.Reporting.ReportPermissions.Export;

        /// <summary>Kendi raporlarını zamanlar; zamanlanmış rapor çalışırken sahibinin yetkisi yeniden denetlenir, yetki kaybında teslim durur.</summary>
        public const string ScheduleReports = "core.reports.schedule";

        /// <summary>İçe aktarma başlatır; işlem günlüğünde yalnızca kendi içe aktarmalarını görür (ADR-0033).</summary>
        public const string RunImports = "core.imports.run";

        /// <summary>İşlem günlüğünde firmanın bütün içe aktarmalarını ve satır hatalarını görür (ADR-0033).</summary>
        public const string ReadImports = "core.imports.read";

        /// <summary>
        /// Ortak kişi kayıtlarını (<c>core.person</c>) toplu içe aktarır (ADR-0033; ADR-0042 bölüm 21). Kişinin yazma izni kişiyi kullanan modüllerden
        /// gelir; içe aktarıcı ayrıca o izinlerden birine (ör. çalışan kartı yazma) sahip olmalıdır, kayıt boru hattı bunu denetler.
        /// </summary>
        public const string ImportPeople = "core.people.import";

        /// <summary>İçe aktarılmış kayıtları gerekçeyle toplu geri alır (ADR-0033, Dilim 4).</summary>
        public const string RollbackImports = "core.imports.rollback";
    }

    public string Key => ModuleKey;

    public string DisplayName => "Çekirdek";

    IReadOnlyList<PermissionDefinition> IModule.Permissions { get; } =
    [
        new(Permissions.ManageUsers, "Kullanıcıları ve kullanıcıların rollerini yönetir", "Kullanıcılar"),
        new(Permissions.ManageRoles, "Rolleri ve izinlerini yönetir", "Roller"),
        new(Permissions.ManageSettings, "Kuruluş ve modül ayarlarını değiştirir", "Kuruluş ayarları"),
        new(Permissions.ManageHolidays, "Firmanın resmî tatil listesini düzenler", "Resmî tatiller"),
        new(Permissions.ManageExchangeRates, "Firmanın döviz kurlarını düzenler", "Döviz kurları"),
        new(Permissions.ManageNumbering, "Belge numarası serilerini yapılandırır ve sayacı ileri alır", "Belge numaraları"),
        new(Permissions.ManageWebhooks, "Webhook uç noktalarını yönetir; seçilen olaylar dış sisteme gönderilir", "Webhook'lar"),
        new(Permissions.ReadTemplates, "E-posta şablonlarını görür, önizler ve kendi kişisel şablonlarını yönetir", "E-posta şablonları"),
        new(Permissions.ManageTemplates, "Kuruluş ve ekip e-posta şablonlarını oluşturur, değiştirir ve siler", "E-posta şablonları"),
        new(Permissions.GenerateDocuments, "Belge şablonlarıyla kayıtlardan PDF belge oluşturur", "Belge şablonları"),
        new(Permissions.ManageSignatures, "Kuruluş e-posta imzasını yazar ve kullanıcıların kendi imzasını tanımlama ayarını yönetir", "E-posta şablonları"),
        new(Permissions.ReadEmail, "Firmanın e-posta teslim durumunu ve gönderim kayıtlarını görür", "E-posta"),
        new(Permissions.ManageEmail, "Firmanın e-posta gönderen adını ve yanıt adresini yönetir, başarısız e-postayı yeniden gönderir", "E-posta"),
        new(Permissions.ReadJobs, "Firmanın zamanlı işlerini, çalışma geçmişini ve bekleyen işleri görür", "Sistem işleri"),
        new(Permissions.ManageJobs, "Firmanın zamanlı işlerini duraklatır, sürdürür ve şimdi çalıştırır; işleri görmeyi de kapsar", "Sistem işleri"),
        new(Permissions.ReadSanctions, "Yaptırım listesi durumunu ve olası eşleşmeleri görüntüler", "Yaptırım taraması"),
        new(Permissions.ScreenSanctions, "Firmayı ya da bir adı yaptırım listelerinde tarar", "Yaptırım taraması"),
        new(Permissions.ReviewSanctions, "Olası yaptırım eşleşmesine gerekçeyle karar verir", "Yaptırım taraması"),
        new(Permissions.ReadAudit, "Denetim kaydını görüntüler", "Denetim kaydı"),
        new(Permissions.CheckAccess, "Başkasının bir kayıttaki erişimini nedenleriyle sorgular", "Erişim denetimi"),
        new(Permissions.ManageCustomization, "Özel alanları ve listeleri düzenler", "Özelleştirme"),
        new(Permissions.ManageCompanies, "İşletici şirketleri ve kullanıcıların şirket görevlerini yönetir", "Şirketler"),
        new(Permissions.ReadCommunication, "İletişim tercihlerini, izin geçmişini ve engelleri görüntüler", "İletişim tercihleri"),
        new(Permissions.ManageCommunication, "İletişim izni ve ret kaydeder (kanıtla)", "İletişim tercihleri"),
        new(Permissions.SuppressCommunication, "İletişim noktasını engeller ve engeli gerekçeyle kaldırır", "İletişim tercihleri"),
        new(Permissions.ReadAutomation, "Otomasyon kurallarını ve yeteneklerini görüntüler", "Otomasyon"),
        new(Permissions.ManageAutomation, "Otomasyon kuralı taslağı oluşturur, düzenler ve önizler", "Otomasyon"),
        new(Permissions.PublishAutomation, "Otomasyon kuralını yayınlar, açar ve kapatır", "Otomasyon"),
        new(Permissions.RunAutomation, "Otomasyon kuralını elle çalıştırır", "Otomasyon"),
        new(Permissions.ReadAutomationLogs, "Otomasyon çalışma geçmişini görüntüler", "Otomasyon geçmişi"),
        new(Permissions.ApproveAutomation, "Otomasyonun bekleyen onaylarını karara bağlar", "Otomasyon"),
        new(Permissions.RequestApprovals, "Onay talebi açar ve kendi taleplerini izler", "Onaylar"),
        new(Permissions.DecideApprovals, "Onaycısı olduğu adımlara karar verir", "Onaylar"),
        new(Permissions.ManageApprovals, "Onay süreçlerini tanımlar ve bütün talepleri yönetir", "Onaylar"),
        new(Permissions.ReadReports, "Rapor merkezini açar ve raporları çalıştırır", "Raporlar"),
        new(Permissions.ManageReports, "Kendi raporlarını oluşturur, düzenler ve siler", "Raporlar"),
        new(Permissions.ShareReports, "Kendi raporunu firmayla ya da kullanıcılarla paylaşır", "Raporlar"),
        new(Permissions.ExportReports, "Rapor sonuçlarını CSV olarak dışa aktarır", "Raporlar"),
        new(Permissions.ScheduleReports, "Kendi raporlarını zamanlar", "Raporlar"),
        new(Permissions.RunImports, "İçe aktarma başlatır ve kendi içe aktarmalarını görür", "İçe aktarma"),
        new(Permissions.ReadImports, "Firmanın bütün içe aktarmalarını ve satır hatalarını görüntüler", "İçe aktarma"),
        new(Permissions.RollbackImports, "İçe aktarılmış kayıtları toplu geri alır", "İçe aktarma"),
        new(Permissions.ImportPeople, "Ortak kişi kayıtlarını toplu içe aktarır (kişiyi kullanan bir modülün yazma izniyle birlikte)", "İçe aktarma"),
    ];

    /// <summary>
    /// Ortak kişi kaydının içe aktarılması (ADR-0042 bölüm 21). Kişi bir kez girilir, modüller kullanır: çalışan kartı gibi kişiye bağlı kayıtlar
    /// sonra kişinin e-postasıyla bağlanarak içe aktarılır. Aynı e-postalı kişi olası mükerrerdir (uyarı); kişiler otomatik birleştirilmez.
    /// </summary>
    IReadOnlyList<ImportDefinition> IModule.Imports { get; } =
    [
        new(SharedEntities.Person, "Kişi (ortak kayıt)", Permissions.ImportPeople,
        [
            new("firstName", "Ad", Required: true),
            new("lastName", "Soyad", Required: true),
            new("email", "E-posta"),
            new("phone", "Telefon"),
            new("title", "Unvan"),
        ])
        {
            MatchRules = [new("email", "email")],
        },
        new(Modulix.Core.Contracts.Calendar.CalendarEntities.Holiday, "Resmî tatil", Permissions.ManageHolidays,
        [
            new("date", "Tarih", ImportFieldType.Date, Required: true),
            new("name", "Ad", Required: true),
            new("halfDay", "Yarım gün", ImportFieldType.YesNo),
        ])
        {
            MatchRules = [new("date", null, Exact: true)],
        },
    ];

    /// <summary>Çekirdeğin olay abonelikleri (ADR-0007).</summary>
    public static class Subscriptions
    {
        /// <summary>
        /// Kayıt başkasına atanınca yeni sorumluya e-posta. Kayıt türleri, modüllerin <see cref="IModule.OwnedRecords"/>
        /// ile bildirdiği türlerdir (katalog doldurur); yeni modül ek iş yapmadan katılır.
        /// </summary>
        public const string AssignmentEmail = "core.assignment-email";

        /// <summary>
        /// Kural altyapısı (ADR-0027, Dilim 2): kayıt olayını kuralların tetikleyicisiyle eşler ve çalışma satırı yazar. Kayıt türleri,
        /// modüllerin <see cref="IModule.Automation"/> ile bildirdiği türlerdir (katalog doldurur); hiçbiri yoksa abonelik de yoktur.
        /// </summary>
        public const string Automation = "core.automation";

        /// <summary>Kayda bağlı onayın bütünlüğü (ADR-0027 Dilim 4c): korunan alan değişince bekleyen talep geçersizleşir.</summary>
        public const string Approvals = "core.approvals";

        /// <summary>Silinen kaydın dosyaları (ADR-0040 dilim 3): bütün kayıt türlerinin silinme olayında kaydın dosyaları silinir.</summary>
        public const string FileCleanup = "core.file-cleanup";

        /// <summary>
        /// Giden webhook (ADR-0064): iş olaylarını abone uç noktaların teslim satırlarına çevirir; teslim işinin sistem kimliği de budur. Olay türleri
        /// modüllerin beyan ettiği bütün iş olaylarıdır (katalog doldurur); hiçbiri yoksa abonelik yoktur. İzin bildirmez: hassas alan dışarı gitmez.
        /// </summary>
        public const string Webhooks = "core.webhooks";
    }

    /// <summary>Denetim kayıt türleri (Y5). Yönetim kayıtlarının değerleri her denetim okuruna açıktır.</summary>
    public static class AuditedEntityKeys
    {
        public const string Role = "core.role";

        /// <summary>Ekip (Y8): ad, açıklama ve üyeler.</summary>
        public const string Team = "core.team";

        /// <summary>Özel alan tanımı (Y9a); kaydın kimliği alanın kimliğidir.</summary>
        public const string CustomField = "core.custom-field";

        /// <summary>Seçim listesi (Y9b); kaydın kimliği firmanın liste satırının kimliğidir.</summary>
        public const string ChoiceList = "core.choice-list";

        /// <summary>Lookup ayarı (ADR-0016); kaydın kimliği firmanın ayar satırının kimliğidir.</summary>
        public const string LookupSetting = "core.lookup-setting";

        /// <summary>Form düzeni (ADR-0021); kaydın kimliği firmanın düzen satırının kimliğidir.</summary>
        public const string FormLayout = "core.form-layout";

        /// <summary>İçe aktarma tasarımı (ADR-0033); kaydın kimliği firmanın tasarım satırının kimliğidir.</summary>
        public const string ImportDesign = "core.import-design";

        /// <summary>Kayda bağlı dosya (ADR-0040); kaydın kimliği dosyanın kimliğidir.</summary>
        public const string File = "core.file";

        public const string Membership = "core.membership";

        /// <summary>İşletici şirket (ADR-0008): ad ve varsayılan olup olmadığı; kaydın kimliği şirketin kimliğidir.</summary>
        public const string Company = "core.company";

        /// <summary>Şube (ADR-0008): ad ve bağlı olduğu şirket; kaydın kimliği şubenin kimliğidir.</summary>
        public const string Branch = "core.branch";

        /// <summary>Departman (ADR-0026): ad, kod, tür, üst departman ve açık/kapalı; kaydın kimliği departmanın kimliğidir.</summary>
        public const string BusinessUnit = "core.business-unit";

        /// <summary>Otomasyon kuralı (ADR-0027); kaydın kimliği kuralın kimliğidir. Tanımın okunabilir özeti yazılır.</summary>
        public const string AutomationRule = "core.automation-rule";

        /// <summary>Onay süreci tanımı (ADR-0027 Dilim 4a); kaydın kimliği tanımın kimliğidir.</summary>
        public const string ApprovalDefinition = "core.approval-definition";

        /// <summary>Belge serisi yapılandırması (ADR-0049 dilim 2a); kaydın kimliği firmanın seri ayarı satırıdır. Sayacı ileri alma da yazılır.</summary>
        public const string NumberSeries = "core.number-series";

        /// <summary>Giden webhook uç noktası (ADR-0064); kaydın kimliği uç noktanın kimliğidir. Sır yazılmaz.</summary>
        public const string Webhook = "core.webhook";

        /// <summary>E-posta şablonu (ADR-0066); kaydın kimliği şablonun kimliğidir. Gövde içeriği yazılmaz, yalnızca değiştiği (özet) yazılır.</summary>
        public const string EmailTemplate = "core.email-template";
        public const string EmailSignature = "core.email-signature";

        /// <summary>Belge şablonu (ADR-0066 d4); kaydın kimliği şablonun kimliğidir. Gövde içeriği yazılmaz.</summary>
        public const string DocumentTemplate = "core.document-template";

        /// <summary>Şablondan üretilen belge (ADR-0066 d4): kim, hangi şablon ve kayıt, dil, dosya adı. Gövde ve alan değerleri yazılmaz.</summary>
        public const string DocumentGeneration = "core.document-generation";

        /// <summary>Firmanın gönderen adı ve yanıt adresi (ADR-0067 d1); kaydın kimliği tenant kimliğidir.</summary>
        public const string EmailSettings = "core.email-settings";

        /// <summary>Elle yeniden gönderilen e-posta (ADR-0067 d1); kaydın kimliği e-postanın kimliğidir. Gövde yazılmaz.</summary>
        public const string EmailMessage = "core.email-message";

        /// <summary>Onay talebi (ADR-0027 Dilim 4a); kaydın kimliği talebin kimliğidir. Karar, not ve atama değişikliği yazılır.</summary>
        public const string ApprovalRequest = "core.approval-request";

        /// <summary>Onay vekâleti (ADR-0027 Dilim 4b); kaydın kimliği vekâletin kimliğidir.</summary>
        public const string ApprovalDelegation = "core.approval-delegation";

        /// <summary>Kayıtlı rapor (ADR-0035, dilim 3); kaydın kimliği raporun kimliğidir. Tanımın okunabilir özeti yazılır.</summary>
        public const string Report = "core.report";

        /// <summary>Kullanıcı panosu (CRM epik E2); kaydın kimliği panonun kimliğidir. Bileşenlerin okunabilir özeti yazılır.</summary>
        public const string Dashboard = "core.dashboard";

        /// <summary>Zamanlanmış rapor (ADR-0035, dilim 4); kaydın kimliği zamanlamanın kimliğidir.</summary>
        public const string ReportSchedule = "core.report-schedule";

        /// <summary>Denetim kaydı arşivi dönemi (ADR-0052 dilim 3); kaydın kimliği arşiv satırının kimliğidir. Yalnızca indirme yazılır.</summary>
        public const string AuditArchive = "core.audit-archive";

        /// <summary>Tenant'ın faaliyet seçimi (ADR-0029); kaydın kimliği tenant'ın kimliğidir, seçimin tamamı bir kayıt olarak yazılır.</summary>
        public const string ActivitySelection = "core.activity-selection";

        /// <summary>Tenant'ın alan kuralı uyarlaması (ADR-0029 K8); kaydın kimliği tenant'ın kimliğidir. Kural anahtarları yazılır.</summary>
        public const string RuleAdaptation = "core.rule-adaptation";

        /// <summary>Yaptırım eşleşmesi kararı (ADR-0085); kaydın kimliği eşleşmenin kimliğidir. Taraf adı yazılmaz.</summary>
        public const string SanctionsMatch = "core.sanctions-match";

        /// <summary>Elle yaptırım taraması (ADR-0085): taraf taramasında kaydın kimliği tarafın kimliğidir; serbest taramada aranan ad yazılır.</summary>
        public const string SanctionsScreening = "core.sanctions-screening";

        /// <summary>Firma alt profili (ADR-0041); seçenekleri aynı kaydın "options" alanında listelenir.</summary>
        public const string SubProfile = "core.sub-profile";

        public const string Tenant = "core.tenant";
        public const string TenantSetting = "core.tenant-setting";
        public const string Audit = "core.audit";

        /// <summary>İletişim tercihi (ADR-0025); kaydın kimliği tercih satırının kimliğidir. Adres maskeli yazılır.</summary>
        public const string CommunicationPreference = "core.communication-preference";

        /// <summary>İletişim engeli (ADR-0025); kaydın kimliği engel satırının kimliğidir. Adres maskeli yazılır.</summary>
        public const string CommunicationSuppression = "core.communication-suppression";

        /// <summary>İletişim konusu tanımı (ADR-0025, dilim 14); kaydın kimliği konu satırının kimliğidir.</summary>
        public const string CommunicationTopic = "core.communication-topic";

        /// <summary>Konu çıkışı/dönüşü (ADR-0025, dilim 14); kaydın kimliği tercih satırının kimliğidir. Adres maskeli yazılır.</summary>
        public const string CommunicationTopicPreference = "core.communication-topic-preference";

        /// <summary>Oturum olayları (giriş, hatalı şifre, kilitlenme, şifre sıfırlama, davet kabulü); kayıt kişinin hesabıdır.</summary>
        public const string Account = "core.account";

        /// <summary>
        /// Olay teslimi (ADR-0007): platform yöneticisinin yeniden deneme ve atlama işlemleri; kaydın kimliği teslimin kimliğidir.
        /// </summary>
        public const string EventDelivery = "core.event-delivery";
    }

    /// <summary>Çekirdeğin firma ayarları (Y6): firma profili ve bölgesel ayarlar.</summary>
    public static class SettingKeys
    {
        /// <summary>Kullanıcılar kendi e-posta imzasını tanımlayabilsin (ADR-0066 d1b). Kapalıyken kullanıcı imzaları saklanır ama kullanılmaz.</summary>
        public const string UserSignaturesEnabled = "core.signatures.user-enabled";

        public const string DisplayName = Modulix.Core.Contracts.Settings.ProfileSettingKeys.DisplayName;
        public const string LegalName = "core.profile.legal-name";
        public const string TaxOffice = "core.profile.tax-office";
        public const string TaxNumber = "core.profile.tax-number";
        public const string Address = "core.profile.address";
        public const string Phone = "core.profile.phone";
        public const string Email = "core.profile.email";
        public const string TimeZone = Modulix.Core.Contracts.Settings.RegionalSettingKeys.TimeZone;
        public const string Currency = Modulix.Core.Contracts.Settings.RegionalSettingKeys.Currency;
        public const string Format = "core.regional.format";
        public const string Language = "core.regional.language";
        public const string RequireTwoFactor = "core.security.require-two-factor";

        /// <summary>Dış yapay zekâ asistanı bağlayıcısı (ADR-0047 Ek A); kapalıysa kişisel erişim anahtarı üretilemez ve mevcut anahtarlar çalışmaz.</summary>
        public const string AiConnectorEnabled = "core.ai-connector.enabled";

        /// <summary>
        /// Bağlayıcı asistanı öneri bırakabilsin mi (ADR-0047 dilim 4; varsayılan kapalı). <see cref="AiConnectorEnabled"/> de açık olmalıdır.
        /// </summary>
        public const string AiProposalsEnabled = "core.ai-connector.proposals.enabled";

        /// <summary>Firmanın vurgu rengi, açık ve koyu tema (E8); kurallar <see cref="Settings.AccentColor"/>'tadır. Boşsa varsayılan marka rengi.</summary>
        public const string AccentLight = "core.appearance.accent-light";

        public const string AccentDark = "core.appearance.accent-dark";

        /// <summary>Firmanın çalışma günleri ve mesai saatleri (ADR-0049 dilim 6c); seçenekler <see cref="Contracts.Calendar.WorkWeek"/>'tedir.</summary>
        public const string WorkDays = "core.calendar.work-days";

        public const string WorkHours = "core.calendar.work-hours";

        /// <summary>Fatura kuru kuralı (ADR-0049 dilim 5d devamı); değerler <see cref="Contracts.Currency.InvoiceRateRules"/>'tadır.</summary>
        public const string InvoiceRateRule = "core.exchange-rates.invoice-rule";

        /// <summary>Acil durdurma (ADR-0027): "Hayır" ise firmanın hiçbir kuralı çalışmaz; kuyruktaki çalışmalar iptal edilir.</summary>
        public const string AutomationEnabled = "core.automation.enabled";

        /// <summary>
        /// Başarılı girişler denetim kaydına yazılsın mı (ADR-0075). Başarısız giriş, kilitlenme, parola, iki adım ve destek erişimi
        /// girişi bu ayardan bağımsız yazılır.
        /// </summary>
        public const string AuditSignIns = "core.audit.sign-ins";

        /// <summary>Yapay zekâ erişimi: "Hayır" ise firmada yapay zekâ özellikleri kapalıdır (varsayılan kapalı; açık rıza).</summary>
        public const string AiEnabled = "core.ai.enabled";

        /// <summary>Yönetici hiyerarşisi kipi (ADR-0070): <see cref="HierarchyModes"/> değerlerinden biri; varsayılan kapalı.</summary>
        public const string HierarchyMode = "core.hierarchy.mode";

        /// <summary>Yönetici hiyerarşisinde yöneticinin kaç seviye aşağıyı görebileceği (1-100, varsayılan <see cref="HierarchyModes.DefaultDepth"/>).</summary>
        public const string HierarchyDepth = "core.hierarchy.depth";
    }

    /// <summary>Yönetici hiyerarşisi ayarlarının değerleri (ADR-0070).</summary>
    public static class HierarchyModes
    {
        public const string Off = "off";
        public const string Manager = "manager";
        public const string Position = "position";

        public const int DefaultDepth = 3;
        public const int MinDepth = 1;
        public const int MaxDepth = 100;
    }

    /// <summary>Evet/Hayır ayarlarının değerleri.</summary>
    public static class SettingValues
    {
        public const string Yes = "true";
        public const string No = "false";
    }

    /// <summary>İletişim tercihi denetim değerlerini (maskeli adres, kanıt) yalnızca bu izni olan denetim okuru görür.</summary>
    private const string ReadCommunicationKey = Permissions.ReadCommunication;

    private const string ProfileGroup = "Kuruluş profili";
    private const string RegionalGroup = "Bölgesel ayarlar";
    private const string CalendarGroup = "Çalışma takvimi";
    private const string SecurityGroup = "Güvenlik";
    private const string AutomationGroup = "Otomasyon";
    private const string AiGroup = "Yapay zekâ";
    private const string SignatureGroup = "E-posta imzaları";
    private const string AppearanceGroup = "Görünüm";
    private const string ExchangeRatesGroup = "Döviz kurları";
    private const string HierarchyGroup = "Yönetici hiyerarşisi";

    IReadOnlyList<SettingDefinition> IModule.Settings { get; } =
    [
        new(SettingKeys.DisplayName, "Görünen ad", ProfileGroup, SettingType.Text)
        {
            Description = "Üst çubukta firmanın adı yerine gösterilir. Boşsa firmanın kayıtlı adı kullanılır.",
            MaxLength = 100,
        },
        new(SettingKeys.LegalName, "Ticari unvan", ProfileGroup, SettingType.Text) { MaxLength = 250 },
        new(SettingKeys.TaxOffice, "Vergi dairesi", ProfileGroup, SettingType.Text) { MaxLength = 100 },
        new(SettingKeys.TaxNumber, "Vergi no", ProfileGroup, SettingType.Text)
        {
            MaxLength = 11,
            Pattern = "^[0-9]{10,11}$",
            PatternMessage = "Vergi numarası 10, T.C. kimlik numarası 11 rakamdır.",
        },
        new(SettingKeys.Address, "Adres", ProfileGroup, SettingType.MultilineText) { MaxLength = 500 },
        new(SettingKeys.Phone, "Telefon", ProfileGroup, SettingType.Phone) { MaxLength = 30 },
        new(SettingKeys.Email, "E-posta", ProfileGroup, SettingType.Email),
        new(SettingKeys.AccentLight, "Vurgu rengi (açık tema)", AppearanceGroup, SettingType.Text)
        {
            Description = "Bağlantı, odak ve etkin sekme rengi; #RRGGBB. Boşsa Modulix rengi kullanılır. Okunabilirlik için açık zeminde en az 4.5:1 kontrast gerekir.",
            MaxLength = 7,
            Pattern = Settings.AccentColor.Pattern,
            PatternMessage = "Renk #RRGGBB biçiminde olmalıdır (ör. #1F1F23).",
        },
        new(SettingKeys.AccentDark, "Vurgu rengi (koyu tema)", AppearanceGroup, SettingType.Text)
        {
            Description = "Koyu temadaki vurgu rengi; #RRGGBB. Boşsa Modulix rengi kullanılır. Koyu zeminde en az 4.5:1 kontrast gerekir.",
            MaxLength = 7,
            Pattern = Settings.AccentColor.Pattern,
            PatternMessage = "Renk #RRGGBB biçiminde olmalıdır (ör. #F4F4F5).",
        },
        new(SettingKeys.TimeZone, "Saat dilimi", RegionalGroup, SettingType.Choice, RegionalOptions.DefaultTimeZone)
        {
            Description = "Ekranlardaki tarih ve saatler, denetim kaydı ve dışa aktarmalar bu saat dilimini kullanır.",
            Options = RegionalOptions.TimeZones,
        },
        new(SettingKeys.Currency, "Para birimi", RegionalGroup, SettingType.Choice, RegionalOptions.DefaultCurrency)
        {
            Description = "Yeni kayıtlarda varsayılan para birimi. Mevcut kayıtların para birimi değişmez.",
            Options = RegionalOptions.Currencies,
        },
        new(SettingKeys.Format, "Tarih ve sayı biçimi", RegionalGroup, SettingType.Choice, RegionalOptions.DefaultFormat)
        {
            Options = RegionalOptions.Formats,
        },
        new(SettingKeys.WorkDays, "Çalışma günleri", CalendarGroup, SettingType.Choice, Contracts.Calendar.WorkWeek.DefaultDays)
        {
            Description = "İzin gün sayısı bu günlere göre hesaplanır; çalışılmayan günler ve Yönetim > Resmî tatiller listesindeki günler düşülür. "
                + "Açılmış izin taleplerinin gün sayısı değişmez.",
            Options = [.. Contracts.Calendar.WorkWeek.DayOptions.Select(o => new SettingOption(o.Value, o.Label))],
        },
        new(SettingKeys.InvoiceRateRule, "Fatura kuru kuralı", ExchangeRatesGroup, SettingType.Choice, Contracts.Currency.InvoiceRateRules.Default)
        {
            Description = "Faturaya hangi günün kurunun uygulanacağı. Önceki gün (varsayılan): fatura gününden bir önceki günün kuru, yani önceki iş günü yayımlanan kur "
                + "(hafta sonu ve tatilde en yeni önceki kur). Fatura günü: fatura tarihinin kuru. Kur yoksa uydurulmaz. Kesilmiş faturalara etki etmez.",
            Options = [new SettingOption(Contracts.Currency.InvoiceRateRules.PreviousDay, "Önceki iş günü kuru"), new SettingOption(Contracts.Currency.InvoiceRateRules.SameDay, "Fatura günü kuru")],
        },
        new(SettingKeys.WorkHours, "Mesai saatleri", CalendarGroup, SettingType.Choice, Contracts.Calendar.WorkWeek.DefaultHours)
        {
            Description = "Firmanın iş takvimini kullanan hesaplar (ör. iş saatiyle ölçülen süreler) bu saatleri kullanır. Saatler firmanın saat dilimindedir.",
            Options = [.. Contracts.Calendar.WorkWeek.HourOptions.Select(o => new SettingOption(o.Value, o.Label))],
        },
        new(SettingKeys.Language, "Arayüz dili", RegionalGroup, SettingType.Choice, LanguageOptions.Default)
        {
            Description = "Firmanın varsayılan dili. Dilini kendi hesabında seçmiş kullanıcılar kendi dilini görür. Kayıtlı veriler değişmez.",
            Options = LanguageOptions.Languages,
        },

        // Y7b: açıkken iki adımlı doğrulaması kapalı biri bu firmanın ekranlarına giremez, önce kurulumu yapar.
        new(SettingKeys.RequireTwoFactor, "İki adımlı doğrulama zorunlu", SecurityGroup, SettingType.Choice, SettingValues.No)
        {
            Description = "Açıksa iki adımlı doğrulaması kapalı kullanıcılar firmaya girmeden önce doğrulama uygulamasını kurar. "
                + "Açabilmek için sizin iki adımlı doğrulamanız açık olmalı.",
            Options = [new(SettingValues.No, "Hayır"), new(SettingValues.Yes, "Evet")],
        },

        // ADR-0047 Ek A: dış yapay zekâ asistanı bağlayıcısı; varsayılan kapalı.
        new(SettingKeys.AiConnectorEnabled, "Yapay zekâ asistan bağlantısı", SecurityGroup, SettingType.Choice, SettingValues.No)
        {
            Description = "Açılırsa üyeler kişisel erişim anahtarı üretip kendi yetkileriyle kayıtları okuyan bir dış yapay zekâ asistanı bağlayabilir. "
                + "Okunan veri kullanıcının seçtiği asistan sağlayıcısına gider. Kapatılınca bütün anahtarlar çalışmaz.",
            Options = [new(SettingValues.No, "Hayır"), new(SettingValues.Yes, "Evet")],
        },

        // ADR-0047 dilim 4: asistan öneri bırakır, kişi arayüzde onaylar; varsayılan kapalı.
        new(SettingKeys.AiProposalsEnabled, "Yapay zekâ asistanı öneri bırakabilsin", SecurityGroup, SettingType.Choice, SettingValues.No)
        {
            Description = "Açılırsa bağlı asistan kayıt yazmaz, yalnızca öneri bırakır; öneriyi asistanı bağlayan kullanıcı kendi yetkisiyle onaylarsa uygulanır. "
                + "Yapay zekâ asistan bağlantısı da açık olmalıdır.",
            Options = [new(SettingValues.No, "Hayır"), new(SettingValues.Yes, "Evet")],
        },

        new(SettingKeys.AutomationEnabled, "Otomasyon kuralları çalışsın", AutomationGroup, SettingType.Choice, SettingValues.Yes)
        {
            Description = "Hayır derseniz bu firmanın hiçbir otomasyon kuralı çalışmaz ve kuyruktaki çalışmalar iptal edilir; kurallar silinmez. "
                + "Beklenmedik bir davranışta hızlıca durdurmak içindir.",
            Options = [new(SettingValues.No, "Hayır"), new(SettingValues.Yes, "Evet")],
        },

        new(SettingKeys.AuditSignIns, "Başarılı girişleri kaydet", "Denetim", SettingType.Choice, SettingValues.Yes)
        {
            Description = "Hayır derseniz başarılı girişler denetim kaydına yazılmaz. Başarısız girişler, hesap kilitlenmesi, parola ve "
                + "iki adımlı doğrulama olayları ve destek erişimi girişleri her zaman yazılır.",
            Options = [new(SettingValues.No, "Hayır"), new(SettingValues.Yes, "Evet")],
        },

        new(SettingKeys.UserSignaturesEnabled, "Kullanıcılar kendi imzasını tanımlayabilsin", SignatureGroup, SettingType.Choice, SettingValues.Yes)
        {
            Description = "Hayır derseniz kullanıcılar imza yazamaz ve kendi imzaları e-postalara eklenmez (yalnızca kuruluş imzası kullanılır); "
                + "kayıtlı kullanıcı imzaları silinmez, ayar tekrar açılınca geçerli olur.",
            Options = [new(SettingValues.No, "Hayır"), new(SettingValues.Yes, "Evet")],
        },

        new(SettingKeys.AiEnabled, "Yapay zekâ özellikleri açık", AiGroup, SettingType.Choice, SettingValues.No)
        {
            Description = "Açıksa firmanın yapay zekâ özellikleri kullanılabilir. Yapay zekâ yalnızca kullanıcının kendi yetkisi kadar veriye erişir "
                + "ve yaptığı her işlem denetim kaydına yazılır. Kapalıyken hiçbir veri yapay zekâya gönderilmez.",
            Options = [new(SettingValues.No, "Hayır"), new(SettingValues.Yes, "Evet")],
        },

        // ADR-0070: yönetici hiyerarşisi; varsayılan kapalı. Yönetici, astlarının kayıtlarını yalnızca okur (yazma genişlemez).
        new(SettingKeys.HierarchyMode, "Yönetici hiyerarşisi", HierarchyGroup, SettingType.Choice, HierarchyModes.Off)
        {
            Description = "Yönetici seçeneğinde bir yönetici, astlarının (kullanıcıya atanan yöneticiler üzerinden) kayıtlarını okuyabilir; "
                + "Pozisyon seçeneğinde üst pozisyondaki üye, alt pozisyonların üyelerinin kayıtlarını okuyabilir. "
                + "Yalnızca okuma genişler; yazma ve silme yetkisi değişmez. Aynı anda tek kip geçerlidir; kapalıyken ya da kip değişince "
                + "yönetici ve pozisyon ilişkileri saklanır ama kapsamı etkilemez.",
            Options = [new(HierarchyModes.Off, "Kapalı"), new(HierarchyModes.Manager, "Yönetici"), new(HierarchyModes.Position, "Pozisyon")],
        },
        new(SettingKeys.HierarchyDepth, "Hiyerarşi derinliği", HierarchyGroup, SettingType.Text, HierarchyModes.DefaultDepth.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            Description = "Yöneticinin kaç seviye aşağıdaki astların kayıtlarını görebileceği (1-100). 1 yalnızca doğrudan astlardır.",
            MaxLength = 3,
            Pattern = "^([1-9][0-9]?|100)$",
            PatternMessage = "Derinlik 1 ile 100 arasında bir sayı olmalıdır.",
        },
    ];

    /// <summary>
    /// Süreli belge türü (ADR-0038 K3, Y9b): hazır değerler örnektir; tenant kendi türlerini ekler, yeni türde kategori seçilir. Kategori
    /// belgenin hangi kayda eklenebileceğini belirler (araç, sürücü, firma, tesis, çalışan; sahip türünü modül bildirir). Core yalnızca sektörden
    /// bağımsız belgeleri tanımlar; araç belgeleri Filo'dan, sürücü belgeleri Lojistik'ten, antrepo yer türü Depo'dan katkı olarak gelir
    /// (<see cref="IModule.ChoiceValueContributions"/>, H2).
    /// </summary>
    IReadOnlyList<ChoiceListDefinition> IModule.ChoiceLists { get; } =
    [
        new(
            CredentialEntities.TypeList,
            "Süreli belge türü",
            CredentialEntities.Credential,
            "typeKey",
            Required: true,
            [
                new(CredentialCategories.Vehicle, "Araç belgesi"),
                new(CredentialCategories.Driver, "Sürücü belgesi"),
                new(CredentialCategories.Party, "Firma belgesi"),
                new(CredentialCategories.Facility, "Tesis belgesi"),
                new(CredentialCategories.Employee, "Özlük belgesi"),
            ],
            [
                new("AuthorizationCertificate", "Yetki belgesi", CredentialCategories.Party),
                new("PowerOfAttorney", "Vekâletname", CredentialCategories.Party),
                new("OperatingPermit", "Faaliyet izni", CredentialCategories.Facility),
                new("EmploymentContract", "İş sözleşmesi", CredentialCategories.Employee),
                new("HealthReport", "Sağlık raporu", CredentialCategories.Employee),
                new("Diploma", "Diploma", CredentialCategories.Employee),
                new("TrainingCertificate", "Eğitim sertifikası", CredentialCategories.Employee),
                new("OhsTraining", "İş sağlığı ve güvenliği eğitimi", CredentialCategories.Employee),
                new("WorkPermit", "Çalışma izni", CredentialCategories.Employee),
            ]),
        new(
            Place.KindList,
            "Yer türü",
            SharedEntities.Place,
            "kindKey",
            Required: true,
            [
                new(PlaceKindCategories.Site, "Tesis (depo, fabrika)"),
                new(PlaceKindCategories.Port, "Liman"),
                new(PlaceKindCategories.Border, "Sınır kapısı"),
                new(PlaceKindCategories.Customs, "Gümrük"),
                new(PlaceKindCategories.Other, "Diğer"),
            ],
            [
                new("Depot", "Depo", PlaceKindCategories.Site),
                new("Factory", "Fabrika", PlaceKindCategories.Site),
                new("Port", "Liman", PlaceKindCategories.Port),
                new("BorderGate", "Sınır kapısı", PlaceKindCategories.Border),
                new("CustomsOffice", "Gümrük müdürlüğü", PlaceKindCategories.Customs),
                new("Other", "Diğer", PlaceKindCategories.Other),
            ])
        {
            Default = Place.DefaultKind,
        },
    ];

    /// <summary>Core lookup'ları: kural aksiyonlarında üye seçimi ("Bildirim gönder" alıcısı).</summary>
    IReadOnlyList<LookupDefinition> IModule.Lookups { get; } =
    [
        new(NotifyAutomation.RecipientLookup, "core.notification", "userId", "Alıcı", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
            PageSize = 20,
        },
    ];

    /// <summary>Süreli belge formunun varsayılan düzeni; firma Form tasarımı ekranından özelleştirir (ADR-0021).</summary>
    IReadOnlyList<FormDefinition> IModule.Forms { get; } =
    [
        new(CredentialEntities.Credential, "Süreli belge",
        [new(FormDefinition.DefaultTab, "Belge"), new("notlar", "Notlar")],
        [
            new("belge", "Belge", "file-text"),
            new("gecerlilik", "Geçerlilik", "calendar"),
            new("notlar", "Notlar", "message-square", Tab: "notlar"),
            new(FormDefinition.ExtrasSection, "Ek bilgiler", "square-pen", Tab: "notlar"),
        ],
        [
            new("typeKey", "Belge türü", "belge", 6, Required: true, Fixed: true),
            new("documentNo", "Belge no", "belge", 6),
            new("issuedBy", "Veren kurum", "belge", 8),
            new("status", "Durum", "belge", 4, Fixed: true),
            new("validFrom", "Başlangıç", "gecerlilik", 6),
            new("validTo", "Bitiş", "gecerlilik", 6),
            new("notes", "Notlar", "notlar", 12),
        ]),
    ];

    IReadOnlyList<AuditedEntity> IModule.AuditedEntities { get; } =
    [
        new(Modulix.Core.Contracts.Calendar.CalendarEntities.Holiday, "Resmî tatil", null, new Dictionary<string, string>
        {
            ["date"] = "Tarih", ["name"] = "Ad", ["halfDay"] = "Yarım gün",
        }, "name"),
        new(Modulix.Core.Contracts.Currency.CurrencyEntities.ExchangeRate, "Döviz kuru", null, new Dictionary<string, string>
        {
            ["fromCurrency"] = "Kaynak para birimi", ["toCurrency"] = "Hedef para birimi", ["rate"] = "Kur", ["validOn"] = "Geçerli gün", ["source"] = "Kaynak", ["note"] = "Not",
        }, "fromCurrency"),
        new(CredentialEntities.Credential, "Süreli belge", null, new Dictionary<string, string>
        {
            ["ownerEntityKey"] = "Sahip kayıt türü", ["ownerId"] = "Sahip kayıt", ["typeKey"] = "Belge türü", ["documentNo"] = "Belge no",
            ["issuedBy"] = "Veren kurum", ["validFrom"] = "Başlangıç", ["validTo"] = "Bitiş", ["status"] = "Durum", ["notes"] = "Notlar",
        }, "typeKey")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { [CredentialStatuses.Active] = "Geçerli", [CredentialStatuses.Revoked] = "İptal edildi" },
            },
        },
        new(Modulix.Core.Contracts.Notes.NoteEntities.Note, "Not", null, new Dictionary<string, string>
        {
            ["parentEntityKey"] = "Bağlı kayıt türü", ["parentId"] = "Bağlı kayıt", ["body"] = "Not", ["createdByUserId"] = "Yazan", ["createdAt"] = "Yazılma zamanı",
        }, "body"),
        new(AuditedEntityKeys.File, "Dosya", null, new Dictionary<string, string>
        {
            ["fileName"] = "Dosya adı", ["contentType"] = "Tür", ["sizeBytes"] = "Boyut (bayt)", ["sha256"] = "SHA-256 özeti",
            ["entityKey"] = "Bağlı kayıt türü", ["recordId"] = "Bağlı kayıt", ["signature"] = "Tespit edilen imza",
        }, "fileName"),
        new(AuditedEntityKeys.ImportDesign, "İçe aktarma tasarımı", null, new Dictionary<string, string>
        {
            ["entityKey"] = "Kayıt türü", ["enabled"] = "Açık", ["runAutomation"] = "Kurallar ve atama e-postaları çalışır",
            ["excluded"] = "Çıkarılan sütunlar", ["required"] = "Zorunlu sütunlar",
        }, "entityKey"),
        new(AuditedEntityKeys.Role, "Rol", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["permissions"] = "İzinler", ["isSystem"] = "Sistem rolü", ["scope"] = "Kayıt kapsamı",
            ["assignLevel"] = "Atanabilir düzey", ["hideOutOfScopeShared"] = "Kapsam dışı ortak kayıtları gizle",
            ["scopeOverrides"] = "Kayıt türüne göre kapsam", ["menu"] = "Menü düzeni",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["scope"] = new Dictionary<string, string>
                {
                    ["All"] = "Tüm kayıtlar", ["UnitAndBelow"] = "Departmanın ve alt departmanların kayıtları",
                    ["Unit"] = "Departmanın kayıtları", ["Team"] = "Ekibinin kayıtları", ["Own"] = "Yalnızca kendi kayıtları",
                },
                ["assignLevel"] = new Dictionary<string, string>
                {
                    ["User"] = "Yalnızca kullanıcıya", ["Unit"] = "Yalnızca departmana", ["Both"] = "Kullanıcıya ve departmana",
                },
            },
        },
        new(AuditedEntityKeys.Team, "Ekip", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["description"] = "Açıklama", ["members"] = "Üyeler",
        }, "name"),
        new(AuditedEntityKeys.CommunicationPreference, "İletişim tercihi", ReadCommunicationKey, new Dictionary<string, string>
        {
            ["channel"] = "Kanal", ["purpose"] = "Amaç", ["address"] = "Adres (maskeli)", ["status"] = "Durum", ["source"] = "Kaynak",
            ["evidenceRef"] = "Kanıt", ["reason"] = "Gerekçe",
        }, "address")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["Unknown"] = "Bilinmiyor", ["Granted"] = "İzin var", ["Denied"] = "Reddedildi" },
                ["channel"] = new Dictionary<string, string> { ["Email"] = "E-posta", ["Phone"] = "Telefon", ["Sms"] = "SMS", ["WhatsApp"] = "WhatsApp" },
                ["purpose"] = new Dictionary<string, string> { ["Marketing"] = "Pazarlama", ["Transactional"] = "İşlem", ["Service"] = "Hizmet" },
            },
        },
        new(AuditedEntityKeys.CommunicationSuppression, "İletişim engeli", ReadCommunicationKey, new Dictionary<string, string>
        {
            ["channel"] = "Kanal", ["address"] = "Adres (maskeli)", ["reason"] = "Neden", ["source"] = "Kaynak", ["note"] = "Not",
            ["endsAt"] = "Bitiş", ["liftReason"] = "Kaldırma gerekçesi", ["lifted"] = "Kaldırıldı",
        }, "address")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["reason"] = new Dictionary<string, string>
                {
                    ["HardBounce"] = "Kalıcı teslim hatası", ["Complaint"] = "Şikâyet", ["InvalidAddress"] = "Geçersiz adres",
                    ["OptOut"] = "İletişim istemiyor", ["Manual"] = "Elle engel",
                },
                ["channel"] = new Dictionary<string, string> { ["Email"] = "E-posta", ["Phone"] = "Telefon", ["Sms"] = "SMS", ["WhatsApp"] = "WhatsApp" },
            },
        },
        new(AuditedEntityKeys.CommunicationTopic, "İletişim konusu", ReadCommunicationKey, new Dictionary<string, string>
        {
            ["key"] = "Anahtar", ["name"] = "Ad", ["active"] = "Açık",
        }, "name"),
        new(AuditedEntityKeys.CommunicationTopicPreference, "Konu tercihi", ReadCommunicationKey, new Dictionary<string, string>
        {
            ["channel"] = "Kanal", ["address"] = "Adres (maskeli)", ["topic"] = "Konu", ["optedOut"] = "Konudan çıktı", ["source"] = "Kaynak",
        }, "address")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["channel"] = new Dictionary<string, string> { ["Email"] = "E-posta", ["Phone"] = "Telefon", ["Sms"] = "SMS", ["WhatsApp"] = "WhatsApp" },
            },
        },
        new(AuditedEntityKeys.CustomField, "Özel alan", null, new Dictionary<string, string>
        {
            ["entity"] = "Kayıt türü", ["label"] = "Ad", ["key"] = "Anahtar", ["type"] = "Tip", ["required"] = "Zorunlu",
            ["showInList"] = "Listede göster", ["options"] = "Seçenekler", ["archived"] = "Arşivlendi",
        }, "label")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["type"] = new Dictionary<string, string>
                {
                    ["Text"] = "Metin", ["MultilineText"] = "Çok satırlı metin", ["Number"] = "Sayı", ["Date"] = "Tarih",
                    ["YesNo"] = "Evet/hayır", ["Choice"] = "Seçim listesi", ["MultiChoice"] = "Çoklu seçim",
                },
            },
        },
        new(AuditedEntityKeys.ChoiceList, "Liste", null, new Dictionary<string, string>
        {
            ["list"] = "Liste", ["values"] = "Değerler",
        }, "list"),
        new(AuditedEntityKeys.FormLayout, "Form düzeni", null, new Dictionary<string, string>
        {
            ["form"] = "Form", ["tabs"] = "Sekmeler", ["sections"] = "Bölümler", ["required"] = "Zorunlu alanlar", ["hidden"] = "Gizli alanlar", ["source"] = "Düzen kaynağı",
        }, "form"),
        new(AuditedEntityKeys.LookupSetting, "Lookup ayarı", null, new Dictionary<string, string>
        {
            ["lookup"] = "Alan", ["searchable"] = "Aranabilir", ["source"] = "Ayar kaynağı",
        }, "lookup"),
        new(AuditedEntityKeys.Company, "Şirket", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["isDefault"] = "Varsayılan",
        }, "name"),
        new(AuditedEntityKeys.Branch, "Şube", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["company"] = "Şirket",
        }, "name"),
        new(AuditedEntityKeys.BusinessUnit, "Departman", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["code"] = "Kod", ["kind"] = "Tür", ["parent"] = "Üst departman", ["isActive"] = "Etkin",
            ["roles"] = "Roller", ["affectedUsers"] = "Etkilenen kullanıcı",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["kind"] = new Dictionary<string, string> { ["Center"] = "Merkez", ["Dealer"] = "Bayi", ["Other"] = "Diğer" },
            },
        },
        new(AuditedEntityKeys.AutomationRule, "Otomasyon kuralı", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["module"] = "Modül", ["entity"] = "Kayıt türü", ["status"] = "Durum", ["priority"] = "Öncelik",
            ["stopProcessing"] = "Sonraki kuralları durdur", ["activeFrom"] = "Etkinlik başlangıcı", ["activeUntil"] = "Etkinlik bitişi",
            ["version"] = "Sürüm", ["summary"] = "Özet", ["run"] = "Çalışma",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["Draft"] = "Taslak", ["Active"] = "Açık", ["Inactive"] = "Kapalı" },
            },
        },
        new(AuditedEntityKeys.ApprovalDefinition, "Onay süreci", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["description"] = "Açıklama", ["currency"] = "Para birimi", ["isActive"] = "Açık", ["revision"] = "Sürüm", ["steps"] = "Adımlar",
            ["target"] = "Kayıt türü", ["gatedCommands"] = "Onaysız yapılamaz", ["dueInWorkingHours"] = "Süre iş saatiyle",
        }, "name"),
        new(AuditedEntityKeys.SanctionsMatch, "Yaptırım eşleşmesi", Permissions.ReadSanctions, new Dictionary<string, string>
        {
            ["status"] = "Durum", ["reason"] = "Gerekçe", ["source"] = "Liste", ["entryKey"] = "Liste kaydı", ["listVersionId"] = "Liste sürümü",
        })
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string>
                {
                    ["Pending"] = "Bekliyor", ["Confirmed"] = "Gerçek eşleşme", ["FalsePositive"] = "Yanlış eşleşme",
                    ["Delisted"] = "Listeden çıktı", ["Obsolete"] = "Geçersiz",
                },
            },
        },
        new(AuditedEntityKeys.SanctionsScreening, "Yaptırım taraması", Permissions.ReadSanctions, new Dictionary<string, string>
        {
            ["name"] = "Aranan ad", ["status"] = "Sonuç", ["hits"] = "Olası eşleşme sayısı", ["lists"] = "Liste sürümleri",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string>
                {
                    ["Clear"] = "Eşleşme yok", ["PossibleMatch"] = "Olası eşleşme", ["Unavailable"] = "Tarama yapılamadı",
                },
            },
        },
        new(AuditedEntityKeys.Webhook, "Webhook", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["url"] = "Adres", ["eventTypes"] = "Olaylar", ["fieldSelection"] = "Gönderilen alanlar", ["isEnabled"] = "Etkin", ["secret"] = "İmza sırrı", ["reason"] = "Neden", ["resend"] = "Yeniden gönderilen teslim",
        }, "name"),
        new(AuditedEntityKeys.EmailTemplate, "E-posta şablonu", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["entityKey"] = "Kayıt türü", ["usageLabel"] = "Kullanım etiketi", ["scope"] = "Kapsam", ["teamId"] = "Ekip",
            ["status"] = "Durum", ["languages"] = "Diller", ["content"] = "İçerik (özet)", ["testEmail"] = "Deneme e-postası",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["scope"] = new Dictionary<string, string> { ["Organization"] = "Kuruluş", ["Team"] = "Ekip", ["Personal"] = "Yalnızca ben" },
                ["status"] = new Dictionary<string, string> { ["Draft"] = "Taslak", ["Active"] = "Etkin" },
            },
        },
        new(AuditedEntityKeys.DocumentTemplate, "Belge şablonu", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["entityKey"] = "Kayıt türü", ["documentKind"] = "Belge türü", ["scope"] = "Kapsam", ["teamId"] = "Ekip",
            ["status"] = "Durum", ["marginMm"] = "Kenar boşluğu (mm)", ["showLogo"] = "Logo", ["showPageNumber"] = "Sayfa numarası",
            ["languages"] = "Diller", ["content"] = "İçerik (özet)",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["scope"] = new Dictionary<string, string> { ["Organization"] = "Kuruluş", ["Team"] = "Ekip", ["Personal"] = "Yalnızca ben" },
                ["status"] = new Dictionary<string, string> { ["Draft"] = "Taslak", ["Active"] = "Etkin" },
            },
        },
        new(AuditedEntityKeys.DocumentGeneration, "Belge üretimi", null, new Dictionary<string, string>
        {
            ["template"] = "Şablon", ["entityKey"] = "Kayıt türü", ["recordId"] = "Kayıt", ["language"] = "Dil", ["fileName"] = "Dosya adı",
            ["attached"] = "Kaydın dosyalarına eklendi",
        }, "fileName"),
        new(AuditedEntityKeys.EmailSignature, "E-posta imzası", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["kind"] = "Tür", ["isDefault"] = "Varsayılan", ["content"] = "İçerik (özet)",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["kind"] = new Dictionary<string, string> { ["Organization"] = "Kuruluş", ["User"] = "Kullanıcı" },
            },
        },
        new(AuditedEntityKeys.NumberSeries, "Belge serisi", null, new Dictionary<string, string>
        {
            ["series"] = "Seri", ["prefix"] = "Önek", ["digits"] = "Basamak", ["reset"] = "Sıfırlama", ["nextNumber"] = "Sıradaki numara",
            ["company"] = "Şirket",
        }, "series")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["reset"] = new Dictionary<string, string> { ["Never"] = "Sıfırlanmaz", ["Yearly"] = "Her yıl" },
            },
        },
        new(AuditedEntityKeys.ApprovalRequest, "Onay talebi", null, new Dictionary<string, string>
        {
            ["title"] = "Başlık", ["process"] = "Süreç", ["amount"] = "Tutar", ["currency"] = "Para birimi", ["status"] = "Durum",
            ["step"] = "Adım", ["decision"] = "Karar", ["comment"] = "Not", ["approver"] = "Onaycı", ["record"] = "Kayıt", ["reason"] = "Neden", ["onBehalfOf"] = "Adına karar verilen", ["escalated"] = "Süre aşımı",
        }, "title")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["Pending"] = "Bekliyor", ["Approved"] = "Onaylandı", ["Rejected"] = "Reddedildi", ["Withdrawn"] = "Geri çekildi", ["Invalidated"] = "Geçersizleşti" },
                ["decision"] = new Dictionary<string, string> { ["Approved"] = "Onay", ["Rejected"] = "Ret" },
            },
        },
        new(AuditedEntityKeys.ApprovalDelegation, "Onay vekâleti", null, new Dictionary<string, string>
        {
            ["principal"] = "Vekâlet veren", ["delegate"] = "Vekil", ["startsAt"] = "Başlangıç", ["endsAt"] = "Bitiş", ["reason"] = "Gerekçe", ["revokedAt"] = "Geri alındı",
        }, "delegate"),
        new(AuditedEntityKeys.Report, "Rapor", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["description"] = "Açıklama", ["dataset"] = "Veri kümesi", ["visibility"] = "Paylaşım", ["sharedWith"] = "Paylaşılan kullanıcılar",
            ["summary"] = "Özet",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["visibility"] = new Dictionary<string, string> { ["Private"] = "Özel", ["Users"] = "Seçilen kullanıcılar", ["Tenant"] = "Firma" },
            },
        },
        new(AuditedEntityKeys.Dashboard, "Pano", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["widgets"] = "Bileşenler", ["visibility"] = "Paylaşım", ["sharedWith"] = "Paylaşılan kullanıcılar",
            ["isDefault"] = "Varsayılan pano",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["visibility"] = new Dictionary<string, string> { ["Private"] = "Özel", ["Users"] = "Seçilen kullanıcılar", ["Tenant"] = "Firma" },
            },
        },
        new(AuditedEntityKeys.AuditArchive, "Denetim kaydı arşivi", null, new Dictionary<string, string>
        {
            ["period"] = "Dönem", ["rows"] = "Satır sayısı", ["bytes"] = "Boyut (bayt)", ["sha256"] = "SHA-256 özeti",
        }, "period"),
        new(AuditedEntityKeys.ReportSchedule, "Zamanlanmış rapor", null, new Dictionary<string, string>
        {
            ["report"] = "Rapor", ["frequency"] = "Sıklık", ["hour"] = "Saat", ["dayOfWeek"] = "Haftanın günü", ["dayOfMonth"] = "Ayın günü",
            ["enabled"] = "Açık", ["stoppedReason"] = "Durma nedeni",
        }, "report")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["frequency"] = new Dictionary<string, string> { ["Daily"] = "Günlük", ["Weekly"] = "Haftalık", ["Monthly"] = "Aylık" },
            },
        },
        new(AuditedEntityKeys.Membership, "Kullanıcı", null, new Dictionary<string, string>
        {
            ["email"] = "E-posta", ["displayName"] = "Ad soyad", ["status"] = "Durum", ["roles"] = "Roller",
            ["companies"] = "Şirketler", ["businessUnit"] = "Departman", ["manager"] = "Yönetici",
            ["businessUnitChangeReason"] = "Departman değişikliği gerekçesi", ["adminGrantReason"] = "Yönetici yapma gerekçesi", ["businessUnitRecords"] = "Departman değişikliğinde kayıtlar",
            ["invitedAt"] = "Davet", ["lockedOut"] = "Kilit", ["passwordResetRequestedAt"] = "Şifre sıfırlama bağlantısı",
            ["sessionsClosedAt"] = "Oturumları kapatıldı",
        }, "displayName")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["Active"] = "Etkin", ["Disabled"] = "Devre dışı", ["Invited"] = "Davet bekliyor" },
            },
        },
        new(AuditedEntityKeys.Tenant, "Firma bilgileri", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["slug"] = "Kısa ad", ["status"] = "Durum", ["modules"] = "Açık modüller", ["roles"] = "Hazır roller", ["logo"] = "Logo", ["profile"] = "Sektör profili", ["scopeLimits"] = "Kayıt görünürlüğü",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["Active"] = "Açık", ["Closed"] = "Kapalı" },
            },
        },
        new(AuditedEntityKeys.ActivitySelection, "Faaliyet seçimi", null, new Dictionary<string, string>
        {
            ["activities"] = "Seçili faaliyetler",
        }, "activities"),
        new(AuditedEntityKeys.RuleAdaptation, "Alan kuralı uyarlaması", null, new Dictionary<string, string>
        {
            ["rules"] = "Firmanın kuralları", ["disabled"] = "Kapatılan kurallar",
        }, "rules"),
        new(AuditedEntityKeys.SubProfile, "Alt profil", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["code"] = "Kod", ["description"] = "Açıklama", ["activity"] = "Bağlı faaliyet", ["status"] = "Durum", ["options"] = "Seçenekler", ["features"] = "Hizmet özellikleri", ["rules"] = "Kurallar",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["Draft"] = "Taslak", ["Active"] = "Etkin", ["Inactive"] = "Pasif" },
            },
        },
        new(AuditedEntityKeys.TenantSetting, "Firma ayarı", null, new Dictionary<string, string>
        {
            ["key"] = "Ayar", ["value"] = "Değer",
        }, "key"),
        // Ortak kayıtlar (ADR-0006): değerleri ortak kaydı kullanan her modülün okuruna açık olduğu için denetim okuruna da açıktır.
        new(SharedEntities.Party, "Firma (ortak kayıt)", null, new Dictionary<string, string>
        {
            ["kind"] = "Tür", ["name"] = "Ünvan", ["taxOffice"] = "Vergi dairesi", ["taxNumber"] = "Vergi no", ["phone"] = "Telefon",
            ["email"] = "E-posta", ["website"] = "Web sitesi", ["city"] = "Şehir", ["address"] = "Adres",
            ["relationshipRoles"] = "İlişki rolleri", ["customerSectors"] = "Müşteri sektörü", ["serviceNeeds"] = "Hizmet ihtiyacı",
            ["preferredLanguage"] = "Yazışma dili",
        }, "name")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["kind"] = new Dictionary<string, string> { ["Organization"] = "Tüzel kişi", ["Individual"] = "Gerçek kişi" },
                ["preferredLanguage"] = new Dictionary<string, string> { ["tr"] = "Türkçe", ["en"] = "English", ["az"] = "Azərbaycanca" },
            },
        },
        new(SharedEntities.Person, "Kişi (ortak kayıt)", null, new Dictionary<string, string>
        {
            ["firstName"] = "Ad", ["lastName"] = "Soyad", ["email"] = "E-posta", ["phone"] = "Telefon", ["title"] = "Unvan",
            ["partyId"] = "Firma", ["preferredLanguage"] = "Yazışma dili",
        })
        {
            TitleFields = ["firstName", "lastName"],
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["preferredLanguage"] = new Dictionary<string, string> { ["tr"] = "Türkçe", ["en"] = "English", ["az"] = "Azərbaycanca" },
            },
            References = new Dictionary<string, string> { ["partyId"] = SharedEntities.Party },
        },
        new(SharedEntities.PartyRelationship, "Firma ilişkisi (ortak kayıt)", null, new Dictionary<string, string>
        {
            ["partyId"] = "Firma", ["roleCode"] = "İlişki rolü", ["status"] = "Durum", ["startDate"] = "Başlangıç", ["endDate"] = "Bitiş", ["notes"] = "Not",
        }, "roleCode")
        {
            References = new Dictionary<string, string> { ["partyId"] = SharedEntities.Party },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string>
                {
                    ["Prospect"] = "Aday", ["Active"] = "Aktif", ["Suspended"] = "Askıda", ["Ended"] = "Sona erdi",
                },
            },
        },
        new(SharedEntities.Place, "Yer (ortak kayıt)", null, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["kindKey"] = "Tür", ["countryCode"] = "Ülke", ["city"] = "Şehir", ["district"] = "İlçe", ["addressLine"] = "Adres",
            ["postalCode"] = "Posta kodu", ["latitude"] = "Enlem", ["longitude"] = "Boylam", ["isActive"] = "Etkin",
        }, "name"),
        new(AuditedEntityKeys.Audit, "Denetim kaydı", null, new Dictionary<string, string>
        {
            ["filters"] = "Filtreler", ["rows"] = "Satır sayısı",
        }),
        new(AuditedEntityKeys.EventDelivery, "Olay teslimi", null, new Dictionary<string, string>
        {
            ["status"] = "Durum", ["attemptCount"] = "Deneme sayısı", ["subscription"] = "Abonelik", ["eventId"] = "Olay",
            ["eventType"] = "Olay türü", ["entityKey"] = "Kayıt türü", ["recordId"] = "Kayıt",
        }, "subscription")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string>
                {
                    ["Pending"] = "Bekliyor", ["Succeeded"] = "Başarılı", ["Failed"] = "Başarısız", ["Skipped"] = "Atlandı",
                },
            },
        },
        new(AuditedEntityKeys.Account, "Hesap", null, new Dictionary<string, string>
        {
            ["email"] = "E-posta", ["displayName"] = "Ad soyad", ["ip"] = "IP adresi", ["userAgent"] = "Tarayıcı",
            ["reason"] = "Neden", ["sessions"] = "Kapatılan oturum", ["recoveryCodesLeft"] = "Kalan kurtarma kodu",
            ["language"] = "Arayüz dili",
        }, "email")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["reason"] = new Dictionary<string, string>
                {
                    [AccountAuditReasons.WrongPassword] = "Hatalı şifre",
                    [AccountAuditReasons.Locked] = "Hesap kilitliyken deneme",
                    [AccountAuditReasons.WrongTwoFactorCode] = "Hatalı doğrulama kodu",
                },
            },
        },
    ];

    /// <summary>
    /// Atama e-postası: sırası önemsiz, izin bildirmez (alıcının yetkisi gönderim anında, kendi kimliğiyle denetlenir).
    /// Kayıt türleri boş bırakılır; katalog modüllerin sorumlu atanan kayıt türleriyle doldurur.
    /// </summary>
    IReadOnlyList<EventSubscription> IModule.EventSubscriptions { get; } =
    [
        EventSubscription.For<AssignmentEmailSubscriber>(
            Subscriptions.AssignmentEmail, [DomainEventTypes.RecordCreated, DomainEventTypes.RecordUpdated], [], []) with { Ordered = false },
        EventSubscription.For<ApprovalRecordSubscriber>(
            Subscriptions.Approvals, [DomainEventTypes.RecordUpdated], [], []) with { Ordered = false },
        EventSubscription.For<AutomationEventSubscriber>(
            Subscriptions.Automation, [DomainEventTypes.RecordCreated, DomainEventTypes.RecordUpdated], [], []) with { Ordered = false },
        EventSubscription.For<Files.FileCleanupSubscriber>(
            Subscriptions.FileCleanup, [DomainEventTypes.RecordDeleted], [], []) with { Ordered = false },
        // Olay türleri katalogda iş olaylarıyla doldurulur; burada yer tutucu olarak kayıt silme verilir (katalog değiştirir).
        EventSubscription.For<Webhooks.WebhookSubscriber>(
            Subscriptions.Webhooks, [DomainEventTypes.RecordDeleted], [], []) with { Ordered = false },
        // Webhook teslim işinin kimliği (oturumsuz): izin taşımaz, olay işlemez (uç nokta kaydı olay üretmez).
        EventSubscription.For<Webhooks.WebhookDispatchAnchor>(
            Webhooks.WebhookDispatchJob.Identity, [DomainEventTypes.RecordDeleted], [AuditedEntityKeys.Webhook], []),
        // Gelen posta alıcı işinin kimliği (oturumsuz): izin taşımaz; teslim hedefin kendi kimliğiyle yapılır (ADR-0067).
        EventSubscription.For<Email.InboundMailAnchor>(
            // Kayıt türü boş bırakılmaz (boş = her kayıt türü); çapa olay işlemediği için kur işiyle aynı dar tür verilir.
            Email.InboundMailJob.Identity, [DomainEventTypes.RecordDeleted], [Modulix.Core.Contracts.Currency.CurrencyEntities.ExchangeRate], []),
        // Zamanlanmış kur işinin kimliği (oturumsuz): yalnızca kur yazma iznini taşır, olay işlemez.
        EventSubscription.For<Currency.ExchangeRateJobAnchor>(
            Currency.ExchangeRateJob.Identity, [DomainEventTypes.RecordDeleted], [Modulix.Core.Contracts.Currency.CurrencyEntities.ExchangeRate], [Permissions.ManageExchangeRates]),
        // İş geçmişi temizleme işinin kimliği (oturumsuz): izin taşımaz, olay işlemez.
        EventSubscription.For<Jobs.JobHistoryCleanupAnchor>(
            Jobs.JobHistoryCleanupJob.Identity, [DomainEventTypes.RecordDeleted], [AuditedEntityKeys.Webhook], []),
        // Yaptırım taraması işinin kimliği (oturumsuz): izin taşımaz, olay işlemez.
        EventSubscription.For<Sanctions.SanctionsScreeningAnchor>(
            Sanctions.SanctionsScreeningJob.Identity, [DomainEventTypes.RecordDeleted], [AuditedEntityKeys.Webhook], []),
    ];

    /// <summary>
    /// Merkez bankası kur çekimi (ADR-0049 dilim 5d): altı saatte bir. Kaynak <c>ExchangeRates:CentralBank:Enabled</c> ile açılır (varsayılan kapalı);
    /// kapalıyken iş bir şey yapmaz. Yapılandırma <c>Jobs:core.exchange-rates</c>.
    /// </summary>
    IReadOnlyList<ModuleJobDefinition> IModule.Jobs { get; } =
    [
        ModuleJobDefinition.For<Currency.ExchangeRateJob>(Currency.ExchangeRateJob.JobKey, TimeSpan.FromHours(6), Currency.ExchangeRateJob.Identity),
        // Gelen posta alıcısı (ADR-0067): IMAP kutularını iki dakikada bir yoklar.
        ModuleJobDefinition.For<Email.InboundMailJob>(Email.InboundMailJob.JobKey, TimeSpan.FromSeconds(120), Email.InboundMailJob.Identity),
        // Giden webhook teslimi (ADR-0064): kuyruk işi, dakikada bir; sırada iş kalırsa 5 saniye sonra.
        ModuleJobDefinition.For<Webhooks.WebhookDispatchJob>(Webhooks.WebhookDispatchJob.JobKey, TimeSpan.FromMinutes(1), Webhooks.WebhookDispatchJob.Identity)
            with { BusyInterval = TimeSpan.FromSeconds(5) },
        // İş çalışma geçmişi temizliği (sistem işleri): günde bir; 30 günden eski satırları siler. Duraklatılamaz.
        ModuleJobDefinition.For<Jobs.JobHistoryCleanupJob>(Jobs.JobHistoryCleanupJob.JobKey, TimeSpan.FromHours(24), Jobs.JobHistoryCleanupJob.Identity).AsNotPausable(),
        // Yaptırım taraması (ADR-0085): taranmamış, değişmiş ya da liste damgası eski taraflar; sırada iş kalırsa 5 saniye sonra.
        ModuleJobDefinition.For<Sanctions.SanctionsScreeningJob>(Sanctions.SanctionsScreeningJob.JobKey, TimeSpan.FromMinutes(1), Sanctions.SanctionsScreeningJob.Identity)
            with { BusyInterval = TimeSpan.FromSeconds(5) },
    ];

    /// <summary>
    /// Core'un kural yeteneği: sektörden bağımsız aksiyonlar, "Onaya gönder" (Dilim 4c-2) ile kalıcı akışın "Bekle" ve "Onay sonucunu bekle"
    /// adımları (Dilim 4c-4), "Bildirim gönder", "Şablonla e-posta gönder" ve süreli belge kayıt türü (ADR-0038 dilim 2b: bitişe kala tetikleyicisi).
    /// </summary>
    Modulix.Core.Contracts.Automation.AutomationCapabilities IModule.Automation { get; } = new()
    {
        Entities = Modulix.Core.Credentials.CredentialAutomation.Capabilities.Entities,
        Events = Modulix.Core.Credentials.CredentialAutomation.Capabilities.Events,
        Fields = Modulix.Core.Credentials.CredentialAutomation.Capabilities.Fields,
        Actions = [.. Modulix.Core.Approvals.ApprovalAutomation.Capabilities.Actions, .. FlowAutomation.Actions, .. NotifyAutomation.Actions, .. SendTemplateEmailAutomation.Actions],
    };

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<AssignmentEmailSubscriber>();
        services.AddScoped<AutomationEventSubscriber>();
        services.AddScoped<ApprovalRecordSubscriber>();
        services.AddScoped<Files.FileCleanupSubscriber>();
        services.AddScoped<Currency.ExchangeRateJobAnchor>();
        services.AddScoped<Currency.CentralBankRateSync>();
        services.AddScoped<Currency.ExchangeRateJob>();
        services.AddScoped<Webhooks.WebhookSubscriber>();
        services.AddScoped<Email.InboundMailJob>();
        services.AddScoped<Email.InboundMailAnchor>();
        services.AddScoped<Webhooks.WebhookDispatchJob>();
        services.AddScoped<Webhooks.WebhookDispatchAnchor>();
        services.AddScoped<Jobs.JobHistoryCleanupJob>();
        services.AddScoped<Jobs.JobHistoryCleanupAnchor>();
        services.AddScoped<Sanctions.SanctionsScreeningJob>();
        services.AddScoped<Sanctions.SanctionsScreeningAnchor>();
        services.AddScoped<Templates.TemplateFiller>();

        // "Onaya gönder" aksiyonu ve yayındaki süreç adı denetimi (Dilim 4c-2).
        services.AddScoped<Modulix.Core.Approvals.RequestApprovalAction>();
        services.AddScoped<IAutomationStepCheck, Modulix.Core.Approvals.ApprovalProcessCheck>();

        // Kalıcı akışın bekleme adımları ve yayın denetimleri (Dilim 4c-4).
        services.AddScoped<FlowWaitAction>();
        services.AddScoped<FlowAwaitApprovalAction>();
        services.AddScoped<FlowStopAction>();
        services.AddScoped<IAutomationStepCheck, FlowWaitCheck>();
        services.AddScoped<IAutomationStepCheck, FlowAwaitApprovalCheck>();

        // Süreli belgenin tarama kaynağı ve "Bildirim gönder" aksiyonu (ADR-0038 dilim 2b).
        services.AddScoped<Modulix.Core.Credentials.CredentialAutomationRecordSource>();
        services.AddScoped<NotifyAction>();

        // "Şablonla e-posta gönder" aksiyonu ve yayındaki şablon denetimi (ADR-0066 dilim d2).
        services.AddScoped<SendTemplateEmailAction>();
        services.AddScoped<IAutomationStepCheck, SendTemplateEmailCheck>();
    }

    /// <summary>Kişinin çalıştığı firma: kişisi olan taraf silinemez.</summary>
    IReadOnlyList<SharedRecordReference> IModule.SharedRecordReferences { get; } =
    [
        new(SharedEntities.Party, SharedEntities.Person, "partyId", "kişi"),
    ];
}

/// <summary>Başarısız giriş nedenleri (<c>core.account</c> kaydının <c>reason</c> alanı).</summary>
public static class AccountAuditReasons
{
    public const string WrongPassword = "WrongPassword";
    public const string Locked = "Locked";
    public const string WrongTwoFactorCode = "WrongTwoFactorCode";
}
