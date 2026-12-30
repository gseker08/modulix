using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Reporting;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Activities;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Crm.Endpoints;
using Modulix.Modules.Crm.Leads;
using Modulix.Modules.Crm.Lifecycle;
using Modulix.Modules.Crm.Opportunities;
using Modulix.Modules.Crm.Pricing;
using Modulix.Modules.Crm.Quotes;
using Modulix.Modules.Crm.Records;
using Modulix.Modules.Crm.Reporting;
using Modulix.Modules.Crm.Segmentation;
using Modulix.Modules.Crm.Sequences;

namespace Modulix.Modules.Crm;

/// <summary>
/// CRM: firma, kişi, fırsat, aktivite. İlk sektör modülü ve diğerlerinin şablonu:
/// <list type="bullet">
///   <item>Entity'ler <c>Domain</c>, tablo yapılandırması <c>Persistence</c> (şema = modül anahtarı).</item>
///   <item>Her entity için bir kayıt deposu <c>Records</c>; erişim yalnızca kayıt boru hattından geçer.</item>
///   <item>Uç noktalar ve ekranlar modülü değil, yalnızca bu sınıftaki anahtarları ve izinleri bilir.</item>
/// </list>
/// </summary>
public sealed class CrmModule : IModule, IModuleEndpoints, IModulePublicEndpoints
{
    public const string ModuleKey = "crm";

    /// <summary>
    /// Teklif numarası ortak belge serisinden verilir (ADR-0049 dilim 3a): <c>TK-yıl-sıra</c>; revizyonlar ailenin numarasını taşır. Önceki kayıtlar
    /// rastgele sonekli numarasını korur. Fırsat ve müşteri adayı belge değildir, sıralı seriye geçmedi.
    /// </summary>
    public const string QuoteNumberSeries = "crm.quote";

    IReadOnlyList<Modulix.Core.Contracts.Numbering.NumberSeriesDefinition> IModule.NumberSeries { get; } =
    [
        new(QuoteNumberSeries, "Teklif", "TK"),
    ];

    public static class Permissions
    {
        public const string CompaniesRead = "crm.companies.read";
        public const string CompaniesWrite = "crm.companies.write";
        public const string ContactsRead = "crm.contacts.read";
        public const string ContactsWrite = "crm.contacts.write";

        /// <summary>Firmaları / kişileri birleştirir (ADR-0013). Yazma izninden ayrıdır; hiçbir hazır role verilmez.</summary>
        public const string CompaniesMerge = "crm.companies.merge";
        public const string ContactsMerge = "crm.contacts.merge";

        // Kayıt paylaşımı (ADR-0069): kaydı kişi ya da ekiple paylaşma/kaldırma. İzin anahtarı vermez, kayıt kapsamını genişletir; mevcut rollere
        // otomatik eklenmez (bilinçli). Teklifte "crm.quotes.share" müşteri belgesi (PDF) paylaşımı için kullanıldığından kayıt paylaşımı ayrı anahtardır.
        public const string CompaniesShare = "crm.companies.share";
        public const string ContactsShare = "crm.contacts.share";
        public const string LeadsShare = "crm.leads.share";
        public const string OpportunitiesShare = "crm.opportunities.share";
        public const string QuotesRecordShare = "crm.quotes.share-record";
        public const string ActivitiesShare = "crm.activities.share";
        public const string OpportunitiesRead = "crm.opportunities.read";
        public const string OpportunitiesWrite = "crm.opportunities.write";

        // Rakipler (Dynamics "Competitor"): rakip ana kaydı. Dışa aktarma yoktur; silme ayrı izindir (bağlı rakip yine silinemez).
        public const string CompetitorsRead = "crm.competitors.read";
        public const string CompetitorsWrite = "crm.competitors.write";
        public const string CompetitorsDelete = "crm.competitors.delete";

        // Satış belgeleri (Dynamics "Sales literature"): belge ve ürün/rakip bağları. Kalıcı silme yoktur (arşivlenir), silme izni de yoktur.
        public const string SalesDocumentsRead = "crm.sales-documents.read";
        public const string SalesDocumentsWrite = "crm.sales-documents.write";

        // Satış sıraları: tanım okuma/yönetme. Kayda bağlama, çıkarma ve ilerletme kaydın kendi yazma iznine ve veri kapsamına bağlıdır.
        public const string SequencesRead = "crm.sequences.read";
        public const string SequencesManage = "crm.sequences.manage";

        // Müşteri adayı atama kuralları: tanım okuma/yönetme. "Kuralları uygula" ucu kaydın kendi atama iznine (crm.leads.assign) bağlıdır.
        public const string AssignmentRulesRead = "crm.assignment-rules.read";
        public const string AssignmentRulesManage = "crm.assignment-rules.manage";
        public const string QuickCampaignsRead = "crm.quick-campaigns.read";
        public const string QuickCampaignsRun = "crm.quick-campaigns.run";

        // Mükerrer algılama kuralları (ADR-0013 eki): tanım okuma/yönetme (yayınlama ve geri alma da yönetme iznidir).
        public const string DuplicateRulesRead = "crm.duplicate-rules.read";
        public const string DuplicateRulesManage = "crm.duplicate-rules.manage";

        // Toplu mükerrer taraması (ADR-0013 eki, dilim 2): taramayı başlatma/silme/"mükerrer değil" işaretleme ve sonuçları görüntüleme.
        public const string DuplicateScansRun = "crm.duplicate-scans.run";
        public const string DuplicateScansRead = "crm.duplicate-scans.read";

        // Toplu silme (veri katmanı): iş tanımlama/çalıştırma/durdurma ve iş ile çalışma sonuçlarını görüntüleme.
        public const string BulkDeletesRun = "crm.bulk-deletes.run";
        public const string BulkDeletesRead = "crm.bulk-deletes.read";

        // Fırsat yaşam döngüsü (ADR-0017). Aşama değiştirme/bekletme ve kapatma (kazan/kaybet/iptal), mevcut rollerin davranışı
        // bozulmasın diye yazma izniyle de yapılabilir; yeniden açma ve dışa aktarma kesinlikle ayrı izindir ve hiçbir hazır rolde yoktur.
        public const string OpportunitiesChangeStage = "crm.opportunities.change-stage";
        public const string OpportunitiesClose = "crm.opportunities.close";
        public const string OpportunitiesReopen = "crm.opportunities.reopen";
        public const string OpportunitiesExport = "crm.opportunities.export";

        /// <summary>Fırsat tutarı ve olasılığı (Y8b, hassas alan). Olmayan kişi fırsatı görür, bu alanları görmez ve yazamaz.</summary>
        public const string OpportunityAmountsRead = "crm.opportunity-amounts.read";
        public const string ActivitiesRead = "crm.activities.read";
        public const string ActivitiesWrite = "crm.activities.write";

        // Aktivite yaşam döngüsü (ADR-0015). Oluşturma/düzenleme/tamamlama/iptal/silme `write` ile birlikte kalır (mevcut rollerin davranışı
        // değişmesin diye); aşağıdakiler ayrı izinlerdir.

        /// <summary>Aktiviteyi başkasına atar (kendine almak `write` yeter).</summary>
        public const string ActivitiesAssign = "crm.activities.assign";

        /// <summary>Kapanmış (tamamlanmış, iptal, ulaşılamadı, katılım olmadı) aktiviteyi yeniden açar.</summary>
        public const string ActivitiesReopen = "crm.activities.reopen";

        /// <summary>Başkalarının takvimini ve ekip görünümünü görür (yalnız meşguliyet; özel aktivite ayrıntısı değil).</summary>
        public const string ActivitiesManageCalendar = "crm.activities.manage-calendar";

        /// <summary>Özel aktivitelerin ayrıntısını (başlık, açıklama, ilişkiler) kapsamındaysa görür. Hiçbir hazır role verilmez.</summary>
        public const string ActivitiesViewPrivate = "crm.activities.view-private";

        /// <summary>Kendi BCC adresini yönetir, eşleşmeyen e-postalarını görür ve atar (yalnız kendi iletileri).</summary>
        public const string EmailBccUse = "crm.email-bcc.use";

        /// <summary>E-posta eşitleme durumunu (ayar, kutu, etkin adres sayısı) görür; kişi adresi ya da ileti görmez.</summary>
        public const string EmailBccManage = "crm.email-bcc.manage";

        // Lead yönetimi. Atama, nitelendirme, eleme, dönüşüm ve dışa aktarma ayrı izinlerdir; alan düzenleme izninden bağımsızdır.
        public const string LeadsRead = "crm.leads.read";
        public const string LeadsCreate = "crm.leads.create";
        public const string LeadsUpdate = "crm.leads.update";
        public const string LeadsDelete = "crm.leads.delete";
        public const string LeadsAssign = "crm.leads.assign";
        public const string LeadsQualify = "crm.leads.qualify";
        public const string LeadsDisqualify = "crm.leads.disqualify";
        public const string LeadsConvert = "crm.leads.convert";
        public const string LeadsExport = "crm.leads.export";

        /// <summary>Lead toplama formlarını/entegrasyonlarını yönetir (sır yenileme dahil). Hiçbir hazır role verilmez.</summary>
        public const string LeadFormsManage = "crm.lead-forms.manage";

        /// <summary>Müşteri adayı puan kurallarını tanımlar (ADR-0050). Hiçbir hazır role verilmez.</summary>
        public const string LeadScoringManage = "crm.lead-scoring.manage";

        // Ürün/hizmet kataloğu (ADR-0018). Maliyeti görme ayrı izindir; hiçbir hazır role verilmez.
        public const string ProductsRead = "crm.products.read";
        public const string ProductsWrite = "crm.products.write";
        public const string ProductCostsRead = "crm.product-costs.read";

        // Fiyat listeleri, vergi, kur ve indirim politikaları (ADR-0018). Fiyat hesabı (calculate) okuma iznini ister.
        public const string PricesRead = "crm.prices.read";
        public const string PricesWrite = "crm.prices.write";

        // Teklif yönetimi (ADR-0019). Maliyet, indirim, elle fiyat, sunum, iç onay ve müşteri kararı kaydı ayrı izinlerdir.
        public const string QuotesRead = "crm.quotes.read";
        public const string QuotesWrite = "crm.quotes.write";
        public const string QuotesDiscount = "crm.quotes.discount";
        public const string QuotesManualPrice = "crm.quotes.manual-price";
        public const string QuotesApprove = "crm.quotes.approve";
        public const string QuotesPresent = "crm.quotes.present";
        public const string QuotesRecordDecision = "crm.quotes.record-decision";
        public const string QuotesCancel = "crm.quotes.cancel";
        public const string QuotesShare = "crm.quotes.share";
        public const string QuoteRulesManage = "crm.quote-rules.manage";
        public const string QuotesExport = "crm.quotes.export";
        public const string QuoteCostsRead = "crm.quote-costs.read";

        // Satış raporlama ve tahmin (ADR-0035). Rapor görüntüleme, hedef yönetimi ve tahminin her adımı ayrı izindir; hiçbiri veri erişimi kazandırmaz:
        // raporlar kayıt boru hattından okunur, kullanıcının fırsat izni, veri kapsamı ve tutar iznini aşan hiçbir kayıt toplama girmez.
        public const string SalesReportsRead = "crm.sales-reports.read";
        public const string SalesTargetsRead = "crm.sales-targets.read";
        public const string SalesTargetsManage = "crm.sales-targets.manage";
        public const string ForecastsRead = "crm.forecasts.read";
        public const string ForecastsWrite = "crm.forecasts.write";
        public const string ForecastsSubmit = "crm.forecasts.submit";
        public const string ForecastsLock = "crm.forecasts.lock";
        public const string ForecastsReopen = "crm.forecasts.reopen";
    }

    /// <summary>Başka modüllerin kayıt anahtarları (yalnızca kayıt boru hattıyla ve lookup ile okunur; modül başvurusu yok).</summary>
    public static class ExternalEntities
    {
        /// <summary>Pazarlama kampanyası (ADR-0025): müşteri adayı ve fırsatın <c>campaignId</c> bağının hedefi.</summary>
        public const string Campaign = "marketing.campaign";
    }

    /// <summary>Kayıt türleri (boru hattındaki EntityKey).</summary>
    public static class Entities
    {
        public const string Company = "crm.company";
        public const string CalendarFeed = "crm.calendar-feed";
        public const string CalendarConnection = "crm.calendar-connection";
        public const string EmailBccMessage = "crm.email-bcc-message";
        public const string EmailBccAddress = "crm.email-bcc-address";
        public const string Contact = "crm.contact";
        public const string CompanyContact = "crm.company-contact";
        public const string Location = "crm.location";
        public const string Address = "crm.address";
        public const string ContactPoint = "crm.contact-point";
        public const string PersonContactPoint = "crm.person-contact-point";
        public const string CompanyRelation = "crm.company-relation";
        public const string Opportunity = "crm.opportunity";
        public const string OpportunityContact = "crm.opportunity-contact";
        public const string OpportunityCompetitor = "crm.opportunity-competitor";
        public const string OpportunityLine = "crm.opportunity-line";
        public const string Competitor = "crm.competitor";
        public const string SalesDocument = "crm.sales-document";
        public const string SalesDocumentLink = "crm.sales-document-link";
        public const string SalesSequence = "crm.sales-sequence";
        public const string SalesSequenceStep = "crm.sales-sequence-step";
        public const string SalesSequenceEnrollment = "crm.sales-sequence-enrollment";
        public const string LeadAssignmentRule = "crm.lead-assignment-rule";
        public const string LeadAssignmentRuleMember = "crm.lead-assignment-rule-member";
        public const string LeadAssignmentRuleTeam = "crm.lead-assignment-rule-team";
        public const string DuplicateRule = "crm.duplicate-rule";
        public const string DuplicateRuleCondition = "crm.duplicate-rule-condition";
        public const string DuplicateScan = "crm.duplicate-scan";
        public const string BulkDelete = "crm.bulk-delete";
        public const string DuplicateDismissal = "crm.duplicate-dismissal";
        public const string QuickCampaign = "crm.quick-campaign";
        public const string QuickCampaignTarget = "crm.quick-campaign-target";
        public const string Activity = "crm.activity";
        public const string ActivityLink = "crm.activity-link";
        public const string ActivityParticipant = "crm.activity-participant";
        public const string Lead = "crm.lead";
        public const string LeadForm = "crm.lead-form";
        public const string LeadScoreRule = "crm.lead-score-rule";
        public const string ProductCategory = "crm.product-category";
        public const string MeasureUnit = "crm.measure-unit";
        public const string UnitGroup = "crm.unit-group";
        public const string Product = "crm.product";
        public const string TaxRate = "crm.tax-rate";
        public const string PriceList = "crm.price-list";
        public const string SegmentationPolicy = "crm.segmentation-policy";
        public const string PriceListItem = "crm.price-list-item";
        public const string SurchargeRule = "crm.surcharge-rule";
        public const string ProductComponent = "crm.product-component";
        public const string DiscountPolicy = "crm.discount-policy";
        public const string ProductRelationship = "crm.product-relationship";
        public const string ProductFamilyProperty = "crm.product-family-property";
        public const string ProductFamilyPropertyOption = "crm.product-family-property-option";
        public const string ProductFamilyPropertyOverride = "crm.product-family-property-override";
        public const string DiscountList = "crm.discount-list";
        public const string DiscountListRange = "crm.discount-list-range";
        public const string Quote = "crm.quote";
        public const string QuoteLine = "crm.quote-line";
        public const string QuoteApprovalRule = "crm.quote-approval-rule";
        public const string QuoteApprovalDelegation = "crm.quote-approval-delegation";
        public const string SalesTarget = "crm.sales-target";
        public const string ForecastSubmission = "crm.forecast-submission";
        public const string ForecastItem = "crm.forecast-item";
        public const string SalesTargetRevision = "crm.sales-target-revision";
        public const string ForecastAdjustment = "crm.forecast-adjustment";
    }

    /// <summary>Düzenlenebilir seçim listeleri (Y9b).</summary>
    public static class Lists
    {
        public const string OpportunityStage = "crm.opportunity-stage";
        public const string OpportunityType = "crm.opportunity-type";
        public const string OpportunityLossReason = "crm.opportunity-loss-reason";
        public const string CompanyStatus = "crm.company-status";
        public const string CompanySource = "crm.company-source";
        public const string CustomerGroup = "crm.customer-group";
        public const string SalesChannel = "crm.sales-channel";
        public const string CompanySize = "crm.company-size";
        public const string ActivityType = "crm.activity-type";
        public const string LeadSource = "crm.lead-source";
        public const string LeadDisqualificationReason = "crm.lead-disqualification-reason";
    }

    /// <summary>
    /// Aktivite sonucu. Lead'in "ilk temas"ı yalnızca gerçekleşen temaslardan türetilir: tamamlanmış Toplantı; sonucu
    /// <c>Reached</c> olan tamamlanmış Arama; sonucu <c>Reached</c> ya da <c>Sent</c> olan tamamlanmış E-posta. Görev, Not ve
    /// sonucu boş/<c>NoAnswer</c> olan aramalar temas sayılmaz; "arama planlandı" temas değildir.
    /// </summary>
    public static class ActivityOutcomes
    {
        public const string Reached = "Reached";
        public const string NoAnswer = "NoAnswer";
        public const string Sent = "Sent";

        public static IReadOnlyList<string> All { get; } = [Reached, NoAnswer, Sent];
    }

    /// <summary>Fırsat aşamasının kategorileri: kazanılan ve kaybedilen fırsat kapanmıştır (devir, açık fırsat süzgeci).</summary>
    public static class StageCategories
    {
        public const string Open = "open";
        public const string Won = "won";
        public const string Lost = "lost";
    }

    /// <summary>
    /// Kaybetme nedeni kategorileri (ADR-0017). Yalnızca <c>competitor</c> kategorisi "rakibe kaybedildi"dir; vazgeçme ve mevcut
    /// çözümle devam rakibe kayıp sayılmaz. <c>other</c> kategorisinde açıklama zorunludur.
    /// </summary>
    public static class LossCategories
    {
        public const string Competitor = "competitor";
        public const string NoDecision = "no-decision";
        public const string StatusQuo = "status-quo";
        public const string Fit = "fit";
        public const string Other = "other";
    }

    /// <summary>Fırsat–kişi rolleri; adlar Shared'daki <c>OpportunityContactRoles</c> ile aynıdır.</summary>
    public static IReadOnlyList<string> OpportunityContactRoles { get; } =
        ["DecisionMaker", "BudgetOwner", "TechnicalEvaluator", "Purchaser", "EndUser", "Champion", "Other"];

    /// <summary>İlişki rolü anahtarları (ADR-0011); adlar Shared'daki <c>CrmRelationshipRoles</c> ile aynıdır.</summary>
    public static IReadOnlyList<string> RelationshipRoles { get; } = ["Purchasing", "Finance", "Technical", "Management", "Other"];

    /// <summary>Lokasyon türleri (ADR-0012); adlar Shared'daki <c>CrmLocationTypes</c> ile aynıdır.</summary>
    public static IReadOnlyList<string> LocationTypes { get; } = ["HeadOffice", "Branch", "Plant", "Warehouse", "Store", "Delivery", "Billing", "Other"];

    public static IReadOnlyList<string> AddressTypes { get; } = ["Registered", "Billing", "Shipping", "Office", "Other"];

    public static IReadOnlyList<string> ContactPointTypes { get; } = ["Work", "Mobile", "Switchboard", "Billing", "Support", "Personal", "Other"];

    public static IReadOnlyList<string> ContactChannels { get; } = ["Phone", "Email"];

    public static IReadOnlyList<string> RelationTypes { get; } = ["Subsidiary", "Affiliate", "Other"];

    /// <summary>Firma durumunun kategorileri.</summary>
    public static class CompanyStatusCategories
    {
        public const string Prospect = "prospect";
        public const string Customer = "customer";
        public const string Inactive = "inactive";
    }

    public string Key => ModuleKey;

    public string DisplayName => "CRM";

    IReadOnlyList<PermissionDefinition> IModule.Permissions { get; } =
    [
        new(Permissions.CompaniesRead, "Firmaları görüntüler", "Firmalar"),
        new(Permissions.CompaniesWrite, "Firma ekler, düzenler ve siler", "Firmalar"),
        new(Permissions.ContactsRead, "Kişileri görüntüler", "Kişiler"),
        new(Permissions.ContactsWrite, "Kişi ekler, düzenler ve siler", "Kişiler"),
        new(Permissions.CompaniesShare, "Firmayı kişi ya da ekiple paylaşır", "Firmalar"),
        new(Permissions.ContactsShare, "Kişiyi başka kişi ya da ekiple paylaşır", "Kişiler"),
        new(Permissions.LeadsShare, "Müşteri adayını kişi ya da ekiple paylaşır", "Müşteri adayları"),
        new(Permissions.OpportunitiesShare, "Fırsatı kişi ya da ekiple paylaşır", "Fırsatlar"),
        new(Permissions.QuotesRecordShare, "Teklif kaydını kişi ya da ekiple paylaşır (müşteri belgesi paylaşımından ayrıdır)", "Teklifler"),
        new(Permissions.ActivitiesShare, "Aktiviteyi kişi ya da ekiple paylaşır", "Aktiviteler"),
        new(Permissions.CompaniesMerge, "Mükerrer firmaları birleştirir", "Firmalar"),
        new(Permissions.ContactsMerge, "Mükerrer kişileri birleştirir", "Kişiler"),
        new(Permissions.OpportunitiesRead, "Fırsatları görüntüler", "Fırsatlar"),
        new(Permissions.OpportunitiesWrite, "Fırsat ekler, düzenler ve siler", "Fırsatlar"),
        new(Permissions.OpportunitiesChangeStage, "Fırsatın durumunu değiştirir, beklemeye alır ve çıkarır", "Fırsatlar"),
        new(Permissions.OpportunitiesClose, "Fırsatı kazanıldı, kaybedildi ya da iptal olarak kapatır", "Fırsatlar"),
        new(Permissions.OpportunitiesReopen, "Kapanmış fırsatı gerekçeyle yeniden açar", "Fırsatlar"),
        new(Permissions.OpportunitiesExport, "Fırsat listesini dışa aktarır", "Fırsatlar"),
        new(Permissions.OpportunityAmountsRead, "Fırsat tutarını ve olasılığını görür", "Fırsat tutarları"),
        new(Permissions.CompetitorsRead, "Rakipleri görüntüler", "Rakipler"),
        new(Permissions.CompetitorsWrite, "Rakip ekler ve düzenler, pasifleştirir", "Rakipler"),
        new(Permissions.CompetitorsDelete, "Fırsata bağlı olmayan rakibi siler", "Rakipler"),
        new(Permissions.SalesDocumentsRead, "Satış belgelerini görüntüler", "Satış belgeleri"),
        new(Permissions.SalesDocumentsWrite, "Satış belgesi ekler, düzenler, arşivler ve ürün ya da rakibe bağlar", "Satış belgeleri"),
        new(Permissions.SequencesRead, "Satış sıralarını ve bağlı kayıtlarını görüntüler", "Satış sıraları"),
        new(Permissions.SequencesManage, "Satış sırası tanımlar, adımlarını düzenler", "Satış sıraları"),
        new(Permissions.AssignmentRulesRead, "Müşteri adayı atama kurallarını görüntüler", "Atama kuralları"),
        new(Permissions.AssignmentRulesManage, "Müşteri adayı atama kuralı ve havuzunu tanımlar", "Atama kuralları"),
        new(Permissions.DuplicateRulesRead, "Mükerrer algılama kurallarını görüntüler", "Mükerrer kuralları"),
        new(Permissions.DuplicateRulesManage, "Mükerrer algılama kuralı tanımlar, yayınlar ve yayından kaldırır", "Mükerrer kuralları"),
        new(Permissions.DuplicateScansRun, "Toplu mükerrer taraması başlatır, siler ve mükerrer değil olarak işaretler", "Mükerrer taraması"),
        new(Permissions.DuplicateScansRead, "Toplu mükerrer taraması sonuçlarını görüntüler ve dışa aktarır", "Mükerrer taraması"),
        new(Permissions.BulkDeletesRun, "Toplu silme işi tanımlar, çalıştırır ve durdurur", "Toplu silme"),
        new(Permissions.BulkDeletesRead, "Toplu silme işlerini ve çalışma sonuçlarını görüntüler", "Toplu silme"),
        new(Permissions.QuickCampaignsRead, "Hızlı kampanyaları ve sonuçlarını görüntüler", "Hızlı kampanyalar"),
        new(Permissions.QuickCampaignsRun, "Seçili kayıtlar için hızlı kampanya çalıştırır", "Hızlı kampanyalar"),
        new(Permissions.ActivitiesRead, "Aktiviteleri görüntüler", "Aktiviteler"),
        new(Permissions.ActivitiesWrite, "Aktivite ekler, düzenler, tamamlar, iptal eder ve siler", "Aktiviteler"),
        new(Permissions.ActivitiesAssign, "Aktiviteyi başka kullanıcıya atar", "Aktiviteler"),
        new(Permissions.ActivitiesReopen, "Kapanmış aktiviteyi yeniden açar", "Aktiviteler"),
        new(Permissions.ActivitiesManageCalendar, "Ekip takvimini ve başkalarının meşguliyetini görür", "Aktiviteler"),
        new(Permissions.ActivitiesViewPrivate, "Özel aktivitelerin ayrıntısını görür", "Aktiviteler"),
        new(Permissions.EmailBccUse, "Kişisel BCC adresini yönetir, eşleşmeyen e-postalarını görür ve kayıtlara atar", "E-posta eşitleme"),
        new(Permissions.EmailBccManage, "E-posta eşitleme durumunu görüntüler (ayar, kutu, etkin adres sayısı)", "E-posta eşitleme"),
        new(Permissions.LeadsRead, "Müşteri adaylarını görüntüler", "Müşteri adayları"),
        new(Permissions.LeadsCreate, "Müşteri adayı oluşturur", "Müşteri adayları"),
        new(Permissions.LeadsUpdate, "Müşteri adayı alanlarını düzenler", "Müşteri adayları"),
        new(Permissions.LeadsDelete, "Müşteri adayı siler", "Müşteri adayları"),
        new(Permissions.LeadsAssign, "Müşteri adayı atar ve atama bekleyen müşteri adaylarını görür", "Müşteri adayları"),
        new(Permissions.LeadsQualify, "Müşteri adayını nitelendirir ve daha sonra takibe alır", "Müşteri adayları"),
        new(Permissions.LeadsDisqualify, "Müşteri adayını eler ve elenen müşteri adayını yeniden açar", "Müşteri adayları"),
        new(Permissions.LeadsConvert, "Nitelikli müşteri adayını fırsata dönüştürür", "Müşteri adayları"),
        new(Permissions.LeadsExport, "Müşteri adayı listesini dışa aktarır", "Müşteri adayları"),
        new(Permissions.LeadFormsManage, "Müşteri adayı toplama formlarını ve entegrasyon sırlarını yönetir", "Müşteri adayı formları"),
        new(Permissions.LeadScoringManage, "Müşteri adayı puan kurallarını tanımlar ve değiştirir", "Müşteri adayı puanı"),
        new(Permissions.ProductsRead, "Ürün, hizmet, ürün ailesi ve birimleri görüntüler", "Ürün kataloğu"),
        new(Permissions.ProductsWrite, "Ürün, hizmet, ürün ailesi ve birim ekler, düzenler", "Ürün kataloğu"),
        new(Permissions.ProductCostsRead, "Ürün maliyetini görür ve düzenler", "Ürün maliyeti"),
        new(Permissions.PricesRead, "Fiyat listelerini, vergi oranlarını, kurları ve indirim politikalarını görüntüler; fiyat hesaplar", "Fiyatlandırma"),
        new(Permissions.PricesWrite, "Fiyat listesi, vergi oranı, kur ve indirim politikası ekler, düzenler, yayımlar", "Fiyatlandırma"),
        new(Permissions.QuotesRead, "Teklifleri görüntüler", "Teklifler"),
        new(Permissions.QuotesWrite, "Teklif ve kalem ekler, düzenler, revizyon açar, çoğaltır, onaya gönderir", "Teklifler"),
        new(Permissions.QuotesDiscount, "Tekliflerde satır ve genel indirim uygular", "Teklifler"),
        new(Permissions.QuotesManualPrice, "Tekliflerde elle birim fiyat girer ve serbest kalem ekler", "Teklifler"),
        new(Permissions.QuotesApprove, "İç onay bekleyen teklifi onaylar, reddeder ya da değişiklik ister", "Teklifler"),
        new(Permissions.QuotesPresent, "Onaylı teklifi müşteriye sunar", "Teklifler"),
        new(Permissions.QuotesRecordDecision, "Müşterinin kabul ya da ret kararını kaydeder", "Teklifler"),
        new(Permissions.QuotesCancel, "Teklifi gerekçeyle iptal eder", "Teklifler"),
        new(Permissions.QuotesShare, "Sunulmuş teklif için müşteri belgesi (PDF) ve paylaşım bağlantısı üretir, bağlantıyı iptal eder", "Teklifler"),
        new(Permissions.QuoteRulesManage, "Teklif iç onay kurallarını (indirim/tutar eşiği, onaylayan) tanımlar ve değiştirir", "Teklifler"),
        new(Permissions.QuotesExport, "Teklif listesini CSV olarak dışa aktarır (maliyet ve iç not hariç)", "Teklifler"),
        new(Permissions.QuoteCostsRead, "Teklif kalemlerinin maliyetini görür ve düzenler", "Teklif maliyeti"),
        new(Permissions.SalesReportsRead, "Satış genel görünümünü ve satış raporlarını görüntüler (yalnızca yetkili olduğu fırsatlar toplanır)", "Satış raporları"),
        new(Permissions.SalesTargetsRead, "Satış hedeflerini görüntüler", "Satış hedefleri"),
        new(Permissions.SalesTargetsManage, "Satış hedefi ekler, değiştirir (sürümlü) ve siler", "Satış hedefleri"),
        new(Permissions.ForecastsRead, "Satış tahminlerini ve geçmiş sürümlerini görüntüler", "Satış tahmini"),
        new(Permissions.ForecastsWrite, "Tahmin taslağı açar, yeniler, kategori/tutar/olasılık düzeltmesi yapar", "Satış tahmini"),
        new(Permissions.ForecastsSubmit, "Tahmini sunar ve taslağa geri çeker", "Satış tahmini"),
        new(Permissions.ForecastsLock, "Sunulan tahmini kilitler", "Satış tahmini"),
        new(Permissions.ForecastsReopen, "Kilitli tahmini gerekçeyle yeniden açar (yeni sürüm üretir)", "Satış tahmini"),
    ];

    /// <summary>Dış yapay zekâ asistanına okunabilir CRM kayıt türleri (ADR-0047 Ek A).</summary>
    IReadOnlyList<AiReadableRecord> IModule.AiReadableRecords { get; } =
    [
        new(Entities.Company, "Firma: müşteri, tedarikçi ya da iş ortağı kuruluş"),
        new(Entities.Contact, "Kişi: firmalarla ilişkili irtibat kişisi"),
        new(Entities.Lead, "Müşteri adayı: henüz fırsata dönüşmemiş potansiyel müşteri"),
        new(Entities.Opportunity, "Fırsat: durumu ve tutarı olan satış fırsatı"),
        new(Entities.Activity, "Aktivite: görev, görüşme, toplantı gibi yapılacak ya da yapılmış iş"),
        new(Entities.Quote, "Teklif: müşteriye sunulan fiyat teklifi ve durumu"),
        new(Entities.Product, "Ürün: satışı yapılan ürün ya da hizmet"),
        new(Entities.Competitor, "Rakip: satışta karşılaşılan rakip firma"),
    ];

    /// <summary>Devre dışı bırakılan kişinin firmaları, açık fırsatları ve açık aktiviteleri devredilir.</summary>
    IReadOnlyList<OwnedRecordType> IModule.OwnedRecords { get; } =
    [
        new(Entities.Company, "firma") { Path = "crm/firmalar/{id}" },
        // Yürüyen (açık ve beklemedeki) fırsatlar devredilir; kazanılan/kaybedilen/iptal edilen geçmiş olarak eski sorumlusunda kalır.
        new(Entities.Opportunity, "açık fırsat", new Dictionary<string, string> { ["live"] = "true" }) { Path = "crm/firsatlar/{id}" },
        new(Entities.Activity, "açık aktivite", new Dictionary<string, string> { ["open"] = "true" }) { Path = "crm/aktiviteler" },
        new(Entities.Lead, "açık müşteri adayı", new Dictionary<string, string> { ["open"] = "true" }) { Path = "crm/leadler/{id}" },
    ];

    IReadOnlyList<RoleTemplate> IModule.RoleTemplates { get; } =
    [
        new(
            "crm.sales-rep",
            "Satış temsilcisi",
            "Firmaları, kişileri, fırsatları ve aktiviteleri görüntüler ve düzenler.",
            [
                Permissions.CompaniesRead, Permissions.CompaniesWrite,
                Permissions.ContactsRead, Permissions.ContactsWrite,
                Permissions.OpportunitiesRead, Permissions.OpportunitiesWrite, Permissions.OpportunityAmountsRead,
                Permissions.CompetitorsRead, Permissions.CompetitorsWrite,
                Permissions.SalesDocumentsRead, Permissions.SalesDocumentsWrite,
                Permissions.SequencesRead, Permissions.QuickCampaignsRead, Permissions.QuickCampaignsRun,
                Permissions.ProductsRead, Permissions.PricesRead, Permissions.QuotesRead, Permissions.QuotesWrite,
                Permissions.OpportunitiesChangeStage, Permissions.OpportunitiesClose,
                Permissions.ActivitiesRead, Permissions.ActivitiesWrite, Permissions.ActivitiesReopen,
                Permissions.LeadsRead, Permissions.LeadsCreate, Permissions.LeadsUpdate,
                Permissions.LeadsQualify, Permissions.LeadsDisqualify, Permissions.LeadsConvert,
                Permissions.EmailBccUse,
            ])
        {
            // Y8: temsilci yalnızca sorumlusu olduğu kayıtları görür; ekip lideri için kapsam rolde genişletilir.
            Scope = RecordScope.Own,
        },
        // Satış tahmini ve hedefleri (ADR-0035): tüm kayıtları görür; tahminin her adımı ayrı izindir, mevcut rollere eklenmez.
        new(
            "crm.sales-manager",
            "Satış yöneticisi",
            "Tüm fırsatları, satış raporlarını, hedefleri ve sürümlü satış tahminini yönetir.",
            [
                Permissions.CompaniesRead, Permissions.ContactsRead,
                Permissions.OpportunitiesRead, Permissions.OpportunityAmountsRead, Permissions.QuotesRead,
                Permissions.CompetitorsRead, Permissions.CompetitorsWrite, Permissions.CompetitorsDelete,
                Permissions.SalesDocumentsRead, Permissions.SalesDocumentsWrite,
                Permissions.SequencesRead, Permissions.SequencesManage,
                Permissions.AssignmentRulesRead, Permissions.AssignmentRulesManage,
                Permissions.QuickCampaignsRead, Permissions.QuickCampaignsRun,
                // Aktivite yazma: hızlı kampanya çalıştırmak ve takvimden gelen olayı aktiviteye çevirmek bu izni de ister.
                // Atama: yönetici ekibindeki kişiye aktivite açar ve hızlı kampanyayı belirli bir kullanıcıya atar.
                Permissions.ActivitiesRead, Permissions.ActivitiesWrite, Permissions.ActivitiesAssign, Permissions.ActivitiesManageCalendar,
                Permissions.EmailBccUse,
                Permissions.SalesReportsRead, Permissions.SalesTargetsRead, Permissions.SalesTargetsManage,
                Permissions.ForecastsRead, Permissions.ForecastsWrite, Permissions.ForecastsSubmit, Permissions.ForecastsLock, Permissions.ForecastsReopen,
            ])
        {
            Scope = RecordScope.All,
        },
        // Lead dağıtımı: atama bekleyen havuzu görür, Lead açar ve atar; nitelendirme/dönüşüm satış tarafındadır.
        new(
            "crm.lead-coordinator",
            "Müşteri adayı koordinatörü",
            "Müşteri adaylarını toplar, atama bekleyenleri sorumlulara dağıtır ve raporlar.",
            [
                Permissions.LeadsRead, Permissions.LeadsCreate, Permissions.LeadsUpdate, Permissions.LeadsAssign, Permissions.LeadsExport,
                Permissions.ActivitiesRead, Permissions.ActivitiesWrite, Permissions.ActivitiesAssign, Permissions.ActivitiesReopen,
                Permissions.ActivitiesManageCalendar, Permissions.QuickCampaignsRead, Permissions.QuickCampaignsRun,
            ])
        {
            Scope = RecordScope.All,
        },
    ];

    /// <summary>Onaya bağlanabilen işlemlerin kalıcı anahtarları (ADR-0027 Ç6a.3); firma süreç tanımında bunlara bağlar.</summary>
    public static class ApprovalCommands
    {
        public const string Win = "win";

        /// <summary>Teklifin müşteriye sunulması (ADR-0061): firma teklif sunumunu genel onay sürecine bağlayabilir.</summary>
        public const string Present = "present";
    }

    /// <summary>
    /// CRM'in yayınladığı iş olayları (ADR-0039). Tür adı sürüm taşımaz; sürüm beyandadır. Açık iş komutları yayınlar:
    /// kazan/kaybet (<c>IOpportunityWorkflow</c>), müşteri adayı dönüşümü (<c>ILeadConversion</c>), teklif kabulü (iç kayıt ve müşteri sayfası).
    /// </summary>
    public static class Events
    {
        public const string OpportunityWon = "crm.opportunity.won";
        public const string OpportunityLost = "crm.opportunity.lost";
        public const string LeadConverted = "crm.lead.converted";
        public const string QuoteAccepted = "crm.quote.accepted";

        /// <summary>
        /// Teklifin genel toplamı ya da indirim yüzdesi değişti (ADR-0061 dilim 2): kalem eklendi, değişti, silindi ya da başlıktaki belge
        /// indirimi değişti. Kalem değişikliği teklif kaydının olayına girmediği için kural altyapısı bu olayla "indirim % &gt; X ise onaya gönder"
        /// kuralını tetikler. Yayıncı <c>QuoteLineApprovalSubscriber</c>'dır; payload teklifin güncel değerleridir.
        /// </summary>
        public const string QuoteTotalsChanged = "crm.quote.totals-changed";

        /// <summary>Payload alanları kaydın alan adlarıdır; <c>wonAmount</c> fırsatın hassas alanıdır, tutar iznini bildirmeyen aboneye gitmez.</summary>
        public static IReadOnlyList<string> OpportunityWonFields { get; } = ["companyId", "ownerId", "stage", "actualCloseDate", "wonAmount", "wonCurrency"];

        public static IReadOnlyList<string> OpportunityLostFields { get; } =
            ["companyId", "ownerId", "stage", "actualCloseDate", "lossReason", "winningCompetitorId", "recontactDate"];

        /// <summary><c>companyCreated</c> / <c>contactCreated</c> dönüşümün türettiği alanlardır (kayıtta karşılığı yok).</summary>
        public static IReadOnlyList<string> LeadConvertedFields { get; } =
            ["ownerId", "convertedCompanyId", "convertedContactId", "convertedOpportunityId", "companyCreated", "contactCreated"];

        /// <summary>
        /// Teklif kabulü: teklifin kayıt alanları ve türetilmiş <c>acceptanceMethod</c> ("Manual": kullanıcı kaydetti, "Portal": müşteri sayfadan kabul etti).
        /// Teklif başlığında hassas alan yoktur; maliyet kalemdedir ve olaya girmez.
        /// </summary>
        public static IReadOnlyList<string> QuoteAcceptedFields { get; } =
            ["companyId", "contactId", "opportunityId", "quoteNumber", "revisionNo", "currency", "netTotal", "grossTotal", "decidedAt", "acceptanceMethod"];

        public static IReadOnlyList<string> QuoteTotalsChangedFields { get; } =
            ["ownerId", "status", "currency", "listTotal", "discountTotal", "grossTotal", "discountPercent"];
    }

    /// <summary>İş olayı beyanları (ADR-0039); alanlar <see cref="Events"/> altındadır ve yayıncılar aynı listeyi kullanır.</summary>
    IReadOnlyList<BusinessEventDefinition> IModule.BusinessEvents { get; } =
    [
        new(Events.OpportunityWon, 1, Entities.Opportunity, "Fırsat kazanıldı", Events.OpportunityWonFields),
        new(Events.OpportunityLost, 1, Entities.Opportunity, "Fırsat kaybedildi", Events.OpportunityLostFields),
        new(Events.LeadConverted, 1, Entities.Lead, "Müşteri adayı dönüştürüldü", Events.LeadConvertedFields),
        new(Events.QuoteAccepted, 1, Entities.Quote, "Teklif kabul edildi", Events.QuoteAcceptedFields),
        new(Events.QuoteTotalsChanged, 1, Entities.Quote, "Teklif toplamı değişti", Events.QuoteTotalsChangedFields),
    ];

    // Fırsat onaya gönderilebilir (ADR-0027 Dilim 4c): tutar ve para birimi kayıttan okunur, değişirse bekleyen talep ve verilmiş onay geçersizleşir.
    // Firma kazanıldı olarak kapatmayı bir onay sürecine bağlayabilir (Ç6a.3); iş akışı kapatmadan önce onay kapısına sorar.
    IReadOnlyList<Core.Contracts.Approvals.ApprovalTargetDefinition> IModule.ApprovalTargets { get; } =
    [
        new(Entities.Opportunity, "Fırsat", "title", "crm/firsatlar/{id}")
        {
            AmountField = "amount",
            CurrencyField = "currency",
            Commands = [new(ApprovalCommands.Win, "Kazanıldı olarak kapatma")],
        },

        // Teklif genel onaya gönderilebilir (ADR-0061 dilim 1): tutar genel toplamdır; kalem ya da indirim değişip genel toplam değişirse verilen onay
        // geçersizleşir. Firma müşteriye sunmayı bir sürece bağlayabilir; CRM'in kendi teklif onay kuralları (ADR-0019) ayrıca geçerli kalır.
        new(Entities.Quote, "Teklif", "title", "crm/teklifler/{id}")
        {
            AmountField = "grossTotal",
            CurrencyField = "currency",
            Commands = [new(ApprovalCommands.Present, "Müşteriye sunma")],
        },
    ];

    /// <summary>
    /// Hassas alanlar (Y8b): tutar ve olasılık. Para birimi tek başına bir şey söylemediği için hassas değildir (ekran onu
    /// her zaman gönderir).
    /// </summary>
    IReadOnlyList<SensitiveFields> IModule.SensitiveFields { get; } =
    [
        new(Entities.Opportunity, Permissions.OpportunityAmountsRead, ["amount", "probability", "customerBudget", "wonAmount"]),
        // Tahmin sürümünün kilit anındaki gerçekleşen tutarı fırsat tutarlarından türer; tutar izni olmayan göremez (rapor veri kümesi dahil).
        new(Entities.ForecastSubmission, Permissions.OpportunityAmountsRead, ["realizedAtLock"]),
        // Tahmin satırındaki tutar, olasılık ve kur fırsat tutarından türer; tutar izni olmayan göremez.
        new(Entities.ForecastItem, Permissions.OpportunityAmountsRead, ["sourceAmount", "probability", "rateUsed", "baseAmount", "adjustmentAmount", "probabilityOverride"]),
        // Düzeltme geçmişindeki eski/yeni değer tutar, olasılık ya da kategori olabilir; tutar izni olmayan hiçbirini görmez.
        new(Entities.ForecastAdjustment, Permissions.OpportunityAmountsRead, ["fromValue", "toValue"]),
        new(Entities.Product, Permissions.ProductCostsRead, ["cost", "costCurrency", "standardCost"]),
        // Maliyet tabanlı fiyat yüzdesi maliyetten türetilir; maliyet izni olmayan görmez (yöntem adı görünür).
        new(Entities.PriceListItem, Permissions.ProductCostsRead, ["costPercent"]),
        new(Entities.QuoteLine, Permissions.QuoteCostsRead, ["unitCost"]),
        // Fırsat ürün satırındaki fiyat, indirim ve satır tutarı fırsat tutarından türer; tutar izni olmayan göremez ve gönderemez.
        new(Entities.OpportunityLine, Permissions.OpportunityAmountsRead,
        [
            "unitPrice", "discountKind", "discountValue", "lineTotal",
            "volumeDiscountListId", "volumeDiscountListName", "volumeDiscountPercent", "volumeDiscountUnitAmount", "volumeDiscount",
        ]),
    ];

    /// <summary>Kural altyapısı yetenekleri (ADR-0027, Dilim 3): müşteri adayı ve fırsat olayları, alanlar, aktivite ilişkisi, tarama kaynağı, takip aktivitesi aksiyonu.</summary>
    AutomationCapabilities IModule.Automation => Automation.CrmAutomation.Capabilities;

    /// <summary>Özel alanlar (Y9a): firma dört kayıt türüne de kendi alanlarını ekleyebilir.</summary>
    IReadOnlyList<CustomizableEntity> IModule.CustomizableEntities { get; } =
    [
        new(Entities.Company, "Firma"),
        new(Entities.Contact, "Kişi"),
        new(Entities.Opportunity, "Fırsat"),
        new(Entities.Activity, "Aktivite"),
        new(Entities.Lead, "Müşteri adayı"),
        new(Entities.Quote, "Teklif"),
        new(Entities.QuoteLine, "Teklif satırı"),
    ];

    /// <summary>Lookup alanları (ADR-0016); tanımlar <see cref="CrmLookupDefinitions"/>'tadır.</summary>
    IReadOnlyList<LookupDefinition> IModule.Lookups => CrmLookupDefinitions.All;

    /// <summary>Ortak rapor merkezine katkı (ADR-0035, dilim 3): fırsat ve lead veri kümeleri, satış rapor ekranlarına bağlantılar.</summary>
    ModuleReporting IModule.Reports => CrmReportDatasets.Reporting;

    /// <summary>Form düzenleri (ADR-0021); varsayılan yerleşimler <see cref="CrmForms"/>'tadır, firma üzerine kendi düzenini kurar.</summary>
    IReadOnlyList<FormDefinition> IModule.Forms => CrmForms.All;

    /// <summary>İçe aktarılabilir kayıt türleri (ADR-0033); sütunlar <see cref="CrmImports"/>'tadır.</summary>
    IReadOnlyList<ImportDefinition> IModule.Imports => CrmImports.All;

    /// <summary>
    /// Seçim listeleri (Y9b). Hazır değerlerin anahtarları eski enum adlarıdır; kayıtlarda ve API'de bunlar durur.
    /// Firma adlarını, sırasını ve etkinliğini değiştirir; yeni değer eklerken kategorisini seçer.
    /// </summary>
    IReadOnlyList<ChoiceListDefinition> IModule.ChoiceLists { get; } =
    [
        new(
            Lists.OpportunityStage,
            "Fırsat durumları",
            Entities.Opportunity,
            "stage",
            Required: true,
            [new(StageCategories.Open, "Açık"), new(StageCategories.Won, "Kazanıldı"), new(StageCategories.Lost, "Kaybedildi")],
            [
                new("Lead", "Aday", StageCategories.Open),
                new("Qualified", "Nitelikli", StageCategories.Open),
                new("Proposal", "Teklif", StageCategories.Open),
                new("Negotiation", "Pazarlık", StageCategories.Open),
                new("Won", "Kazanıldı", StageCategories.Won),
                new("Lost", "Kaybedildi", StageCategories.Lost),
            ]),
        new(
            Lists.OpportunityType,
            "Fırsat türü",
            Entities.Opportunity,
            "type",
            Required: false,
            [],
            [new("NewCustomer", "Yeni müşteri"), new("Upsell", "Mevcut müşteriye ek satış"), new("Renewal", "Yenileme"), new("Other", "Diğer")]),
        new(
            Lists.OpportunityLossReason,
            "Fırsat kaybetme nedeni",
            Entities.Opportunity,
            "lossReason",
            Required: false,
            // Kategori kaybın niteliğini belirler: yalnızca "competitor" rakibe kayıptır; "other" açıklama ister.
            [
                new(LossCategories.Competitor, "Rakibe kaybedildi"), new(LossCategories.NoDecision, "Satın almaktan vazgeçti"),
                new(LossCategories.StatusQuo, "Mevcut çözümle devam etti"), new(LossCategories.Fit, "Fiyat / bütçe / ürün uyumu"),
                new(LossCategories.Other, "Diğer"),
            ],
            [
                new("Competitor", "Rakibi seçti", LossCategories.Competitor),
                new("NoDecision", "Satın almaktan vazgeçti", LossCategories.NoDecision),
                new("StatusQuo", "Mevcut çözümle devam etti", LossCategories.StatusQuo),
                new("Price", "Fiyat", LossCategories.Fit), new("Budget", "Bütçe", LossCategories.Fit),
                new("ProductFit", "Ürün uyumu", LossCategories.Fit), new("Timing", "Zamanlama", LossCategories.Fit),
                new("Other", "Diğer", LossCategories.Other),
            ]),
        new(
            Lists.CompanyStatus,
            "Firma durumu",
            Entities.Company,
            "status",
            Required: true,
            [
                new(CompanyStatusCategories.Prospect, "Potansiyel"),
                new(CompanyStatusCategories.Customer, "Müşteri"),
                new(CompanyStatusCategories.Inactive, "Pasif"),
            ],
            [
                new("Prospect", "Potansiyel", CompanyStatusCategories.Prospect),
                new("Customer", "Müşteri", CompanyStatusCategories.Customer),
                new("Inactive", "Pasif", CompanyStatusCategories.Inactive),
            ]),
        new(
            Lists.CompanySource,
            "Firma kaynağı",
            Entities.Company,
            "source",
            Required: false,
            [],
            [
                new("Referral", "Tavsiye"), new("Website", "Web sitesi"), new("Event", "Etkinlik / fuar"),
                new("Advertising", "Reklam"), new("ColdCall", "Soğuk arama"), new("Other", "Diğer"),
            ]),
        new(
            Lists.CustomerGroup,
            "Müşteri grubu",
            Entities.Company,
            "customerGroup",
            Required: false,
            [],
            [new("Bayi", "Bayi"), new("Distributor", "Distribütör"), new("SonKullanici", "Son kullanıcı"), new("Kurumsal", "Kurumsal")]),
        new(
            Lists.SalesChannel,
            "Satış kanalı",
            Entities.Company,
            "salesChannel",
            Required: false,
            [],
            [new("Dogrudan", "Doğrudan"), new("BayiKanali", "Bayi kanalı"), new("ETicaret", "E-ticaret"), new("Ihracat", "İhracat")]),
        new(
            Lists.CompanySize,
            "Büyüklük",
            Entities.Company,
            "sizeBand",
            Required: false,
            [],
            [new("Mikro", "Mikro (1–9 çalışan)"), new("Kucuk", "Küçük (10–49)"), new("Orta", "Orta (50–249)"), new("Buyuk", "Büyük (250+)")]),
        new(
            Lists.ActivityType,
            "Aktivite tipi",
            Entities.Activity,
            "type",
            Required: true,
            // Kategori = aktivite ailesi (durum makinesi, ADR-0015). Kategorisiz değer görev gibi davranır; firma yeni tür eklerken aile seçer.
            [
                new(ActivityFamily.Task, "Görev"), new(ActivityFamily.Call, "Arama"), new(ActivityFamily.Meeting, "Toplantı"),
                new(ActivityFamily.Visit, "Müşteri / saha ziyareti"), new(ActivityFamily.Email, "E-posta"),
            ],
            [
                new("Call", "Arama", ActivityFamily.Call), new("Meeting", "Toplantı", ActivityFamily.Meeting),
                new("Email", "E-posta", ActivityFamily.Email), new("Task", "Görev", ActivityFamily.Task), new("Note", "Not", ActivityFamily.Task),
                new("Visit", "Ziyaret", ActivityFamily.Visit), new("FollowUp", "Takip", ActivityFamily.Task),
            ])
        {
            Default = "Task",
        },
        new(
            Lists.LeadSource,
            "Müşteri adayı kaynağı",
            Entities.Lead,
            "source",
            Required: false,
            [],
            [
                new("Manual", "Elle giriş"), new("WebForm", "Web formu"), new("Referral", "Tavsiye"), new("Event", "Etkinlik / fuar"),
                new("Advertising", "Reklam"), new("Phone", "Telefon"), new("Email", "E-posta"), new("Other", "Diğer"),
            ]),
        new(
            Lists.LeadDisqualificationReason,
            "Müşteri adayı eleme nedeni",
            Entities.Lead,
            "disqualificationReason",
            Required: false,
            [],
            [
                new("NoBudget", "Bütçe yok"), new("NoNeed", "İhtiyaç yok"), new("NoResponse", "Ulaşılamadı"), new("Competitor", "Rakibi seçti"),
                new("NotATarget", "Hedef müşteri değil"), new("Duplicate", "Mükerrer"), new("Spam", "Spam / geçersiz"), new("Other", "Diğer"),
            ]),
    ];

    /// <summary>Bölüm anahtarları (ADR-0062): firma yöneticisi bunları CRM Ayarları > "Kullanılan bölümler"den kapatır.</summary>
    public static class Features
    {
        public const string Leads = "crm.leads";
        public const string Opportunities = "crm.opportunities";
        public const string Quotes = "crm.quotes";
    }

    /// <summary>
    /// Kapatılabilir bölümler (ADR-0062 dilim 1): müşteri adayları, fırsatlar, teklifler. Firma, kişi, aktivite, ürün ve fiyat çekirdektir.
    /// Teklif fırsata yumuşak bağlıdır (fırsatsız çalışır), bu yüzden sert bağımlılık beyan edilmez. Satış sözleşmeleri ayrı modüldür (<c>contracts</c>).
    /// </summary>
    IReadOnlyList<ModuleFeature> IModule.OptionalFeatures { get; } =
    [
        new(
            Features.Leads,
            "Müşteri adayları",
            [Entities.Lead, Entities.LeadForm, Entities.LeadScoreRule],
            [
                Permissions.LeadsRead, Permissions.LeadsCreate, Permissions.LeadsUpdate, Permissions.LeadsDelete, Permissions.LeadsAssign,
                Permissions.LeadsQualify, Permissions.LeadsDisqualify, Permissions.LeadsConvert, Permissions.LeadsExport,
                Permissions.LeadFormsManage, Permissions.LeadScoringManage, Permissions.LeadsShare,
            ],
            [])
        {
            Description = "Müşteri adayı, web formu ve puanlama kuralı. Kapalıyken adaylar gizlenir; kayıtlar silinmez.",
        },
        new(
            Features.Opportunities,
            "Fırsatlar",
            [
                Entities.Opportunity, Entities.OpportunityContact, Entities.OpportunityCompetitor, Entities.OpportunityLine, Entities.Competitor, Entities.SalesTarget, Entities.SalesTargetRevision,
                Entities.ForecastSubmission, Entities.ForecastItem, Entities.ForecastAdjustment,
            ],
            [
                Permissions.OpportunitiesRead, Permissions.OpportunitiesWrite, Permissions.OpportunitiesChangeStage, Permissions.OpportunitiesClose,
                Permissions.CompetitorsRead, Permissions.CompetitorsWrite, Permissions.CompetitorsDelete,
                Permissions.OpportunitiesReopen, Permissions.OpportunitiesExport, Permissions.OpportunityAmountsRead, Permissions.SalesReportsRead,
                Permissions.SalesTargetsRead, Permissions.SalesTargetsManage, Permissions.ForecastsRead, Permissions.ForecastsWrite,
                Permissions.ForecastsSubmit, Permissions.ForecastsLock, Permissions.ForecastsReopen, Permissions.OpportunitiesShare,
            ],
            [])
        {
            Description = "Fırsat, fırsat kişisi ve rakibi, rakip kaydı, satış hedefi ve tahmin. Kapalıyken müşteri adayı dönüşümü fırsat oluşturmaz.",
        },
        new(
            Features.Quotes,
            "Teklifler",
            [Entities.Quote, Entities.QuoteLine, Entities.QuoteApprovalRule, Entities.QuoteApprovalDelegation],
            [
                Permissions.QuotesRead, Permissions.QuotesWrite, Permissions.QuotesDiscount, Permissions.QuotesManualPrice, Permissions.QuotesApprove,
                Permissions.QuotesPresent, Permissions.QuotesRecordDecision, Permissions.QuotesCancel, Permissions.QuotesShare,
                Permissions.QuoteRulesManage, Permissions.QuotesExport, Permissions.QuoteCostsRead, Permissions.QuotesRecordShare,
            ],
            [])
        {
            Description = "Teklif, kalem, onay kuralı ve vekâlet. Fırsatlar kapalıyken teklifteki fırsat alanı gizlenir.",
        },
    ];

    /// <summary>İlk temas hedefi: Lead'in ilk temasının beklenen en uzun süresi. Çalışma saati takvimi olmadığı için TAKVİM saati cinsindendir.</summary>
    IReadOnlyList<SettingDefinition> IModule.Settings { get; } =
    [
        // Bölüm tercihi (ADR-0062): kapalı bölüm anahtarları virgülle. Ayar "Kullanılan bölümler" ekranından yazılır; doğrulama
        // (bilinmeyen anahtar, bağımlılık) FeatureDependencyRules'tadır. Boş ya da bozuk değer hiçbir bölümü kapatmaz.
        new(SettingKeys.FeaturesDisabled, "Kapalı CRM bölümleri", "CRM Bölümler", SettingType.Text)
        {
            Description = "Firmada kullanılmayan CRM bölümleri (virgülle ayrılmış anahtarlar). Kapalı bölümün verisi silinmez, yalnızca gizlenir.",
            MaxLength = 200,
        },
        new(SettingKeys.CalendarFeedEnabled, "Takvim aboneliği", "CRM Aktivite", SettingType.Choice, "true")
        {
            Description = "Evet seçilirse kullanıcılar aktivitelerini harici takvim uygulamalarına abone olarak ekleyebilir. Hayır seçilirse yeni bağlantı üretilemez ve mevcut bağlantılar çalışmaz (bağlantılar silinmez, ayar açılınca yeniden çalışır).",
            Options = [new SettingOption("true", "Evet"), new SettingOption("false", "Hayır")],
        },
        new(SettingKeys.CalendarSyncEnabled, "Takvim eşitleme", "CRM Aktivite", SettingType.Choice, "false")
        {
            Description = "Evet seçilirse kullanıcılar kişisel takvim hesabını (Google ya da Outlook) Modulix'e bağlayabilir; sorumlusu oldukları aktiviteler bu takvime yazılır, yani veri Google'a ya da Microsoft'a gider. Varsayılan hayırdır; kapalıyken yeni bağlantı kurulamaz ve takvime yazılmaz, mevcut bağlantılar kesilebilir.",
            Options = [new SettingOption("true", "Evet"), new SettingOption("false", "Hayır")],
        },
        new(SettingKeys.CalendarSyncInboundEnabled, "Takvimden CRM'e güncelleme", "CRM Aktivite", SettingType.Choice, "false")
        {
            Description = "Evet seçilirse kullanıcının takvimde değiştirdiği, Modulix'in yazdığı etkinliklerin zamanı, başlığı ve konumu aktiviteye de yazılır (kullanıcının yetkisiyle). Varsayılan hayırdır ve yalnızca takvim eşitleme açıkken çalışır.",
            Options = [new SettingOption("true", "Evet"), new SettingOption("false", "Hayır")],
        },
        new(SettingKeys.CalendarSyncInboundCreateEnabled, "Modulix takviminden aktivite oluşturma", "CRM Aktivite", SettingType.Choice, "false")
        {
            Description = "Evet seçilirse bağlı hesapta ayrı bir Modulix takvimi açılır; kullanıcının bu takvimde oluşturduğu yeni etkinlikler aktivite olarak kaydedilir (kullanıcının yetkisiyle). Özel ve yinelenen etkinlikler alınmaz. Varsayılan hayırdır ve yalnızca takvim eşitleme ile takvimden güncelleme açıkken çalışır.",
            Options = [new SettingOption("true", "Evet"), new SettingOption("false", "Hayır")],
        },
        new(SettingKeys.EmailBccEnabled, "BCC ile e-posta kaydı", "CRM E-posta", SettingType.Choice, "false")
        {
            Description = "Evet seçilirse kullanıcılar kişisel BCC adresine gönderdikleri e-postaların eşleşen firma ve kişi çizelgesine düşmesini sağlayabilir. Varsayılan hayırdır; kapalıyken adresler ileti kabul etmez.",
            Options = [new SettingOption("true", "Evet"), new SettingOption("false", "Hayır")],
        },
        new(SettingKeys.EmailBccMailbox, "BCC e-posta kutusu", "CRM E-posta", SettingType.Text)
        {
            Description = "BCC adreslerinin üretildiği, e-posta eşitleme hedefine bağlı gelen posta kutusunun adresi (ör. eposta@firma.com). Adresler eposta+jeton@firma.com biçiminde üretilir; boşsa adres üretilemez.",
            MaxLength = 200,
        },
        new(SettingKeys.LeadFirstContactTargetHours, "İlk temas hedefi (takvim saati)", "CRM Müşteri adayı", SettingType.Text, "24")
        {
            Description = "Müşteri adayının ilk temasının hedeflenen en uzun süresi, takvim saati olarak (iş saati değildir). Boş bırakılırsa hedef uygulanmaz.",
            Pattern = @"^[1-9][0-9]{0,3}$",
            PatternMessage = "1-9999 arası tam sayı girin.",
            MaxLength = 4,
        },
        new(SettingKeys.DuplicateDetectionOnSave, "Kayıt sırasında mükerrer önerisi", "CRM Mükerrer algılama", SettingType.Choice, "true")
        {
            Description = "Evet seçilirse firma, kişi ve müşteri adayı kaydedilirken olası mükerrer kayıtlar önerilir. Hayır seçilirse öneri boş döner; kayıt hiçbir zaman engellenmez.",
            Options = [new SettingOption("true", "Evet"), new SettingOption("false", "Hayır")],
        },
        new(SettingKeys.DuplicateDetectionOnLeadConvert, "Müşteri adayı dönüştürülürken mükerrer önerisi", "CRM Mükerrer algılama", SettingType.Choice, "true")
        {
            Description = "Evet seçilirse müşteri adayı dönüştürülürken olası mükerrer kayıtlar önerilir. Hayır seçilirse öneri boş döner; dönüştürme hiçbir zaman engellenmez.",
            Options = [new SettingOption("true", "Evet"), new SettingOption("false", "Hayır")],
        },
        new(SettingKeys.DuplicateDetectionOnImport, "İçe aktarırken mükerrer uyarısı (yayınlı kurallar)", "CRM Mükerrer algılama", SettingType.Choice, "true")
        {
            Description = "Evet seçilirse içe aktarmada, türde yayınlı mükerrer kuralı varsa satırlar bu kurallara göre denetlenir ve uyarı verilir; satır yine alınır. Yayınlı kural yoksa ya da Hayır seçilirse eski sabit denetim uygulanır.",
            Options = [new SettingOption("true", "Evet"), new SettingOption("false", "Hayır")],
        },
        // Fırsat politikası (ADR-0017). Modül ayarları yönetim ekranından düzenlenir; geçersiz biçim kaydedilmez.
        new(SettingKeys.OpportunityStageRequirements, "Fırsat durum koşulları", "CRM Fırsat", SettingType.Text,
            "Proposal=amount|expectedCloseDate;Negotiation=amount|expectedCloseDate|contactId")
        {
            Section = "Durum kuralları",
            Description = "Bir duruma geçerken dolu olması gereken alanlar. Biçim: Durum=alan|alan;Durum=alan (ör. Proposal=amount|expectedCloseDate). Boş bırakılırsa koşul uygulanmaz.",
            Pattern = @"^$|^[A-Za-z][A-Za-z0-9_.-]*=[A-Za-z]+(\|[A-Za-z]+)*(;[A-Za-z][A-Za-z0-9_.-]*=[A-Za-z]+(\|[A-Za-z]+)*)*$",
            PatternMessage = "Biçim: Durum=alan|alan;Durum=alan",
            MaxLength = 400,
        },
        new(SettingKeys.OpportunityStageProbabilities, "Fırsat durum olasılıkları (%)", "CRM Fırsat", SettingType.Text,
            "Lead=10;Qualified=25;Proposal=50;Negotiation=75")
        {
            Section = "Durum kuralları",
            Description = "Durumun varsayılan kazanma olasılığı. Biçim: Durum=yüzde;Durum=yüzde. Kullanıcı olasılığı elle girdiyse durum değişince ezilmez; kazanılanda 100, kaybedilen ve iptalde 0 uygulanır.",
            Pattern = @"^$|^[A-Za-z][A-Za-z0-9_.-]*=(100|[0-9]{1,2})(;[A-Za-z][A-Za-z0-9_.-]*=(100|[0-9]{1,2}))*$",
            PatternMessage = "Biçim: Durum=yüzde;Durum=yüzde (0-100)",
            MaxLength = 400,
        },
        new(SettingKeys.OpportunityStaleDays, "Fırsat hareketsizlik eşiği (gün)", "CRM Fırsat", SettingType.Text, "30")
        {
            Section = "Hareketsizlik",
            Description = "Son müşteri etkileşiminden bu kadar gün geçen açık fırsat hareketsiz sayılır.",
            Pattern = @"^[1-9][0-9]{0,3}$",
            PatternMessage = "1-9999 arası tam sayı girin.",
            MaxLength = 4,
        },
        new(SettingKeys.QuoteDefaultValidityDays, "Teklif varsayılan geçerlilik süresi (gün)", "CRM Teklif", SettingType.Text, "30")
        {
            Section = "Genel",
            Description = "Yeni tekliflerde önerilen geçerlilik süresi.",
            Pattern = @"^[1-9][0-9]{0,3}$",
            PatternMessage = "1-9999 arası tam sayı girin.",
            MaxLength = 4,
        },
        new(SettingKeys.QuoteApprovalDiscountPercent, "Teklif iç onay: indirim eşiği (%)", "CRM Teklif", SettingType.Text)
        {
            Section = "İç onay",
            Description = "Toplam indirim bu yüzdeyi aşan teklif iç onay almadan müşteriye sunulamaz. Boş bırakılırsa indirimden onay istenmez.",
            Pattern = @"^$|^(100|[0-9]{1,2})(.[0-9]{1,2})?$",
            PatternMessage = "0-100 arası bir yüzde girin.",
            MaxLength = 6,
        },
        new(SettingKeys.QuoteApprovalGrossAbove, "Teklif iç onay: toplam tutar eşiği", "CRM Teklif", SettingType.Text)
        {
            Section = "İç onay",
            Description = "Genel toplamı bu tutarı aşan teklif (teklifin kendi para biriminde) iç onay almadan sunulamaz. Boş bırakılırsa tutardan onay istenmez.",
            Pattern = @"^$|^[0-9]{1,13}(.[0-9]{1,2})?$",
            PatternMessage = "Negatif olmayan bir tutar girin.",
            MaxLength = 16,
        },
        new(SettingKeys.QuoteAllowSelfApproval, "Teklif iç onay: kendi gönderdiğini onaylama", "CRM Teklif", SettingType.Choice, "false")
        {
            Section = "İç onay",
            Description = "Evet seçilirse teklifi onaya gönderen kişi onaylayan yetkisine sahipse kendi teklifini onaylayabilir. Varsayılan hayırdır.",
            Options = [new SettingOption("false", "Hayır"), new SettingOption("true", "Evet")],
        },
        new(SettingKeys.QuoteOnAcceptWinOpportunity, "Teklif kabulünde fırsatı kazanıldı yap", "CRM Teklif", SettingType.Choice, "false")
        {
            Section = "Genel",
            Description = "Evet seçilirse müşteri bir teklifi kabul edince (ya da kabul kaydedilince) teklifin bağlı olduğu açık fırsat kazanıldı olarak kapanır; kazanılan tutar teklifin net toplamıdır. Varsayılan hayırdır.",
            Options = [new SettingOption("false", "Hayır"), new SettingOption("true", "Evet")],
        },
        new(SettingKeys.QuoteFollowUpDays, "Teklif sunumundan sonra takip aktivitesi (gün)", "CRM Teklif", SettingType.Text, "0")
        {
            Section = "Takip ve hatırlatma",
            Description = "Teklif müşteriye sunulunca bu kadar gün sonrasına teklif sorumlusu için takip aktivitesi açılır. 0 kapalıdır.",
            Pattern = @"^[0-9]{1,3}$",
            PatternMessage = "0-999 arası tam sayı girin.",
            MaxLength = 3,
        },
        new(SettingKeys.QuoteExpiryReminderDays, "Teklif süresi dolmadan hatırlatma (gün)", "CRM Teklif", SettingType.Text, "0")
        {
            Section = "Takip ve hatırlatma",
            Description = "Müşteride bekleyen teklifin geçerliliği bitmeden bu kadar gün önce sorumlu için hatırlatma aktivitesi açılır. 0 kapalıdır.",
            Pattern = @"^[0-9]{1,3}$",
            PatternMessage = "0-999 arası tam sayı girin.",
            MaxLength = 3,
        },
        new(SettingKeys.QuoteSyncOpportunityAmount, "Fırsat tutarını esas tekliften eşitle", "CRM Teklif", SettingType.Choice, "false")
        {
            Section = "Genel",
            Description = "Evet seçilirse açık fırsatın tutarı ve para birimi, esas teklifi müşteriye sunulduğunda (ve esas teklif değiştirildiğinde) teklifin net toplamıyla eşitlenir. Varsayılan hayırdır; fırsat tutarı elle girilir.",
            Options = [new SettingOption("false", "Hayır"), new SettingOption("true", "Evet")],
        },
        new(SettingKeys.QuoteApprovalReminderHours, "Teklif iç onay hatırlatması (saat)", "CRM Teklif", SettingType.Text, "0")
        {
            Section = "İç onay",
            Description = "Onay bekleyen teklif bu kadar saat karar almadan beklerse, o adımın adlı onaylayanlarına (ve vekillerine) bir kez e-posta hatırlatması gönderilir. Adlı onaylayanı olmayan adımda gönderilmez. 0 kapalıdır.",
            Pattern = @"^[0-9]{1,3}$",
            PatternMessage = "0-999 arası tam sayı girin.",
            MaxLength = 3,
        },
        new(SettingKeys.QuoteReplyReminderDays, "Yanıtsız teklif önerisi (gün)", "CRM Teklif", SettingType.Text, "3")
        {
            Section = "Takip ve hatırlatma",
            Description = "CRM panosundaki Benim günüm sekmesi, müşteriye sunulup bu kadar gündür yanıt alınmayan teklifi hatırlatmayı önerir. 0 kapalıdır. Fırsatın hareketsizlik önerisi Fırsat hareketsizlik eşiğini kullanır.",
            Pattern = @"^[0-9]{1,3}$",
            PatternMessage = "0-999 arası tam sayı girin.",
            MaxLength = 3,
        },
        // Satış raporlama ve tahmin (ADR-0035). Değişiklik yalnızca sonraki hesapları etkiler; kilitli tahmin ve kaydedilmiş kurlar yeniden yorumlanmaz.
        new(SettingKeys.FiscalYearStartMonth, "Mali yıl başlangıç ayı", "CRM Raporlama", SettingType.Text, "1")
        {
            Description = "Çeyrek ve yıl dönemleri bu aya göre kurulur (1 = Ocak). Ay dönemi her zaman takvim ayıdır. Tanımlı hedefler ve kilitli tahminler tarihleriyle saklandığından geçmiş değişmez.",
            Pattern = @"^([1-9]|1[0-2])$",
            PatternMessage = "1-12 arası ay numarası girin.",
            MaxLength = 2,
        },
        new(SettingKeys.ForecastCommitMinProbability, "Tahmin: Taahhüt için en düşük olasılık (%)", "CRM Raporlama", SettingType.Text, "80")
        {
            Description = "Olasılığı bu değer ve üstü olan açık fırsat tahminde varsayılan olarak Taahhüt kategorisine girer. Yönetici kategoriyi gerekçeyle değiştirebilir.",
            Pattern = @"^(100|[1-9][0-9]?)$",
            PatternMessage = "1-100 arası tam sayı girin.",
            MaxLength = 3,
        },
        new(SettingKeys.ForecastBestCaseMinProbability, "Tahmin: En İyi Durum için en düşük olasılık (%)", "CRM Raporlama", SettingType.Text, "50")
        {
            Description = "Olasılığı bu değer ve üstü (Taahhüt eşiğinin altında) olan açık fırsat varsayılan olarak En İyi Durum kategorisine girer; altı Pipeline, 0 olanlar Hariç'tir.",
            Pattern = @"^(100|[1-9][0-9]?)$",
            PatternMessage = "1-100 arası tam sayı girin.",
            MaxLength = 3,
        },
        new(SettingKeys.QuoteSellerDetails, "Teklif belgesi: satıcı bilgileri", "CRM Teklif", SettingType.Text)
        {
            Section = "Teklif belgesi",
            Description = "Müşteri teklif belgesinin (PDF) başlığında firma adının altında görünür: adres, telefon, vergi dairesi/numarası gibi. Boş bırakılabilir.",
            MaxLength = 300,
        },
        new(SettingKeys.QuoteFooterNote, "Teklif belgesi: alt bilgi notu", "CRM Teklif", SettingType.Text)
        {
            Section = "Teklif belgesi",
            Description = "Müşteri teklif belgesinin her sayfasının altında görünen kısa not. Boş bırakılabilir.",
            MaxLength = 200,
        },
    ];

    /// <summary>Denetim kaydı (Y5): alanların görünen adları. Liste alanlarının değer adları firmanın listesinden gelir (Y9b).</summary>
    IReadOnlyList<AuditedEntity> IModule.AuditedEntities { get; } =
    [
        new(Entities.Company, "Firma (CRM)", Permissions.CompaniesRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["kind"] = "Tür", ["taxOffice"] = "Vergi dairesi", ["taxNumber"] = "Vergi no", ["phone"] = "Telefon", ["email"] = "E-posta", ["website"] = "Web sitesi",
            ["city"] = "Şehir", ["address"] = "Adres", ["industry"] = "Sektör", ["status"] = "Durum", ["source"] = "Kaynak",
            ["customerGroup"] = "Müşteri grubu", ["customerClass"] = "Müşteri sınıfı", ["salesChannel"] = "Satış kanalı", ["sizeBand"] = "Büyüklük",
            ["tags"] = "Etiketler", ["ownerId"] = "Sorumlu", ["notes"] = "Notlar", ["partyId"] = "Ortak firma kaydı", ["preferredLanguage"] = "Yazışma dili",
        }, "name")
        {
            UserFields = ["ownerId"],
            References = new Dictionary<string, string> { ["partyId"] = SharedEntities.Party },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["preferredLanguage"] = new Dictionary<string, string> { ["tr"] = "Türkçe", ["en"] = "English", ["az"] = "Azərbaycanca" } },
        },
        new(Entities.Contact, "Kişi (CRM)", Permissions.ContactsRead, new Dictionary<string, string>
        {
            ["firstName"] = "Ad", ["lastName"] = "Soyad", ["companyId"] = "Firma", ["title"] = "Unvan", ["email"] = "E-posta",
            ["phone"] = "Telefon", ["ownerId"] = "Sorumlu", ["notes"] = "Notlar", ["personId"] = "Ortak kişi kaydı", ["preferredLanguage"] = "Yazışma dili",
        })
        {
            TitleFields = ["firstName", "lastName"],
            UserFields = ["ownerId"],
            References = new Dictionary<string, string> { ["companyId"] = Entities.Company, ["personId"] = SharedEntities.Person },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["preferredLanguage"] = new Dictionary<string, string> { ["tr"] = "Türkçe", ["en"] = "English", ["az"] = "Azərbaycanca" } },
        },
        new(Entities.CompanyContact, "Firma–kişi ilişkisi (CRM)", Permissions.ContactsRead, new Dictionary<string, string>
        {
            ["companyId"] = "Firma", ["contactId"] = "Kişi", ["companyName"] = "Firma adı", ["contactName"] = "Kişi adı",
            ["department"] = "Departman", ["jobTitle"] = "Unvan", ["roles"] = "İlişki rolleri", ["isPrimary"] = "Ana irtibat",
            ["isDecisionMaker"] = "Karar verici", ["startDate"] = "Başlangıç", ["endDate"] = "Bitiş", ["isActive"] = "Aktif",
        })
        {
            TitleFields = ["contactName", "companyName"],
            References = new Dictionary<string, string> { ["companyId"] = Entities.Company, ["contactId"] = Entities.Contact },
        },
        new(Entities.Location, "Müşteri lokasyonu (CRM)", Permissions.CompaniesRead, new Dictionary<string, string>
        {
            ["companyId"] = "Firma", ["companyName"] = "Firma adı", ["name"] = "Ad", ["code"] = "Kod", ["type"] = "Tür",
            ["isActive"] = "Aktif", ["contactId"] = "Yetkili kişi", ["notes"] = "Notlar",
        }, "name")
        {
            References = new Dictionary<string, string> { ["companyId"] = Entities.Company, ["contactId"] = Entities.Contact },
        },
        new(Entities.Address, "Adres (CRM)", Permissions.CompaniesRead, new Dictionary<string, string>
        {
            ["companyId"] = "Firma", ["locationId"] = "Lokasyon", ["type"] = "Tür", ["isPrimary"] = "Ana adres", ["isActive"] = "Aktif",
            ["country"] = "Ülke", ["city"] = "Şehir", ["district"] = "İlçe", ["postalCode"] = "Posta kodu", ["line1"] = "Adres satırı 1",
            ["line2"] = "Adres satırı 2", ["normalizedText"] = "Arama metni",
        }, "line1")
        {
            References = new Dictionary<string, string> { ["companyId"] = Entities.Company, ["locationId"] = Entities.Location },
        },
        new(Entities.ContactPoint, "Firma iletişim noktası (CRM)", Permissions.CompaniesRead, new Dictionary<string, string>
        {
            ["companyId"] = "Firma", ["locationId"] = "Lokasyon", ["channel"] = "Kanal", ["type"] = "Tür", ["value"] = "Değer",
            ["normalizedValue"] = "Normalleştirilmiş değer", ["isPrimary"] = "Ana", ["isActive"] = "Aktif", ["isShared"] = "Paylaşılan", ["note"] = "Not",
        }, "value")
        {
            References = new Dictionary<string, string> { ["companyId"] = Entities.Company, ["locationId"] = Entities.Location },
        },
        new(Entities.PersonContactPoint, "Kişi iletişim noktası (CRM)", Permissions.ContactsRead, new Dictionary<string, string>
        {
            ["contactId"] = "Kişi", ["companyContactId"] = "Firma–kişi ilişkisi", ["channel"] = "Kanal", ["type"] = "Tür", ["value"] = "Değer",
            ["normalizedValue"] = "Normalleştirilmiş değer", ["isPrimary"] = "Ana", ["isActive"] = "Aktif", ["isShared"] = "Paylaşılan", ["note"] = "Not",
        }, "value")
        {
            References = new Dictionary<string, string> { ["contactId"] = Entities.Contact, ["companyContactId"] = Entities.CompanyContact },
        },
        new(Entities.CompanyRelation, "Firma–firma ilişkisi (CRM)", Permissions.CompaniesRead, new Dictionary<string, string>
        {
            ["parentCompanyId"] = "Ana firma", ["childCompanyId"] = "Bağlı firma", ["parentCompanyName"] = "Ana firma adı",
            ["childCompanyName"] = "Bağlı firma adı", ["type"] = "Tür", ["startDate"] = "Başlangıç", ["endDate"] = "Bitiş",
            ["isActive"] = "Aktif", ["notes"] = "Notlar",
        })
        {
            TitleFields = ["parentCompanyName", "childCompanyName"],
            References = new Dictionary<string, string> { ["parentCompanyId"] = Entities.Company, ["childCompanyId"] = Entities.Company },
        },
        new(Entities.Opportunity, "Fırsat (CRM)", Permissions.OpportunitiesRead, new Dictionary<string, string>
        {
            ["title"] = "Başlık", ["companyId"] = "Firma", ["contactId"] = "Kişi", ["stage"] = "Durum", ["amount"] = "Tutar",
            ["currency"] = "Para birimi", ["expectedCloseDate"] = "Tahmini kapanış", ["probability"] = "Olasılık (%)",
            ["lostReason"] = "Kaybetme açıklaması", ["sourceLeadId"] = "Kaynak müşteri adayı", ["campaignId"] = "Kampanya", ["ownerId"] = "Sorumlu", ["notes"] = "Notlar",
            ["opportunityNumber"] = "Fırsat no", ["description"] = "Açıklama", ["status"] = "Kayıt durumu", ["statusReason"] = "Kayıt durumu gerekçesi",
            ["priority"] = "Öncelik", ["type"] = "Tür", ["source"] = "Kaynak", ["customerBudget"] = "Müşteri bütçesi",
            ["budgetStatus"] = "Bütçe durumu", ["needDescription"] = "İhtiyaç", ["currentProblem"] = "Mevcut sorun",
            ["expectedBenefit"] = "Beklenen fayda", ["scope"] = "Kapsam", ["serviceScope"] = "Hizmet kapsamı", ["successCriteria"] = "Başarı ölçütleri", ["risks"] = "Riskler",
            ["decisionProcess"] = "Karar süreci", ["targetDecisionDate"] = "Hedef karar tarihi", ["nextAction"] = "Sonraki aksiyon",
            ["nextActionDate"] = "Aksiyon tarihi", ["lastInteractionAt"] = "Son müşteri etkileşimi", ["stageEnteredAt"] = "Duruma giriş",
            ["probabilityManual"] = "Olasılık elle girildi", ["actualCloseDate"] = "Gerçek kapanış", ["wonAmount"] = "Kazanılan tutar", ["primaryQuoteId"] = "Esas teklif",
            ["priceListId"] = "Fiyat listesi", ["amountSource"] = "Tutar kaynağı",
            ["wonCurrency"] = "Kazanılan para birimi", ["winReason"] = "Kazanma nedeni", ["handoverNote"] = "Devir notu",
            ["lossReason"] = "Kaybetme nedeni", ["winningCompetitorId"] = "Kazanan rakip", ["recontactDate"] = "Yeniden iletişim",
            ["holdReviewDate"] = "Yeniden değerlendirme", ["closureCycle"] = "Kapanış döngüsü", ["closeDateChangeCount"] = "Kapanış tarihi değişimi",
        }, "title")
        {
            UserFields = ["ownerId"],
            References = new Dictionary<string, string>
            {
                ["companyId"] = Entities.Company, ["contactId"] = Entities.Contact, ["sourceLeadId"] = Entities.Lead, ["campaignId"] = ExternalEntities.Campaign,
                ["winningCompetitorId"] = Entities.OpportunityCompetitor, ["primaryQuoteId"] = Entities.Quote, ["priceListId"] = Entities.PriceList,
            },
        },
        new(Entities.OpportunityContact, "Fırsat kişisi (CRM)", Permissions.OpportunitiesRead, new Dictionary<string, string>
        {
            ["opportunityId"] = "Fırsat", ["contactId"] = "Kişi", ["contactName"] = "Kişi adı", ["roles"] = "Roller", ["isPrimary"] = "Ana irtibat", ["note"] = "Not",
        })
        {
            TitleFields = ["contactName"],
            References = new Dictionary<string, string> { ["opportunityId"] = Entities.Opportunity, ["contactId"] = Entities.Contact },
        },
        new(Entities.OpportunityCompetitor, "Fırsat rakibi (CRM)", Permissions.OpportunitiesRead, new Dictionary<string, string>
        {
            ["opportunityId"] = "Fırsat", ["competitorId"] = "Rakip (kayıt)", ["name"] = "Ad", ["strengths"] = "Güçlü yönler", ["weaknesses"] = "Zayıf yönler",
            ["alternativeAmount"] = "Alternatif teklif tutarı", ["alternativeCurrency"] = "Alternatif teklif para birimi", ["notes"] = "Notlar",
        }, "name")
        {
            References = new Dictionary<string, string> { ["opportunityId"] = Entities.Opportunity, ["competitorId"] = Entities.Competitor },
        },
        new(Entities.OpportunityLine, "Fırsat ürün satırı (CRM)", Permissions.OpportunitiesRead, new Dictionary<string, string>
        {
            ["opportunityId"] = "Fırsat", ["position"] = "Sıra", ["productId"] = "Ürün", ["productCode"] = "Ürün kodu", ["name"] = "Ad", ["unitId"] = "Birim",
            ["unitName"] = "Birim adı", ["quantity"] = "Miktar", ["unitPrice"] = "Birim fiyat", ["discountKind"] = "İndirim türü", ["discountValue"] = "İndirim",
            ["lineTotal"] = "Satır tutarı", ["description"] = "Açıklama",
        }, "name")
        {
            References = new Dictionary<string, string> { ["opportunityId"] = Entities.Opportunity, ["productId"] = Entities.Product, ["unitId"] = Entities.MeasureUnit },
        },
        new(Entities.SalesSequence, "Satış sırası (CRM)", Permissions.SequencesRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["targetType"] = "Hedef tür", ["status"] = "Durum", ["dayMode"] = "Gün sayımı", ["description"] = "Açıklama",
        }, "name"),
        new(Entities.SalesSequenceStep, "Satış sırası adımı (CRM)", Permissions.SequencesRead, new Dictionary<string, string>
        {
            ["sequenceId"] = "Sıra", ["position"] = "Sıra no", ["kind"] = "Tür", ["title"] = "Başlık", ["instructions"] = "Talimat",
            ["waitDays"] = "Bekleme günü", ["requireOutcome"] = "Sonuç zorunlu", ["emailTemplateId"] = "E-posta şablonu",
        }, "title")
        {
            References = new Dictionary<string, string> { ["sequenceId"] = Entities.SalesSequence },
        },
        new(Entities.SalesSequenceEnrollment, "Satış sırası bağlantısı (CRM)", Permissions.LeadsRead, new Dictionary<string, string>
        {
            ["sequenceId"] = "Sıra", ["leadId"] = "Müşteri adayı", ["opportunityId"] = "Fırsat", ["status"] = "Durum", ["endReason"] = "Bitiş nedeni",
            ["currentPosition"] = "Sıradaki adım", ["currentDueAt"] = "Vade", ["startedAt"] = "Başlangıç", ["endedAt"] = "Bitiş",
        })
        {
            References = new Dictionary<string, string>
            {
                ["sequenceId"] = Entities.SalesSequence, ["leadId"] = Entities.Lead, ["opportunityId"] = Entities.Opportunity,
            },
        },
        new(Entities.LeadAssignmentRule, "Atama kuralı (CRM)", Permissions.AssignmentRulesRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["position"] = "Sıra", ["isActive"] = "Etkin", ["source"] = "Kaynak", ["sectorKey"] = "Sektör", ["city"] = "Şehir",
            ["country"] = "Ülke", ["campaignId"] = "Kampanya", ["priority"] = "Öncelik", ["distribution"] = "Dağıtım", ["maxOpenLeads"] = "Açık aday üst sınırı",
        }, "name"),
        new(Entities.LeadAssignmentRuleMember, "Atama kuralı üyesi (CRM)", Permissions.AssignmentRulesRead, new Dictionary<string, string>
        {
            ["ruleId"] = "Kural", ["userId"] = "Kullanıcı", ["position"] = "Sıra",
        })
        {
            References = new Dictionary<string, string> { ["ruleId"] = Entities.LeadAssignmentRule },
        },
        new(Entities.LeadAssignmentRuleTeam, "Atama kuralı ekibi (CRM)", Permissions.AssignmentRulesRead, new Dictionary<string, string>
        {
            ["ruleId"] = "Kural", ["teamId"] = "Ekip", ["position"] = "Sıra",
        })
        {
            References = new Dictionary<string, string> { ["ruleId"] = Entities.LeadAssignmentRule },
        },
        new(Entities.DuplicateRule, "Mükerrer kuralı (CRM)", Permissions.DuplicateRulesRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["entityType"] = "Kayıt türü", ["ignoreEmpty"] = "Boş değerleri yok say", ["status"] = "Durum",
        }, "name"),
        new(Entities.DuplicateRuleCondition, "Mükerrer kuralı koşulu (CRM)", Permissions.DuplicateRulesRead, new Dictionary<string, string>
        {
            ["ruleId"] = "Kural", ["field"] = "Alan", ["mode"] = "Eşleşme", ["length"] = "Karakter sayısı", ["position"] = "Sıra",
        })
        {
            References = new Dictionary<string, string> { ["ruleId"] = Entities.DuplicateRule },
        },
        new(Entities.DuplicateScan, "Toplu mükerrer taraması (CRM)", Permissions.DuplicateScansRead, new Dictionary<string, string>
        {
            ["entityType"] = "Kayıt türü", ["status"] = "Durum", ["startedBy"] = "Başlatan", ["startedAt"] = "Başlangıç", ["finishedAt"] = "Bitiş",
            ["readCount"] = "Okunan kayıt", ["groupCount"] = "Grup sayısı", ["isPartial"] = "Kısmi", ["partialReason"] = "Kısmi nedeni",
        }),
        new(Entities.DuplicateDismissal, "Mükerrer değil işareti (CRM)", Permissions.DuplicateScansRead, new Dictionary<string, string>
        {
            ["entityType"] = "Kayıt türü", ["lowId"] = "Kayıt 1", ["highId"] = "Kayıt 2", ["dismissedBy"] = "İşaretleyen", ["createdAt"] = "Tarih",
        }),
        new(Entities.BulkDelete, "Toplu silme işi (CRM)", Permissions.BulkDeletesRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["entityType"] = "Kayıt türü", ["criteria"] = "Ölçüt", ["ageMonths"] = "Yaş (ay)", ["mode"] = "Kip", ["recurrence"] = "Yineleme",
            ["nextRunAt"] = "Sonraki çalışma", ["status"] = "Durum", ["stopReason"] = "Durma nedeni", ["ownerUserId"] = "Sahip", ["maxPerRun"] = "Çalışma başına sınır",
            ["confirmedCount"] = "Onaylanan sayı", ["notifyOwner"] = "Sahibe bildir", ["totalDeleted"] = "Silinen", ["totalSkipped"] = "Atlanan",
            ["totalFailed"] = "Başarısız", ["lastRunAt"] = "Son çalışma",
        }, "name"),
        new(Entities.QuickCampaign, "Hızlı kampanya (CRM)", Permissions.QuickCampaignsRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["activityType"] = "Aktivite türü", ["ownerMode"] = "Sorumlu kipi", ["ownerUserId"] = "Sorumlu", ["subject"] = "Konu",
            ["body"] = "Açıklama", ["dueAt"] = "Son tarih", ["targetType"] = "Hedef türü", ["status"] = "Durum", ["totalCount"] = "Hedef sayısı",
            ["createdCount"] = "Oluşan", ["skippedCount"] = "Atlanan", ["failedCount"] = "Başarısız", ["runBy"] = "Çalıştıran",
        }, "name"),
        new(Entities.QuickCampaignTarget, "Hızlı kampanya hedefi (CRM)", Permissions.QuickCampaignsRead, new Dictionary<string, string>
        {
            ["quickCampaignId"] = "Kampanya", ["targetType"] = "Hedef türü", ["targetId"] = "Hedef", ["targetName"] = "Hedef adı",
            ["status"] = "Durum", ["reason"] = "Neden", ["activityId"] = "Aktivite",
        }, "targetName")
        {
            References = new Dictionary<string, string> { ["quickCampaignId"] = Entities.QuickCampaign },
        },
        new(Entities.Competitor, "Rakip (CRM)", Permissions.CompetitorsRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["website"] = "Web sitesi", ["city"] = "Şehir", ["country"] = "Ülke", ["description"] = "Faaliyet notu",
            ["strengths"] = "Güçlü yönler", ["weaknesses"] = "Zayıf yönler", ["opportunities"] = "Fırsatlar", ["threats"] = "Tehditler",
            ["notes"] = "Notlar", ["isActive"] = "Aktif",
        }, "name"),
        new(Entities.SalesDocument, "Satış belgesi (CRM)", Permissions.SalesDocumentsRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["documentType"] = "Tür", ["subject"] = "Konu", ["description"] = "Açıklama",
            ["validFrom"] = "Geçerlilik başlangıcı", ["validTo"] = "Geçerlilik bitişi", ["status"] = "Durum", ["linkCount"] = "Bağ sayısı",
        }, "name"),
        new(Entities.SalesDocumentLink, "Satış belgesi bağı (CRM)", Permissions.SalesDocumentsRead, new Dictionary<string, string>
        {
            ["salesDocumentId"] = "Satış belgesi", ["linkType"] = "Bağ türü", ["targetId"] = "Hedef",
        })
        {
            References = new Dictionary<string, string> { ["salesDocumentId"] = Entities.SalesDocument },
        },
        new(Entities.Activity, "Aktivite (CRM)", Permissions.ActivitiesRead, new Dictionary<string, string>
        {
            ["type"] = "Tür", ["subject"] = "Konu", ["dueAt"] = "Son tarih", ["completedAt"] = "Tamamlanma", ["companyId"] = "Firma",
            ["contactId"] = "Kişi", ["opportunityId"] = "Fırsat", ["leadId"] = "Müşteri adayı", ["outcome"] = "Sonuç", ["ownerId"] = "Sorumlu", ["notes"] = "Açıklama",
            ["status"] = "Durum", ["statusReason"] = "Durum / sonuç açıklaması", ["priority"] = "Öncelik", ["startAt"] = "Başlangıç", ["endAt"] = "Bitiş",
            ["isAllDay"] = "Tüm gün", ["startDate"] = "Başlangıç günü", ["endDate"] = "Bitiş günü", ["timeZone"] = "Saat dilimi", ["location"] = "Konum",
            ["onlineMeetingUrl"] = "Çevrim içi toplantı", ["isPrivate"] = "Özel", ["estimatedMinutes"] = "Tahmini süre (dk)", ["actualMinutes"] = "Gerçekleşen süre (dk)",
            ["rescheduleCount"] = "Ertelenme sayısı", ["previousActivityId"] = "Önceki aktivite", ["source"] = "Kaynak", ["createdBy"] = "Oluşturan",
            ["externalSource"] = "Dış kaynak", ["externalId"] = "Dış kimlik",
            ["sequenceEnrollmentId"] = "Satış sırası bağlantısı", ["sequenceStepPosition"] = "Satış sırası adımı", ["quickCampaignId"] = "Hızlı kampanya",
        }, "subject")
        {
            UserFields = ["ownerId", "createdBy"],
            References = new Dictionary<string, string>
            {
                ["companyId"] = Entities.Company, ["contactId"] = Entities.Contact, ["opportunityId"] = Entities.Opportunity, ["leadId"] = Entities.Lead,
                ["previousActivityId"] = Entities.Activity,
            },
        },
        new(Entities.ActivityLink, "Aktivite ilişkisi (CRM)", Permissions.ActivitiesRead, new Dictionary<string, string>
        {
            ["activityId"] = "Aktivite", ["entityKey"] = "Kayıt türü", ["recordId"] = "Kayıt", ["isPrimary"] = "Birincil",
        })
        {
            TitleFields = ["entityKey"],
            References = new Dictionary<string, string> { ["activityId"] = Entities.Activity },
        },
        new(Entities.ActivityParticipant, "Aktivite katılımcısı (CRM)", Permissions.ActivitiesRead, new Dictionary<string, string>
        {
            ["activityId"] = "Aktivite", ["userId"] = "Kullanıcı", ["contactId"] = "Kişi", ["email"] = "E-posta", ["displayName"] = "Ad", ["role"] = "Rol",
        })
        {
            TitleFields = ["displayName", "email"],
            UserFields = ["userId"],
            References = new Dictionary<string, string> { ["activityId"] = Entities.Activity, ["contactId"] = Entities.Contact },
        },
        new(Entities.ProductCategory, "Ürün ailesi (CRM)", Permissions.ProductsRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["parentId"] = "Üst aile", ["isActive"] = "Aktif",
        }, "name")
        {
            References = new Dictionary<string, string> { ["parentId"] = Entities.ProductCategory },
        },
        new(Entities.MeasureUnit, "Ölçü birimi (CRM)", Permissions.ProductsRead, new Dictionary<string, string>
        {
            ["code"] = "Kod", ["name"] = "Ad", ["groupKey"] = "Birim grubu", ["factorToBase"] = "Temel birime katsayı",
            ["unitGroupId"] = "Birim grubu (kayıt)", ["parentUnitId"] = "Şu birimin katı", ["quantity"] = "Miktar", ["isBase"] = "Temel birim",
        }, "name")
        {
            References = new Dictionary<string, string> { ["unitGroupId"] = Entities.UnitGroup, ["parentUnitId"] = Entities.MeasureUnit },
        },
        new(Entities.UnitGroup, "Birim grubu (CRM)", Permissions.ProductsRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["key"] = "Anahtar", ["isActive"] = "Aktif", ["baseUnitCode"] = "Temel birim kodu", ["baseUnitName"] = "Temel birim adı",
        }, "name"),
        new(Entities.Product, "Ürün / hizmet (CRM)", Permissions.ProductsRead, new Dictionary<string, string>
        {
            ["code"] = "Kod", ["name"] = "Ad", ["description"] = "Açıklama", ["kind"] = "Tür", ["status"] = "Durum", ["categoryId"] = "Ürün ailesi",
            ["baseUnitId"] = "Temel birim", ["externalCode"] = "Dış sistem kodu", ["barcode"] = "Barkod", ["brand"] = "Marka", ["model"] = "Model",
            ["tags"] = "Etiketler", ["saleStart"] = "Satış başlangıcı", ["saleEnd"] = "Satış bitişi", ["taxCategory"] = "Vergi kategorisi",
            ["priceIncludesTax"] = "Fiyat vergi dahil", ["quantityPrecision"] = "Miktar hassasiyeti", ["cost"] = "Maliyet", ["costCurrency"] = "Maliyet para birimi",
            ["serviceDurationMinutes"] = "Hizmet süresi (dk)", ["deliveryMode"] = "Teslim şekli", ["chargeType"] = "Ücretlendirme", ["recurringPeriod"] = "Dönem",
            ["listPrice"] = "Liste fiyatı", ["listPriceCurrency"] = "Liste fiyatı para birimi", ["standardCost"] = "Standart maliyet",
        }, "name")
        {
            References = new Dictionary<string, string> { ["categoryId"] = Entities.ProductCategory, ["baseUnitId"] = Entities.MeasureUnit },
        },
        new(Entities.TaxRate, "Vergi oranı (CRM)", Permissions.PricesRead, new Dictionary<string, string>
        {
            ["code"] = "Kod", ["name"] = "Ad", ["ratePercent"] = "Oran (%)", ["validFrom"] = "Geçerlilik başı", ["validTo"] = "Geçerlilik sonu", ["isActive"] = "Aktif",
        }, "name"),
        new(Entities.PriceList, "Fiyat listesi (CRM)", Permissions.PricesRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["currency"] = "Para birimi", ["scope"] = "Kapsam", ["companyId"] = "Firma", ["segment"] = "Segment değeri", ["segmentField"] = "Segment alanı", ["validFrom"] = "Geçerlilik başı",
            ["validTo"] = "Geçerlilik sonu", ["status"] = "Durum", ["tierMethod"] = "Kademe yöntemi", ["publishedAt"] = "Yayım zamanı",
        }, "name")
        {
            References = new Dictionary<string, string> { ["companyId"] = Entities.Company },
        },
        new(Entities.SegmentationPolicy, "Segmentasyon ayarı (CRM)", Modulix.Shared.Access.CoreAccess.ManageSettings, new Dictionary<string, string>
        {
            ["pricingField"] = "Fiyatı belirleyen alan", ["classes"] = "Müşteri sınıfları", ["classMethod"] = "Sınıf yöntemi",
            ["periodMonths"] = "Dönem (ay)", ["unclassifiedMode"] = "Satışı olmayan firma", ["lastRunAt"] = "Son hesap zamanı",
            ["lastRunSkippedCount"] = "Atlanan fırsat sayısı",
        }),
        new(Entities.SurchargeRule, "Ek ücret kuralı (CRM)", Permissions.PricesRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["description"] = "Açıklama", ["priority"] = "Öncelik", ["isActive"] = "Etkin", ["kind"] = "Tür", ["currency"] = "Para birimi",
            ["amount"] = "Tutar", ["percent"] = "Yüzde", ["taxRatePercent"] = "Vergi oranı (%)", ["group"] = "Grup", ["baseKey"] = "Taban anahtarı", ["durationKey"] = "Süre anahtarı",
            ["freeUnits"] = "Serbest süre", ["quantityKeys"] = "Çarpan anahtarları", ["conditions"] = "Koşullar", ["presentation"] = "Teklifte görünüm",
            ["stackable"] = "Birleşir",
        }, "name"),
        new(Entities.PriceListItem, "Fiyat listesi satırı (CRM)", Permissions.PricesRead, new Dictionary<string, string>
        {
            ["priceListId"] = "Fiyat listesi", ["productId"] = "Ürün", ["minQuantity"] = "Alt miktar", ["maxQuantity"] = "Üst miktar", ["unitPrice"] = "Birim fiyat", ["isFree"] = "Ücretsiz",
            ["unitId"] = "Birim", ["pricingMethod"] = "Fiyat yöntemi", ["percent"] = "Yüzde", ["costPercent"] = "Maliyet yüzdesi", ["roundingPolicy"] = "Yuvarlama",
            ["roundingOption"] = "Yuvarlama biçimi", ["roundingAmount"] = "Yuvarlama tutarı", ["quantitySelling"] = "Satılabilir miktar",
            ["discountListId"] = "İndirim listesi",
        }, "productId")
        {
            References = new Dictionary<string, string>
            {
                ["priceListId"] = Entities.PriceList, ["productId"] = Entities.Product, ["unitId"] = Entities.MeasureUnit, ["discountListId"] = Entities.DiscountList,
            },
        },
        new(Entities.ProductComponent, "Paket bileşeni (CRM)", Permissions.ProductsRead, new Dictionary<string, string>
        {
            ["packageId"] = "Paket", ["componentId"] = "Bileşen", ["quantity"] = "Miktar", ["isOptional"] = "İsteğe bağlı",
        }, "componentId")
        {
            References = new Dictionary<string, string> { ["packageId"] = Entities.Product, ["componentId"] = Entities.Product },
        },
        new(Entities.ProductRelationship, "İlişkili ürün (CRM)", Permissions.ProductsRead, new Dictionary<string, string>
        {
            ["productId"] = "Ürün", ["relatedProductId"] = "İlişkili ürün", ["relatedProductCode"] = "İlişkili ürün kodu", ["relatedProductName"] = "İlişkili ürün adı",
            ["type"] = "İlişki türü", ["direction"] = "Yön", ["validTo"] = "Geçerlilik sonu",
        }, "relatedProductId")
        {
            References = new Dictionary<string, string> { ["productId"] = Entities.Product, ["relatedProductId"] = Entities.Product },
        },
        new(Entities.ProductFamilyProperty, "Ürün ailesi özelliği (CRM)", Permissions.ProductsRead, new Dictionary<string, string>
        {
            ["familyId"] = "Ürün ailesi", ["key"] = "Anahtar", ["name"] = "Ad", ["dataType"] = "Veri türü", ["defaultValue"] = "Varsayılan değer",
            ["isRequired"] = "Zorunlu", ["isHidden"] = "Gizli", ["minValue"] = "En küçük değer", ["maxValue"] = "En büyük değer",
            ["maxLength"] = "En çok uzunluk", ["sortOrder"] = "Sıra", ["isActive"] = "Aktif",
        }, "name")
        {
            References = new Dictionary<string, string> { ["familyId"] = Entities.ProductCategory },
        },
        new(Entities.ProductFamilyPropertyOption, "Aile özelliği seçeneği (CRM)", Permissions.ProductsRead, new Dictionary<string, string>
        {
            ["propertyId"] = "Özellik", ["key"] = "Anahtar", ["label"] = "Etiket", ["sortOrder"] = "Sıra", ["isActive"] = "Aktif",
        }, "label")
        {
            References = new Dictionary<string, string> { ["propertyId"] = Entities.ProductFamilyProperty },
        },
        new(Entities.ProductFamilyPropertyOverride, "Aile özelliği geçersiz kılma (CRM)", Permissions.ProductsRead, new Dictionary<string, string>
        {
            ["familyId"] = "Ürün ailesi", ["propertyId"] = "Özellik", ["defaultValue"] = "Varsayılan değer", ["isRequired"] = "Zorunlu", ["isHidden"] = "Gizli",
        }, "propertyId")
        {
            References = new Dictionary<string, string> { ["familyId"] = Entities.ProductCategory, ["propertyId"] = Entities.ProductFamilyProperty },
        },
        new(Entities.DiscountPolicy, "İndirim politikası (CRM)", Permissions.PricesRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["percent"] = "Yüzde", ["amount"] = "Tutar", ["currency"] = "Para birimi", ["priority"] = "Öncelik", ["stackable"] = "Birleşebilir",
            ["maxTotalPercent"] = "Azami toplam %", ["approvalAbovePercent"] = "Onay eşiği %", ["validFrom"] = "Geçerlilik başı", ["validTo"] = "Geçerlilik sonu", ["isActive"] = "Aktif",
            ["customerGroup"] = "Müşteri grubu", ["autoApply"] = "Kendiliğinden uygula",
        }, "name"),
        new(Entities.DiscountList, "İndirim listesi (CRM)", Permissions.PricesRead, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["kind"] = "Tür", ["currency"] = "Para birimi", ["isActive"] = "Aktif", ["rangeCount"] = "Aralık sayısı",
        }, "name"),
        new(Entities.DiscountListRange, "İndirim aralığı (CRM)", Permissions.PricesRead, new Dictionary<string, string>
        {
            ["discountListId"] = "İndirim listesi", ["beginQuantity"] = "Başlangıç miktarı", ["endQuantity"] = "Bitiş miktarı", ["value"] = "İndirim",
        }, "beginQuantity")
        {
            References = new Dictionary<string, string> { ["discountListId"] = Entities.DiscountList },
        },
        new(Entities.Quote, "Teklif (CRM)", Permissions.QuotesRead, new Dictionary<string, string>
        {
            ["quoteNumber"] = "Teklif no", ["revisionNo"] = "Revizyon", ["title"] = "Başlık", ["description"] = "Açıklama", ["companyId"] = "Firma",
            ["contactId"] = "Kişi", ["opportunityId"] = "Fırsat", ["priceListId"] = "Fiyat listesi", ["ownerId"] = "Sorumlu", ["status"] = "Durum",
            ["approvalStatus"] = "Onay durumu", ["deliveryStatus"] = "Gönderim durumu", ["statusReason"] = "Durum gerekçesi", ["issueDate"] = "Düzenleme tarihi",
            ["validUntil"] = "Geçerlilik bitişi", ["currency"] = "Para birimi", ["priceIncludesTax"] = "Fiyatlar vergi dahil", ["documentDiscountKind"] = "Genel indirim türü",
            ["documentDiscountValue"] = "Genel indirim", ["paymentTerms"] = "Ödeme koşulları", ["deliveryTerms"] = "Teslimat koşulları",
            ["commercialTerms"] = "Ticari koşullar", ["internalNotes"] = "İç notlar", ["netTotal"] = "Net toplam", ["taxTotal"] = "Vergi", ["grossTotal"] = "Genel toplam",
            ["serviceScopeSnapshot"] = "Sunumdaki hizmet kapsamı", ["discountPolicies"] = "İndirim politikaları",
            ["policyDiscountTotal"] = "Politika indirimi", ["policyCapApplied"] = "Politika indirim sınırı uygulandı",
            ["policyAmountShortfall"] = "Uygulanmayan politika tutarı",
        }, "title")
        {
            References = new Dictionary<string, string>
            {
                ["companyId"] = Entities.Company, ["contactId"] = Entities.Contact, ["opportunityId"] = Entities.Opportunity, ["priceListId"] = Entities.PriceList,
            },
        },
        new(Entities.QuoteApprovalRule, "Teklif onay kuralı (CRM)", Permissions.QuoteRulesManage, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["description"] = "Açıklama", ["priority"] = "Öncelik", ["isActive"] = "Etkin", ["currency"] = "Para birimi",
            ["minDiscountPercent"] = "İndirim eşiği %", ["minGrossTotal"] = "Genel toplam eşiği", ["approverId"] = "Onaylayan", ["step"] = "Onay adımı",
        }, "name"),
        new(Entities.EmailBccMessage, "BCC e-postası (CRM)", Permissions.EmailBccUse, new Dictionary<string, string>
        {
            ["userId"] = "Kullanıcı", ["subject"] = "Konu", ["fromAddress"] = "Gönderen", ["receivedAt"] = "Alınma zamanı", ["status"] = "Durum",
            ["authState"] = "Doğrulama", ["expiresAt"] = "Saklama sonu",
        }, "subject")
        {
            UserFields = ["userId"],
        },
        new(Entities.EmailBccAddress, "BCC adresi (CRM)", Permissions.EmailBccUse, new Dictionary<string, string>
        {
            ["userId"] = "Kullanıcı", ["tokenHint"] = "Adres sonu", ["expiresAt"] = "Geçerlilik sonu", ["revokedAt"] = "İptal zamanı",
        }, "tokenHint")
        {
            UserFields = ["userId"],
        },
        new(Entities.CalendarFeed, "Takvim aboneliği (CRM)", Permissions.ActivitiesRead, new Dictionary<string, string>
        {
            ["userId"] = "Kullanıcı", ["expiresAt"] = "Geçerlilik sonu", ["revokedAt"] = "İptal zamanı",
        }, "userId")
        {
            UserFields = ["userId"],
        },
        new(Entities.CalendarConnection, "Takvim bağlantısı (CRM)", Permissions.ActivitiesRead, new Dictionary<string, string>
        {
            ["userId"] = "Kullanıcı", ["provider"] = "Sağlayıcı", ["accountEmail"] = "Hesap", ["status"] = "Durum", ["connectedAt"] = "Bağlanma zamanı",
            ["revokedAt"] = "Kesilme zamanı",
        }, "accountEmail")
        {
            UserFields = ["userId"],
        },
        new(Entities.QuoteApprovalDelegation, "Teklif onay vekâleti (CRM)", Permissions.QuoteRulesManage, new Dictionary<string, string>
        {
            ["fromUserId"] = "Vekâlet veren", ["toUserId"] = "Vekil", ["startsAt"] = "Başlangıç", ["endsAt"] = "Bitiş", ["isActive"] = "Etkin", ["note"] = "Not",
        }, "note")
        {
            UserFields = ["fromUserId", "toUserId"],
        },
        new(Entities.QuoteLine, "Teklif kalemi (CRM)", Permissions.QuotesRead, new Dictionary<string, string>
        {
            ["quoteId"] = "Teklif", ["name"] = "Ad", ["kind"] = "Tür", ["productId"] = "Ürün", ["quantity"] = "Miktar", ["unitPrice"] = "Birim fiyat",
            ["discountKind"] = "İndirim türü", ["discountValue"] = "İndirim", ["taxRatePercent"] = "Vergi oranı (%)", ["role"] = "Rol", ["unitCost"] = "Maliyet",
            ["propertySummary"] = "Özellikler",
        }, "name")
        {
            References = new Dictionary<string, string> { ["quoteId"] = Entities.Quote, ["productId"] = Entities.Product },
        },
        new(Entities.SalesTarget, "Satış hedefi (CRM)", Permissions.SalesTargetsRead, new Dictionary<string, string>
        {
            ["metric"] = "Metrik", ["scopeType"] = "Kapsam", ["scopeUserId"] = "Kullanıcı", ["scopeTeamId"] = "Ekip", ["currency"] = "Para birimi", ["periodStart"] = "Dönem başı",
            ["periodEnd"] = "Dönem sonu", ["value"] = "Hedef", ["revisionNo"] = "Sürüm", ["note"] = "Not",
        }, "metric")
        {
            UserFields = ["scopeUserId"],
        },
        new(Entities.ForecastSubmission, "Satış tahmini (CRM)", Permissions.ForecastsRead, new Dictionary<string, string>
        {
            ["periodKind"] = "Dönem türü", ["periodStart"] = "Dönem başı", ["periodEnd"] = "Dönem sonu", ["scopeType"] = "Kapsam", ["scopeUserId"] = "Kullanıcı",
            ["reportingCurrency"] = "Raporlama para birimi", ["versionNo"] = "Sürüm", ["status"] = "Durum", ["previousSubmissionId"] = "Önceki sürüm",
            ["note"] = "Not", ["submittedAt"] = "Sunulma", ["submittedBy"] = "Sunan", ["lockedAt"] = "Kilitlenme", ["lockedBy"] = "Kilitleyen",
            ["reopenReason"] = "Yeniden açma gerekçesi", ["returnReason"] = "Geri çekme gerekçesi", ["realizedAtLock"] = "Kilit anındaki gerçekleşen", ["realizedPartial"] = "Gerçekleşen kısmi",
            ["refreshedAt"] = "Yenilenme", ["changedAt"] = "Son değişiklik",
        }, "periodStart")
        {
            UserFields = ["scopeUserId", "submittedBy", "lockedBy"],
            References = new Dictionary<string, string> { ["previousSubmissionId"] = Entities.ForecastSubmission },
        },
        new(Entities.LeadForm, "Müşteri adayı formu (CRM)", Permissions.LeadFormsManage, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["formKey"] = "Form kimliği", ["isActive"] = "Aktif", ["defaultOwnerId"] = "Varsayılan sorumlu",
            ["allowedOrigins"] = "İzinli kaynaklar", ["serverOnly"] = "Yalnızca sunucudan", ["secretRotatedAt"] = "Sır yenilenme",
        }, "name")
        {
            UserFields = ["defaultOwnerId"],
        },
        new(Entities.LeadScoreRule, "Müşteri adayı puan kuralı (CRM)", Permissions.LeadScoringManage, new Dictionary<string, string>
        {
            ["name"] = "Ad", ["description"] = "Açıklama", ["isActive"] = "Etkin", ["field"] = "Alan", ["operator"] = "Karşılaştırma",
            ["value"] = "Değer", ["points"] = "Puan",
        }, "name"),
        new(Entities.Lead, "Müşteri adayı (CRM)", Permissions.LeadsRead, new Dictionary<string, string>
        {
            ["leadNumber"] = "Müşteri adayı no", ["subject"] = "Konu", ["description"] = "Açıklama", ["status"] = "Durum", ["statusReason"] = "Durum gerekçesi",
            ["priority"] = "Öncelik", ["firstName"] = "Ad", ["lastName"] = "Soyad", ["companyName"] = "Firma adı", ["email"] = "E-posta",
            ["phone"] = "Telefon", ["jobTitle"] = "Unvan", ["website"] = "Web sitesi", ["country"] = "Ülke", ["city"] = "Şehir",
            ["companyId"] = "Mevcut firma", ["contactId"] = "Mevcut kişi", ["productInterest"] = "İlgilenilen ürün/hizmet",
            ["serviceScope"] = "Hizmet kapsamı", ["needDescription"] = "İhtiyaç", ["estimatedBudget"] = "Tahmini bütçe", ["currency"] = "Para birimi",
            ["targetPurchaseDate"] = "Hedef satın alma tarihi", ["industry"] = "Sektör", ["source"] = "Kaynak", ["sourceDetail"] = "Kaynak ayrıntısı",
            ["referrer"] = "Yönlendiren", ["externalSource"] = "Dış kaynak", ["externalSubmissionId"] = "Dış gönderim no",
            ["utmSource"] = "UTM kaynak", ["utmMedium"] = "UTM ortam", ["utmCampaign"] = "UTM kampanya", ["campaignId"] = "Kampanya", ["firstReceivedAt"] = "İlk geliş",
            ["ownerId"] = "Sorumlu", ["assignedAt"] = "Atanma", ["firstContactAt"] = "İlk temas", ["followUpAt"] = "Takip tarihi",
            ["qualifiedAt"] = "Nitelendirilme", ["disqualifiedAt"] = "Elenme", ["disqualificationReason"] = "Eleme nedeni",
            ["convertedAt"] = "Dönüşüm", ["convertedBy"] = "Dönüştüren", ["convertedCompanyId"] = "Dönüşüm firması",
            ["convertedContactId"] = "Dönüşüm kişisi", ["convertedOpportunityId"] = "Dönüşüm fırsatı", ["score"] = "Puan",
        }, "subject")
        {
            UserFields = ["ownerId", "convertedBy"],
            References = new Dictionary<string, string>
            {
                ["companyId"] = Entities.Company, ["contactId"] = Entities.Contact, ["convertedCompanyId"] = Entities.Company,
                ["convertedContactId"] = Entities.Contact, ["convertedOpportunityId"] = Entities.Opportunity, ["campaignId"] = ExternalEntities.Campaign,
            },
        },
    ];

    /// <summary>
    /// Ortak kayıtlar (ADR-0006): firma ve kişi izinleri, firmalar ve kişiler tarafların ve ortak kişilerin uzantısı olduğu
    /// için ortak kaydı da açar. Firma silinince taraf kalır; taraf, CRM firması varken silinemez.
    /// </summary>
    IReadOnlyList<SharedRecordAccess> IModule.SharedRecordAccess { get; } =
    [
        new(SharedEntities.Party, Permissions.CompaniesRead, Permissions.CompaniesWrite),
        new(SharedEntities.Person, Permissions.ContactsRead, Permissions.ContactsWrite),

        // Firmanın ilişki rolündeki durumu (ADR-0029 K9) firmayla aynı izinlerle ve aynı kapsam kuralıyla açılır.
        new(SharedEntities.PartyRelationship, Permissions.CompaniesRead, Permissions.CompaniesWrite),
    ];

    IReadOnlyList<SharedRecordReference> IModule.SharedRecordReferences { get; } =
    [
        new(SharedEntities.Party, Entities.Company, "partyId", "CRM firması"),
        new(SharedEntities.Person, Entities.Contact, "personId", "CRM kişisi"),
    ];

    /// <summary>
    /// Aktivite tamamlanınca Lead'in ilk temasını işler (yalnızca Lead aktiviteleri; sistem adına, audit'li). Abone idempotenttir:
    /// aynı olay tekrar gelse de ilk temas yalnızca daha erken bir temas bulunursa değişir.
    /// </summary>
    /// <summary>
    /// Zamanlanmış iş (ADR-0046): host'taki tek zamanlayıcı 5 dakikada bir, CRM modülü yazılabilir olan her tenant için teklif süre dolumu turunu çalıştırır.
    /// Yapılandırma <c>Jobs:crm.quote-expiry</c>; eski <c>QuoteExpiry</c> bölümü okunmaya devam eder.
    /// Müşteri adayı puanlarını kural değişikliğinden sonra yeniden hesaplayan iş (ADR-0050 dilim 1b) de 5 dakikada bir çalışır; yapılandırma <c>Jobs:crm.lead-scoring</c>.
    /// </summary>
    IReadOnlyList<ModuleJobDefinition> IModule.Jobs { get; } =
    [
        ModuleJobDefinition.For<QuoteExpiryJob>(QuoteExpiryJob.JobKey, TimeSpan.FromSeconds(300), QuoteExpiryJob.Identity) with { LegacySection = "QuoteExpiry" },
        // Eski teklif PDF'lerini ortak dosya deposuna kopyalar (ADR-0040); geçicidir, içerik sütunu düşürülürken kaldırılır.
        ModuleJobDefinition.For<QuoteDocumentMove>(QuoteDocumentMove.JobKey, TimeSpan.FromSeconds(300), QuoteDocumentMove.Identity),
        ModuleJobDefinition.For<LeadScoreJob>(LeadScoreJob.JobKey, TimeSpan.FromMinutes(5), LeadScoreJob.Identity),
        ModuleJobDefinition.For<CustomerClassificationJob>(CustomerClassificationJob.JobKey, TimeSpan.FromHours(1), CustomerClassificationJob.Identity)
            with { BusyInterval = TimeSpan.FromSeconds(30) },
        ModuleJobDefinition.For<DuplicateScanCleanupJob>(DuplicateScanCleanupJob.JobKey, TimeSpan.FromHours(24), DuplicateScanCleanupJob.Identity),
        ModuleJobDefinition.For<EmailBccCleanupJob>(EmailBccCleanupJob.JobKey, TimeSpan.FromHours(1), EmailBccCleanupJob.Identity),
        // CRM aktivitelerini bağlı Google ve Outlook takvimlerine yazar; firma açtıysa takvimdeki değişikliği sahibin yetkisiyle aktiviteye döndürür.
        ModuleJobDefinition.For<CalendarSyncJob>(CalendarSyncJob.JobKey, TimeSpan.FromSeconds(300), CalendarSyncJob.Identity)
            with { AllowsOwnerAuthority = true, LockKey = CalendarSyncJob.JobKey, LockWait = TimeSpan.FromSeconds(5) },
        // Sağlayıcıdan anlık bildirim alan bağlantıları hemen eşitler. Aynı kilit: iki iş aynı bağlantıyı aynı anda işlemez. Yoğun aralık
        // yalnız işi kuyruk işi yapar (15 saniyelik aralık 30 saniyelik alt sınıra takılmaz); iş "sırada var" bildirmez.
        ModuleJobDefinition.For<CalendarNotifyJob>(CalendarNotifyJob.JobKey, TimeSpan.FromSeconds(15), CalendarSyncJob.Identity)
            with { BusyInterval = TimeSpan.FromSeconds(5), AllowsOwnerAuthority = true, LockKey = CalendarSyncJob.JobKey },
        // Zamanlı ve yinelenen toplu silme (ADR-0072): sahibin yetkisiyle çalışır. Salt okunur lisansta da çağrılır (RequiresWritableModule kapalı): iş
        // sahip yetkisi çağrısında "module-not-writable" ile durdurulur ve sahibe haber verilir; sessizce takılı kalmaz.
        ModuleJobDefinition.For<BulkDeleteScheduledJob>(BulkDeleteScheduledJob.JobKey, TimeSpan.FromSeconds(60), BulkDeleteScheduledJob.Identity, requiresWritableModule: false)
            with { BusyInterval = TimeSpan.FromSeconds(5), AllowsOwnerAuthority = true },
        ModuleJobDefinition.For<BulkDeleteHistoryCleanupJob>(BulkDeleteHistoryCleanupJob.JobKey, TimeSpan.FromHours(24), BulkDeleteHistoryCleanupJob.Identity),
    ];

    IReadOnlyList<EventSubscription> IModule.EventSubscriptions { get; } =
    [
        // Herkese açık Lead toplama ucunun sistem kimliği: olay işlemez, yalnızca "crm.lead-intake" kimliğinin izinlerini tanımlar
        // (web formu isteği oturumsuzdur; Lead'i bu dar izinlerle, sistem adına ve audit'te bu anahtarla oluşturur).
        EventSubscription.For<LeadIntakeAnchor>(
            "crm.lead-intake",
            [DomainEventTypes.RecordDeleted],
            [Entities.LeadForm],
            [Permissions.LeadsRead, Permissions.LeadsCreate, Permissions.LeadFormsManage]),
        // Gelen posta hedefi (ADR-0067): posta kutusundaki ileti müşteri adayı açar. Yalnızca okuma (aynı e-postalı açık aday ve tekrar araması)
        // ve oluşturma; atama, düzenleme, nitelendirme yoktur (sahip kutunun sorumlu üyesidir, kendi adına açmak atama izni istemez).
        EventSubscription.For<CrmInboundMailAnchor>(
            CrmMailTarget.SubscriptionKey,
            [DomainEventTypes.RecordDeleted],
            [Entities.Lead],
            [Permissions.LeadsRead, Permissions.LeadsCreate]),
        // Herkese açık müşteri teklif sayfasının sistem kimliği (ADR-0019): yalnızca belirteçle bağlı olduğu teklife karar yazar.
        EventSubscription.For<QuoteCustomerAnchor>(
            "crm.quote-customer",
            [DomainEventTypes.RecordDeleted],
            [Entities.Quote],
            [Permissions.QuotesRead, Permissions.QuotesRecordDecision]),
        // BCC ile e-posta eşitleme (ADR-0067 hedefi): ileti sahibinin kapsamındaki firma ve kişileri okur, iletiyi ve bağlarını yazar. Gerçek
        // görünürlük denetimi sahibin kendi kimliğiyle ayrıca yapılır (INotificationRecipients.ReadRecordAsync); dilim 2b'de izinler use/manage olur.
        EventSubscription.For<CrmInboundBccAnchor>(
            CrmBccMailTarget.SubscriptionKey,
            [DomainEventTypes.RecordDeleted],
            [Entities.EmailBccMessage],
            [Permissions.CompaniesRead, Permissions.ContactsRead, Permissions.EmailBccUse]),
        // Herkese açık takvim aboneliği (ICS) sistem kimliği: yalnızca aktivite okur.
        EventSubscription.For<CalendarFeedAnchor>(
            "crm.calendar-feed",
            [DomainEventTypes.RecordDeleted],
            [Entities.CalendarFeed],
            [Permissions.ActivitiesRead]),
        // Anlık takvim bildirimi ucunun tenant kapsamı: izin taşımaz.
        EventSubscription.For<CalendarNotifyAnchor>(
            CalendarNotifyPublicEndpoints.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.CalendarConnection],
            []),
        // Teklif yaşam döngüsü yan etkileri (ADR-0019 dilim 7): kabulde fırsat kazanma, sunumda takip aktivitesi (ikisi de ayarlı).
        EventSubscription.For<QuoteLifecycleSubscriber>(
            "crm.quote-lifecycle",
            [DomainEventTypes.RecordUpdated],
            [Entities.Quote],
            [Permissions.QuotesRead, Permissions.CompaniesRead, Permissions.OpportunitiesRead, Permissions.OpportunityAmountsRead, Permissions.OpportunitiesWrite, Permissions.OpportunitiesClose, Permissions.ActivitiesRead, Permissions.ActivitiesWrite]),
        // Kalem değişince teklifin genel onayı geçersizleşir (ADR-0061): genel toplam kalem deposunda hesaplanır, teklif olayına girmez.
        EventSubscription.For<QuoteLineApprovalSubscriber>(
            "crm.quote-line-approval",
            [DomainEventTypes.RecordCreated, DomainEventTypes.RecordUpdated, DomainEventTypes.RecordDeleted],
            [Entities.QuoteLine],
            [Permissions.QuotesRead]) with { Ordered = false },
        // Başlıktaki belge indirimi toplamı değiştirince aynı abone "teklif toplamı değişti" olayını yayınlar (ADR-0061 dilim 2).
        EventSubscription.For<QuoteLineApprovalSubscriber>(
            "crm.quote-totals",
            [DomainEventTypes.RecordUpdated],
            [Entities.Quote],
            [Permissions.QuotesRead]) with { Ordered = false },
        // Zamanlanmış süre dolumu işinin sistem kimliği: olay işlemez, yalnızca izinlerini tanımlar.
        // Diğer modüllerin zamanlanmış işleri (ör. sözleşme yenileme hatırlatması) için takip aktivitesi açan sistem kimliği: yalnızca aktivite izinleri.
        EventSubscription.For<CrmFollowUpAnchor>(
            "crm.follow-up",
            [DomainEventTypes.RecordDeleted],
            [Entities.Activity],
            [Permissions.ActivitiesRead, Permissions.ActivitiesWrite]),
        // Eski teklif belgesi taşıma işinin sistem kimliği: olay işlemez, yalnızca izinlerini tanımlar.
        EventSubscription.For<QuoteDocumentMoveAnchor>(
            QuoteDocumentMove.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.Quote],
            [Permissions.QuotesRead]),
        EventSubscription.For<QuoteExpiryAnchor>(
            QuoteExpiryJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.Quote],
            [Permissions.QuotesRead, Permissions.QuotesRecordDecision, Permissions.CompaniesRead, Permissions.OpportunitiesRead, Permissions.ActivitiesRead, Permissions.ActivitiesWrite]),
        EventSubscription.For<LeadFirstContactSubscriber>(
            "crm.lead-first-contact",
            [DomainEventTypes.RecordCreated, DomainEventTypes.RecordUpdated],
            [Entities.Activity],
            [Permissions.ActivitiesRead, Permissions.ActivitiesViewPrivate, Permissions.LeadsRead, Permissions.LeadsUpdate]),
        // Tamamlanan fırsat aktivitesinden son müşteri etkileşimini işler; yalnızca bu tek alanı yazar.
        EventSubscription.For<OpportunityInteractionSubscriber>(
            "crm.opportunity-interaction",
            [DomainEventTypes.RecordCreated, DomainEventTypes.RecordUpdated],
            [Entities.Activity],
            [Permissions.ActivitiesRead, Permissions.ActivitiesViewPrivate, Permissions.OpportunitiesRead, Permissions.OpportunitiesWrite]),
        // Toplu yeniden puanlama işinin (ADR-0050 dilim 1b) sistem kimliği: olay işlemez. Atama izni yalnızca sorumlusu boş adayları
        // (atama havuzu) görmek içindir; iş sorumlu ya da durum yazmaz, boş değerli güncellemeyle puanı yeniden hesaplatır.
        EventSubscription.For<LeadScoreJobAnchor>(
            LeadScoreJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.LeadScoreRule],
            [Permissions.LeadsRead, Permissions.LeadsUpdate, Permissions.LeadsAssign]),
        // Otomatik müşteri sınıfı işinin sistem kimliği: olay işlemez. Firmaları okur ve sınıfı değişeni kayıt boru hattından yazar.
        EventSubscription.For<CustomerClassificationJobAnchor>(
            CustomerClassificationJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.SegmentationPolicy],
            [Permissions.CompaniesRead, Permissions.CompaniesWrite]),
        // Toplu mükerrer taraması temizleme işinin (ADR-0013 eki, dilim 2) sistem kimliği: olay işlemez. Yalnızca eski tarama sonuçlarını siler;
        // kayıt boru hattına girmeyen salt sistem tablosunda çalıştığı için kayıt izni gerekmez, çapa yalnızca kimliği tanımlar.
        EventSubscription.For<DuplicateScanCleanupJobAnchor>(
            DuplicateScanCleanupJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.DuplicateRule],
            [Permissions.DuplicateScansRun]),
        // Zamanlı toplu silme işinin sistem kimliği (ADR-0072): olay işlemez. Yalnızca toplu silme işi ve çalışma satırlarını yönetir (bayat devralma,
        // durdurma, durum güncelleme); kayıtları SİLMEZ: silme sahibin yetkisiyle sahip kapsamında yapılır, bu yüzden kayıt izni yoktur.
        EventSubscription.For<BulkDeleteJobAnchor>(
            BulkDeleteScheduledJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.BulkDelete],
            [Permissions.BulkDeletesRun, Permissions.BulkDeletesRead]),
        // Toplu silme geçmişi temizlik işinin sistem kimliği: olay işlemez; salt sistem tablolarını temizler.
        EventSubscription.For<BulkDeleteHistoryCleanupAnchor>(
            BulkDeleteHistoryCleanupJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.BulkDelete],
            [Permissions.BulkDeletesRun]),
        // BCC temizlik işinin sistem kimliği: olay işlemez. Süresi dolan eşleşmeyen iletileri ve eski iptal adresleri toplu siler, etkin olmayan
        // üyenin adresini kapatır; kayıt boru hattına girmediği için çapa yalnızca kimliği tanımlar.
        EventSubscription.For<EmailBccCleanupJobAnchor>(
            EmailBccCleanupJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.EmailBccAddress],
            [Permissions.EmailBccManage]),
        // Takvim eşitleme işinin sistem kimliği: olay işlemez. Aktiviteleri okur, üyeliği biten ya da izni geçersiz bağlantıyı günceller.
        EventSubscription.For<CalendarSyncJobAnchor>(
            CalendarSyncJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.CalendarConnection],
            [Permissions.ActivitiesRead]),
        // Davranış puanı (ADR-0050 dilim 2): adaya bağlı aktivite değişince adayın puanını hemen yeniden hesaplar; yalnızca puan değişecekse
        // boş değerli güncelleme yazar. İzinler toplu işle aynıdır (havuzdaki aday için atama izni).
        EventSubscription.For<LeadBehaviorScoreSubscriber>(
            LeadBehaviorScoreSubscriber.Key,
            [DomainEventTypes.RecordCreated, DomainEventTypes.RecordUpdated, DomainEventTypes.RecordDeleted],
            [Entities.Activity],
            [Permissions.LeadsRead, Permissions.LeadsUpdate, Permissions.LeadsAssign]),
    ];

    /// <summary>Tenant ayar anahtarları.</summary>
    public static class SettingKeys
    {
        /// <summary>Kapalı bölüm anahtarları, virgülle (ADR-0062).</summary>
        public const string FeaturesDisabled = "crm.features.disabled";

        /// <summary>Takvim aboneliği (ICS) açık mı (varsayılan evet); kapalıyken üretme 409, herkese açık uç 404 döner.</summary>
        public const string CalendarFeedEnabled = "crm.calendar-feed.enabled";

        /// <summary>Harici takvim eşitleme açık mı (varsayılan hayır); kapalıyken bağlanılamaz, durum ve kesme çalışır.</summary>
        public const string CalendarSyncEnabled = "crm.calendar-sync.enabled";
        public const string CalendarSyncInboundEnabled = "crm.calendar-sync.inbound.enabled";
        public const string CalendarSyncInboundCreateEnabled = "crm.calendar-sync.inbound.create.enabled";

        /// <summary>BCC ile e-posta eşitleme açık mı (varsayılan hayır, dilim 2b ayar tanımını ekler); kapalıyken gelen BCC iletisi sessizce yok sayılır.</summary>
        public const string EmailBccEnabled = "crm.email-bcc.enabled";

        /// <summary>BCC adreslerinin üretildiği gelen posta kutusunun adresi (ör. eposta@firma.com); boşsa adres üretilemez.</summary>
        public const string EmailBccMailbox = "crm.email-bcc.mailbox";
        public const string LeadFirstContactTargetHours = "crm.lead.first-contact-target-hours";
        public const string DuplicateDetectionOnSave = "crm.duplicate-detection.on-save";
        public const string DuplicateDetectionOnLeadConvert = "crm.duplicate-detection.on-lead-convert";
        public const string DuplicateDetectionOnImport = "crm.duplicate-detection.on-import";
        public const string OpportunityStageRequirements = "crm.opportunity.stage-requirements";
        public const string OpportunityStageProbabilities = "crm.opportunity.stage-probabilities";
        public const string OpportunityStaleDays = "crm.opportunity.stale-days";
        public const string QuoteApprovalDiscountPercent = "crm.quote.approval-discount-percent";
        public const string QuoteApprovalGrossAbove = "crm.quote.approval-gross-above";
        public const string QuoteDefaultValidityDays = "crm.quote.default-validity-days";
        public const string QuoteAllowSelfApproval = "crm.quote.allow-self-approval";
        public const string QuoteSellerDetails = "crm.quote.seller-details";
        public const string QuoteFooterNote = "crm.quote.footer-note";
        public const string QuoteOnAcceptWinOpportunity = "crm.quote.on-accept-win-opportunity";
        public const string QuoteFollowUpDays = "crm.quote.follow-up-days";
        public const string QuoteExpiryReminderDays = "crm.quote.expiry-reminder-days";
        public const string QuoteSyncOpportunityAmount = "crm.quote.sync-opportunity-amount";
        public const string QuoteApprovalReminderHours = "crm.quote.approval-reminder-hours";
        public const string QuoteReplyReminderDays = "crm.quote.reply-reminder-days";
        public const string FiscalYearStartMonth = "crm.reporting.fiscal-year-start-month";
        public const string ForecastCommitMinProbability = "crm.forecast.commit-min-probability";
        public const string ForecastBestCaseMinProbability = "crm.forecast.best-case-min-probability";
    }

    /// <summary>CRM uç noktaları (<c>/api/crm</c>) modüldedir (ADR-0046); grup host tarafından açılır.</summary>
    public void MapEndpoints(IEndpointRouteBuilder routes) => CrmEndpoints.MapEndpoints(routes);

    /// <summary>
    /// Herkese açık uçlar: müşteri adayı formu (<c>/api/public/lead-forms/{tenant}/{formKey}</c>; form anahtarı, izinli kaynak, sır, hız sınırı) ve teklif
    /// müşteri sayfası (<c>/api/public/quotes/{tenant}</c>; bağlantı belirteci, hız ve gövde sınırı).
    /// </summary>
    public void MapPublicEndpoints(IEndpointRouteBuilder routes)
    {
        LeadIntakeEndpoints.MapPublic(routes);
        QuoteSharingEndpoints.MapPublic(routes);
        CalendarFeedPublicEndpoints.MapPublic(routes);
        CalendarNotifyPublicEndpoints.MapPublic(routes);
    }

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<Modulix.Modules.Crm.Opportunities.IOpportunityPolicyProvider, OpportunityPolicyProvider>();
        services.AddLeadIntakeRateLimit();
        services.AddQuotePublicRateLimit();
        services.AddCalendarFeedRateLimit();
        services.AddScoped<Activities.ICalendarFeedReader, Activities.CalendarFeedReader>();
        services.AddScoped<CalendarFeedAnchor>();
        services.AddScoped<Modulix.Modules.Crm.Quotes.IQuotePolicyProvider, QuotePolicyProvider>();
        services.AddScoped<QuoteDocumentService>();
        services.AddScoped<QuoteLinePropertyService>();
        services.AddScoped<QuoteDelivery>();
        services.AddScoped<Modulix.Modules.Crm.Reporting.ISalesReportingPolicyProvider, SalesReportingPolicyProvider>();
        services.AddScoped<LeadScoreJob>();
        services.AddScoped<CustomerClassWriteSlot>();
        services.AddScoped<CustomerClassificationJob>();
        services.AddScoped<CustomerClassificationJobAnchor>();
        services.AddScoped<LeadScoreJobAnchor>();
        services.AddScoped<DuplicateScanCleaner>();
        services.AddScoped<IPendingWorkProvider, BulkDeletePendingProvider>();
        services.AddScoped<DuplicateScanCleanupJob>();
        services.AddScoped<DuplicateScanCleanupJobAnchor>();
        services.AddScoped<LeadScoreReader>();
        services.AddScoped<LeadBehaviorScoreSubscriber>();
        services.AddScoped<CrmStoreContext>();
        services.AddScoped<ISharedRecordVisibility, CrmSharedRecordVisibility>();
        services.AddScoped<IRecordStore, CompanyRecordStore>();
        services.AddScoped<IRecordStore, ContactRecordStore>();
        services.AddScoped<IRecordStore, CompanyContactRecordStore>();
        services.AddScoped<IRecordStore, LocationRecordStore>();
        services.AddScoped<IRecordStore, AddressRecordStore>();
        services.AddScoped<IRecordStore, CompanyContactPointRecordStore>();
        services.AddScoped<IRecordStore, PersonContactPointRecordStore>();
        services.AddScoped<IRecordStore, CompanyRelationRecordStore>();
        services.AddScoped<IRecordStore, OpportunityRecordStore>();
        services.AddScoped<IRecordStore, ProductCategoryRecordStore>();
        services.AddScoped<IRecordStore, MeasureUnitRecordStore>();
        services.AddScoped<IRecordStore, UnitGroupRecordStore>();
        services.AddScoped<IRecordStore, ProductRecordStore>();
        services.AddScoped<IRecordStore, TaxRateRecordStore>();
        services.AddScoped<IRecordStore, PriceListRecordStore>();
        services.AddScoped<IRecordStore, SegmentationRecordStore>();
        services.AddScoped<SegmentationReader>();
        services.AddScoped<IRecordStore, PriceListItemRecordStore>();
        services.AddScoped<IRecordStore, SurchargeRuleRecordStore>();
        services.AddScoped<IRecordStore, ProductComponentRecordStore>();
        services.AddScoped<IRecordStore, ProductRelationshipRecordStore>();
        services.AddScoped<IRecordStore, ProductFamilyPropertyRecordStore>();
        services.AddScoped<IRecordStore, ProductFamilyPropertyOptionRecordStore>();
        services.AddScoped<IRecordStore, ProductFamilyPropertyOverrideRecordStore>();
        services.AddScoped<IRecordStore, DiscountPolicyRecordStore>();
        services.AddScoped<IRecordStore, DiscountListRecordStore>();
        services.AddScoped<IRecordStore, DiscountListRangeRecordStore>();
        services.AddScoped<IRecordStore, QuoteRecordStore>();
        services.AddScoped<IRecordStore, QuoteLineRecordStore>();
        services.AddScoped<IRecordStore, QuoteApprovalRuleRecordStore>();
        services.AddScoped<IRecordStore, QuoteApprovalDelegationRecordStore>();
        services.AddScoped<CalendarFeedWriteSlot>();
        services.AddScoped<IRecordStore, CalendarFeedRecordStore>();
        services.AddScoped<Activities.ICalendarFeeds, Activities.CalendarFeeds>();
        // Başarılı yanıt gövdesi sınırlıdır: aşan yanıt ağ hatası sayılır.
        static void ConfigureCalendarClient(HttpClient client)
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            // Yazma yanıtı olayın tamamını (gövde dahil) taşır; sınır bunu karşılayacak kadar geniştir.
            client.MaxResponseContentBufferSize = 8 * 1024 * 1024;
        }

        services.AddHttpClient(Activities.GoogleCalendarOAuthClient.ClientName, ConfigureCalendarClient)
            .RedactLoggedHeaders(["Authorization"]);
        services.AddHttpClient(Activities.MicrosoftCalendarOAuthClient.ClientName, ConfigureCalendarClient)
            .RedactLoggedHeaders(["Authorization"]);
        services.AddScoped<Activities.ICalendarProvider, Activities.GoogleCalendarOAuthClient>();
        services.AddScoped<Activities.ICalendarProvider, Activities.MicrosoftCalendarOAuthClient>();
        services.AddScoped<CalendarConnectionWriteSlot>();
        services.AddScoped<CalendarActivityWriteSlot>();
        services.AddScoped<IRecordStore, CalendarConnectionRecordStore>();
        services.AddScoped<Activities.ICalendarConnections, Activities.CalendarConnections>();
        services.AddScoped<CalendarInbound>();
        services.AddScoped<CalendarSynchronizer>();
        services.AddScoped<CalendarSyncJob>();
        services.AddScoped<CalendarSyncJobAnchor>();
        services.AddScoped<CalendarNotifyJob>();
        services.AddScoped<CalendarNotifyAnchor>();
        services.AddScoped<CalendarNotifications>();
        services.AddCalendarNotifyRateLimit();
        services.AddScoped<QuoteWorkflowGate>();
        services.AddScoped<QuoteReader>();
        services.AddScoped<Modulix.Core.Contracts.Localization.IRecordCorrespondent, Lifecycle.CrmRecordCorrespondent>();
        services.AddScoped<IRecordLineItems, Lifecycle.CrmQuoteLineItems>();
        services.AddScoped<IQuoteWorkflow, QuoteWorkflow>();
        services.AddScoped<IQuoteSharing, QuoteSharing>();
        services.AddScoped<IQuoteComparison, QuoteComparisonService>();
        services.AddScoped<IQuoteSurcharges, QuoteSurchargeService>();
        services.AddScoped<IQuoteReport, QuoteReport>();
        services.AddScoped<QuoteMarkers>();
        services.AddScoped<IQuoteExpiry, QuoteExpiry>();
        services.AddScoped<QuoteExpiryJob>();
        services.AddScoped<QuoteDocumentMove>();
        services.AddScoped<QuoteDocumentMoveAnchor>();
        services.AddScoped<IAcceptedQuoteSource, AcceptedQuoteSource>();
        services.AddScoped<ISaleCatalog, SaleCatalog>();
        services.AddScoped<IQuoteOpportunitySync, QuoteOpportunitySync>();
        services.AddScoped<IQuoteOpportunityLineImporter, QuoteOpportunityLineImporter>();
        services.AddScoped<QuoteLifecycleSubscriber>();
        services.AddScoped<QuoteLineApprovalSubscriber>();
        services.AddScoped<QuoteExpiryAnchor>();
        services.AddScoped<IQuoteCustomerPortal, QuoteCustomerPortal>();
        services.AddScoped<QuoteCustomerAnchor>();
        services.AddScoped<IPriceCalculator, PriceCalculator>();
        services.AddScoped<IPriceItemResolver, PriceItemResolver>();
        services.AddScoped<ProductRelatedService>();
        services.AddScoped<FamilyPropertyService>();
        services.AddScoped<IRecordStore, SalesTargetRecordStore>();
        services.AddScoped<IRecordStore, ForecastSubmissionRecordStore>();
        services.AddScoped<IRecordStore, ForecastItemRecordStore>();
        services.AddScoped<IRecordStore, SalesTargetRevisionRecordStore>();
        services.AddScoped<IRecordStore, ForecastAdjustmentRecordStore>();
        services.AddScoped<ForecastWorkflowGate>();
        services.AddScoped<SalesOpportunityReader>();
        services.AddScoped<SalesPlanningData>();
        services.AddScoped<SalesTargetScope>();
        services.AddScoped<ISalesOverview, SalesOverview>();
        services.AddScoped<IMyDay, MyDay>();
        services.AddScoped<ISalesAnalytics, SalesAnalytics>();
        services.AddScoped<ISalesTargetTree, SalesTargetTreeService>();
        services.AddScoped<IForecastWorkflow, ForecastWorkflow>();
        services.AddScoped<IRecordStore, OpportunityContactRecordStore>();
        services.AddScoped<IRecordStore, OpportunityCompetitorRecordStore>();
        services.AddScoped<IRecordStore, OpportunityLineRecordStore>();
        services.AddScoped<IRecordStore, CompetitorRecordStore>();
        services.AddScoped<IRecordStore, SalesDocumentRecordStore>();
        services.AddScoped<IRecordStore, SalesDocumentLinkRecordStore>();
        services.AddScoped<SequenceWorkflowGate>();
        services.AddScoped<SequenceProgress>();
        services.AddScoped<SequenceEmailRecipients>();
        services.AddScoped<ISequenceWorkflow, SequenceWorkflow>();
        services.AddScoped<IMyWork, MyWork>();
        services.AddScoped<IRecordStore, SalesSequenceRecordStore>();
        services.AddScoped<IRecordStore, SalesSequenceStepRecordStore>();
        services.AddScoped<IRecordStore, SalesSequenceEnrollmentRecordStore>();
        services.AddScoped<IRecordStore, LeadAssignmentRuleRecordStore>();
        services.AddScoped<IRecordStore, LeadAssignmentRuleMemberRecordStore>();
        services.AddScoped<IRecordStore, LeadAssignmentRuleTeamRecordStore>();
        services.AddScoped<IRecordStore, DuplicateRuleRecordStore>();
        services.AddScoped<IRecordStore, DuplicateRuleConditionRecordStore>();
        services.AddScoped<DuplicateRuleEngine>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Duplicates.ICrmDuplicateCheck, CrmDuplicateCheck>();
        services.AddScoped<DuplicateScanGate>();
        services.AddScoped<IRecordStore, DuplicateScanRecordStore>();
        services.AddScoped<IRecordStore, DuplicateDismissalRecordStore>();
        services.AddScoped<DuplicateRecordDirectory>();
        services.AddScoped<DuplicateScanService>();
        services.AddScoped<BulkDeleteGate>();
        services.AddScoped<IRecordStore, BulkDeleteJobRecordStore>();
        services.AddScoped<BulkDeleteService>();
        services.AddScoped<BulkDeleteMail>();
        services.AddScoped<BulkDeleteScheduler>();
        services.AddScoped<BulkDeleteScheduledJob>();
        services.AddScoped<BulkDeleteJobAnchor>();
        services.AddScoped<BulkDeleteHistoryCleaner>();
        services.AddScoped<BulkDeleteHistoryCleanupJob>();
        services.AddScoped<BulkDeleteHistoryCleanupAnchor>();
        services.AddScoped<QuickCampaignGate>();
        services.AddScoped<IRecordStore, QuickCampaignRecordStore>();
        services.AddScoped<IRecordStore, QuickCampaignTargetRecordStore>();
        services.AddScoped<QuickCampaignRunner>();
        services.AddScoped<QuickCampaignTargetMapper>();
        services.AddScoped<OpportunityWorkflowGate>();
        services.AddScoped<OpportunityHistoryReader>();
        services.AddScoped<IOpportunityWorkflow, OpportunityWorkflow>();
        services.AddScoped<IOpportunityReport, OpportunityReport>();
        services.AddScoped<OpportunityInteractionSubscriber>();
        services.AddScoped<IRecordStore, ActivityRecordStore>();
        services.AddScoped<IRecordStore, ActivityLinkRecordStore>();
        services.AddScoped<IRecordStore, ActivityParticipantRecordStore>();
        services.AddScoped<Modulix.Modules.Marketing.Contracts.ISegmentFieldSource, CrmSegmentFieldSource>();
        services.AddScoped<Modulix.Modules.Marketing.Contracts.ICampaignLeads, CrmCampaignLeads>();
        services.AddScoped<Modulix.Modules.Marketing.Contracts.ICampaignOpportunities, CrmCampaignOpportunities>();
        services.AddScoped<Modulix.Modules.Marketing.Contracts.ICampaignResponderVisibility, CrmCampaignResponders>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Sales.ICampaignReferences, CrmCampaignReferences>();
        services.AddScoped<Modulix.Modules.Marketing.Contracts.IRecipientResolver, CrmRecipientResolver>();
        services.AddScoped<Modulix.Modules.Marketing.Contracts.IAddressLookup>(sp => (CrmRecipientResolver)sp.GetRequiredService<Modulix.Modules.Marketing.Contracts.IRecipientResolver>());
        services.AddScoped<IActivityLinkTarget, CompanyLinkTarget>();
        services.AddScoped<IActivityLinkTarget, ContactLinkTarget>();
        services.AddScoped<IActivityLinkTarget, OpportunityLinkTarget>();
        services.AddScoped<IActivityLinkTarget, LeadLinkTarget>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Activities.IFollowUpActivities, CrmFollowUpActivities>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Activities.IFollowUpActivityLookup, CrmFollowUpActivityLookup>();
        // Ana bilgisayarın (API) sistem kimliği köprüsü bu doğrudan uygulamayı kendi CRM sistem kimliği altında çağırır (aşağıdaki "crm.follow-up" aboneliği).
        services.AddKeyedScoped<Modulix.Modules.Crm.Contracts.Activities.IFollowUpActivities, CrmFollowUpActivities>("direct");
        // Müşteri zaman çizelgesinin CRM kaynakları (E9); başka modüller kendi kaynağını aynı sözleşmeyle kaydeder.
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, ActivityTimelineSource>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, OpportunityTimelineSource>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, QuoteTimelineSource>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, LeadTimelineSource>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, EmailBccTimelineSource>();
        services.AddScoped<CrmFollowUpAnchor>();
        services.AddScoped<CrmFollowUpActivities>();
        services.AddScoped<CrmAutomationRecordSource>();
        services.AddScoped<CrmActivityRelationResolver>();
        services.AddScoped<Automation.CreateFollowUpAction>();
        services.AddScoped<IActivityLinkTarget, QuoteLinkTarget>();
        services.AddScoped<ActivityWorkflowGate>();
        services.AddScoped<IActivityWorkflow, ActivityWorkflow>();
        services.AddScoped<IRecordStore, LeadRecordStore>();
        services.AddScoped<IRecordStore, LeadFormRecordStore>();
        services.AddScoped<IRecordStore, LeadScoreRuleRecordStore>();
        services.AddScoped<ILeadIntake, LeadIntake>();
        services.AddScoped<IInboundMailTarget, CrmMailTarget>();
        services.AddScoped<IInboundMailTarget, CrmBccMailTarget>();
        services.AddScoped<CrmInboundBccAnchor>();
        services.AddScoped<EmailBccWriteSlot>();
        services.AddScoped<IRecordStore, EmailBccMessageRecordStore>();
        services.AddScoped<EmailBccAddressWriteSlot>();
        services.AddScoped<IRecordStore, EmailBccAddressRecordStore>();
        services.AddScoped<Lifecycle.IEmailBccAddresses, Lifecycle.EmailBccAddresses>();
        services.AddScoped<Lifecycle.IEmailBccInbox, Lifecycle.EmailBccInbox>();
        services.AddScoped<EmailBccCleaner>();
        services.AddScoped<EmailBccCleanupJob>();
        services.AddScoped<EmailBccCleanupJobAnchor>();
        services.AddScoped<CrmInboundMailAnchor>();
        services.AddScoped<ILeadFormAdmin, LeadFormAdmin>();
        services.AddScoped<LeadIntakeAnchor>();
        services.AddScoped<LeadWorkflowGate>();
        services.AddScoped<DuplicateRuleStatusGate>();
        services.AddScoped<CampaignLinkTrust>();
        services.AddScoped<ILeadQualificationRule, MinimumQualificationRule>();
        services.AddScoped<ILeadWorkflow, LeadWorkflow>();
        services.AddScoped<ILeadConversion, LeadConversion>();
        services.AddScoped<LeadFirstContactSubscriber>();
    }
}
