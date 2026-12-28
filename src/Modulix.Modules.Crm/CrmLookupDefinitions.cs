using Modulix.Core.Contracts.Modules;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm;

/// <summary>
/// CRM'in lookup alanları (ADR-0016): kullanıcının seçtiği N→1 referanslar. Teknik tanımlar kodda sabittir; firma yalnızca
/// "aranabilir" ayarını değiştirir. Hedefe erişim kayıt boru hattının kurallarıyla (izin, veri kapsamı) belirlenir.
/// Lookup olmayanlar: sistem alanları (sourceLeadId, convertedXxxId, createdBy, previousActivityId), kişi-firma ilişkisinin
/// birincil firma eşitlemesi, Lead'e aktivite bağı (üst kayıtta sabit) ve çoktan çoğa ilişkiler (kişi↔firma, aktivite katılımcıları).
/// </summary>
public static class CrmLookupDefinitions
{
    public const string ContactCompany = "crm.contact.company";
    public const string OpportunityCompany = "crm.opportunity.company";
    public const string OpportunityContact = "crm.opportunity.contact";
    public const string LeadCompany = "crm.lead.company";
    public const string LeadContact = "crm.lead.contact";
    public const string LeadCampaign = "crm.lead.campaign";
    public const string OpportunityCampaign = "crm.opportunity.campaign";
    public const string ActivityCompany = "crm.activity.company";
    public const string ActivityContact = "crm.activity.contact";
    public const string ActivityOpportunity = "crm.activity.opportunity";
    public const string LocationContact = "crm.location.contact";
    public const string CompanyContactContact = "crm.company-contact.contact";
    public const string CompanyRelationChild = "crm.company-relation.child";
    public const string CompanyOwner = "crm.company.owner";
    public const string ContactOwner = "crm.contact.owner";
    public const string OpportunityOwner = "crm.opportunity.owner";
    public const string LeadOwner = "crm.lead.owner";
    public const string ActivityOwner = "crm.activity.owner";
    public const string QuoteCompany = "crm.quote.company";
    public const string QuoteContact = "crm.quote.contact";
    public const string QuoteOpportunity = "crm.quote.opportunity";
    public const string QuotePriceList = "crm.quote.price-list";
    public const string QuoteOwner = "crm.quote.owner";
    public const string QuoteLineProduct = "crm.quote-line.product";
    public const string OpportunityPriceList = "crm.opportunity.price-list";
    public const string OpportunityLineProduct = "crm.opportunity-line.product";
    public const string OpportunityCompetitorCompetitor = "crm.opportunity-competitor.competitor";
    public const string QuoteRuleApprover = "crm.quote-approval-rule.approver";
    public const string QuoteDelegationFrom = "crm.quote-approval-delegation.from";
    public const string QuoteDelegationTo = "crm.quote-approval-delegation.to";

    public const string SalesDocumentLinkProduct = "crm.sales-document-link.product";
    public const string SalesDocumentLinkCompetitor = "crm.sales-document-link.competitor";

    private static readonly string[] CompanyLabel = ["name"];
    private static readonly string[] CompanySecondary = ["city", "taxNumber"];
    private static readonly string[] ContactLabel = ["firstName", "lastName"];
    private static readonly string[] ContactSecondary = ["title", "email"];

    private static LookupDefinition Company(string key, string source, string field, string title, bool defaultSearchable = true) =>
        new(key, source, field, title, LookupTargetKind.Record, CrmModule.Entities.Company)
        {
            LabelFields = CompanyLabel,
            SecondaryFields = CompanySecondary,
            SearchDescription = "Ad, vergi numarası, şehir, etiket, iletişim noktaları ve adresler",
            ViewPath = "crm/firmalar/{id}",
            DefaultSearchable = defaultSearchable,
        };

    private static LookupDefinition Contact(string key, string source, string field, string title, string? dependsOn = "companyId") =>
        new(key, source, field, title, LookupTargetKind.Record, CrmModule.Entities.Contact)
        {
            LabelFields = ContactLabel,
            SecondaryFields = ContactSecondary,
            SearchDescription = "Ad, soyad, e-posta ve iletişim noktaları",
            ViewPath = "crm/kisiler/{id}",
            DependsOnField = dependsOn,
            DependsOnFilter = dependsOn is null ? null : "relatedCompanyId",
            DependsOnHint = dependsOn is null ? null : "Firma seçiliyse kişiler o firmayla sınırlanır.",
        };

    /// <summary>
    /// Kampanya (ADR-0025): hedef Pazarlama modülünün kaydıdır. Arama ve etiket kayıt boru hattından, kullanıcının kampanya okuma izni ve veri kapsamıyla gelir;
    /// Pazarlama modülü kapalıysa ya da izin yoksa seçici boş kalır, kayıtlı bağ korunur.
    /// </summary>
    private static LookupDefinition Campaign(string key, string source) =>
        new(key, source, "campaignId", "Kampanya", LookupTargetKind.Record, CrmModule.ExternalEntities.Campaign)
        {
            LabelFields = ["name"],
            SecondaryFields = ["code"],
            SearchDescription = "Kampanya adı ve kodu",
            ViewPath = "pazarlama/kampanyalar/{id}",
        };

    private static LookupDefinition Owner(string key, string source, string title) =>
        new(key, source, "ownerId", title, LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
            PageSize = 20,
        };

    public static IReadOnlyList<LookupDefinition> All { get; } =
    [
        Company(ContactCompany, CrmModule.Entities.Contact, "companyId", "Firma"),
        Company(OpportunityCompany, CrmModule.Entities.Opportunity, "companyId", "Firma"),
        Contact(OpportunityContact, CrmModule.Entities.Opportunity, "contactId", "Kişi"),
        Company(LeadCompany, CrmModule.Entities.Lead, "companyId", "Mevcut firma"),
        Contact(LeadContact, CrmModule.Entities.Lead, "contactId", "Mevcut kişi"),
        Campaign(LeadCampaign, CrmModule.Entities.Lead),
        Campaign(OpportunityCampaign, CrmModule.Entities.Opportunity),
        Company(ActivityCompany, CrmModule.Entities.Activity, "companyId", "Firma"),
        Contact(ActivityContact, CrmModule.Entities.Activity, "contactId", "Kişi"),
        new(ActivityOpportunity, CrmModule.Entities.Activity, "opportunityId", "Fırsat", LookupTargetKind.Record, CrmModule.Entities.Opportunity)
        {
            LabelFields = ["title"],
            SecondaryFields = ["stage"],
            SearchDescription = "Fırsat başlığı",
            ViewPath = "crm/firsatlar",
            DependsOnField = "companyId",
            DependsOnFilter = "companyId",
            DependsOnHint = "Firma seçiliyse fırsatlar o firmayla sınırlanır.",
        },
        Contact(LocationContact, CrmModule.Entities.Location, "contactId", "Yetkili kişi"),
        Contact(CompanyContactContact, CrmModule.Entities.CompanyContact, "contactId", "Kişi", dependsOn: null),
        Company(CompanyRelationChild, CrmModule.Entities.CompanyRelation, "childCompanyId", "Bağlı firma"),
        Owner(CompanyOwner, CrmModule.Entities.Company, "Sorumlu"),
        Owner(ContactOwner, CrmModule.Entities.Contact, "Sorumlu"),
        Owner(OpportunityOwner, CrmModule.Entities.Opportunity, "Sorumlu"),
        Owner(LeadOwner, CrmModule.Entities.Lead, "Sorumlu"),
        Owner(ActivityOwner, CrmModule.Entities.Activity, "Sorumlu"),
        Company(QuoteCompany, CrmModule.Entities.Quote, "companyId", "Firma"),
        Contact(QuoteContact, CrmModule.Entities.Quote, "contactId", "Kişi"),
        new(QuoteOpportunity, CrmModule.Entities.Quote, "opportunityId", "Fırsat", LookupTargetKind.Record, CrmModule.Entities.Opportunity)
        {
            LabelFields = ["title"],
            SecondaryFields = ["stage"],
            SearchDescription = "Fırsat başlığı",
            ViewPath = "crm/firsatlar",
            DependsOnField = "companyId",
            DependsOnFilter = "companyId",
            DependsOnHint = "Firma seçiliyse fırsatlar o firmayla sınırlanır.",
        },
        new(QuotePriceList, CrmModule.Entities.Quote, "priceListId", "Fiyat listesi", LookupTargetKind.Record, CrmModule.Entities.PriceList)
        {
            LabelFields = ["name"],
            SecondaryFields = ["currency"],
            SearchDescription = "Fiyat listesi adı ve müşteri grubu",
            ViewPath = "crm/fiyat-listeleri",
            // Yalnızca teklifin para birimindeki listeler gelir; uyuşmayan liste kayıtta da reddedilir.
            DependsOnField = "currency",
            DependsOnFilter = "currency",
            // Fiyat hesabı yalnızca yayımlanmış listeden yapılır (PriceCalculator); kayıtta seçili eski liste kimlikten çözülmeye devam eder.
            FixedFilterName = "status",
            FixedFilterValue = PricingRules.ListPublished,
        },
        Owner(QuoteOwner, CrmModule.Entities.Quote, "Sorumlu"),
        new(QuoteRuleApprover, CrmModule.Entities.QuoteApprovalRule, "approverId", "Onaylayan", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
            PageSize = 20,
        },
        new(QuoteDelegationFrom, CrmModule.Entities.QuoteApprovalDelegation, "fromUserId", "Vekâlet veren", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
            PageSize = 20,
        },
        new(QuoteDelegationTo, CrmModule.Entities.QuoteApprovalDelegation, "toUserId", "Vekil", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
            PageSize = 20,
        },
        new(QuoteLineProduct, CrmModule.Entities.QuoteLine, "productId", "Ürün", LookupTargetKind.Record, CrmModule.Entities.Product)
        {
            LabelFields = ["name"],
            SecondaryFields = ["code"],
            SearchDescription = "Ürün kodu ve adı",
            ViewPath = "crm/urunler",
            // Pasif ya da taslak ürün teklif kalemine eklenemez (QuoteLineRecordStore); seçici yalnızca satılabilir (Aktif) ürünleri getirir.
            FixedFilterName = "status",
            FixedFilterValue = CatalogRules.StatusActive,
        },
        new(OpportunityPriceList, CrmModule.Entities.Opportunity, "priceListId", "Fiyat listesi", LookupTargetKind.Record, CrmModule.Entities.PriceList)
        {
            LabelFields = ["name"],
            SecondaryFields = ["currency"],
            SearchDescription = "Fiyat listesi adı ve müşteri grubu",
            ViewPath = "crm/fiyat-listeleri",
            // Yalnızca fırsatın para birimindeki listeler gelir; uyuşmayan liste kayıtta da reddedilir.
            DependsOnField = "currency",
            DependsOnFilter = "currency",
            // Fiyat hesabı yalnızca yayımlanmış listeden yapılır (PriceCalculator); kayıtta seçili eski liste kimlikten çözülmeye devam eder.
            FixedFilterName = "status",
            FixedFilterValue = PricingRules.ListPublished,
        },
        new(OpportunityLineProduct, CrmModule.Entities.OpportunityLine, "productId", "Ürün", LookupTargetKind.Record, CrmModule.Entities.Product)
        {
            LabelFields = ["name"],
            SecondaryFields = ["code"],
            SearchDescription = "Ürün kodu ve adı",
            ViewPath = "crm/urunler",
            // Pasif ya da taslak ürün fırsat satırına eklenemez (OpportunityLineRecordStore); seçici yalnızca satılabilir (Aktif) ürünleri getirir.
            FixedFilterName = "status",
            FixedFilterValue = CatalogRules.StatusActive,
        },
        new(OpportunityCompetitorCompetitor, CrmModule.Entities.OpportunityCompetitor, "competitorId", "Rakip", LookupTargetKind.Record, CrmModule.Entities.Competitor)
        {
            LabelFields = ["name"],
            SecondaryFields = ["city", "country"],
            SearchDescription = "Rakip adı, şehir ve ülke",
            ViewPath = "crm/rakipler/{id}",
            // Pasif rakip yeni fırsata eklenemez (OpportunityCompetitorRecordStore); seçici yalnızca etkin rakipleri getirir.
            FixedFilterName = "active",
            FixedFilterValue = "true",
        },
        // Satış belgesi bağı ürünü de rakibi de "targetId" alanında tutar (türü "linkType" belirler). Sabit süzgeç yoktur: pasif ve taslak
        // kayıt da bağlanabilir (SalesDocumentLinkRecordStore).
        new(SalesDocumentLinkProduct, CrmModule.Entities.SalesDocumentLink, "targetId", "Ürün", LookupTargetKind.Record, CrmModule.Entities.Product)
        {
            LabelFields = ["name"],
            SecondaryFields = ["code"],
            SearchDescription = "Ürün kodu ve adı",
            ViewPath = "crm/urunler",
        },
        new(SalesDocumentLinkCompetitor, CrmModule.Entities.SalesDocumentLink, "targetId", "Rakip", LookupTargetKind.Record, CrmModule.Entities.Competitor)
        {
            LabelFields = ["name"],
            SecondaryFields = ["city", "country"],
            SearchDescription = "Rakip adı, şehir ve ülke",
            ViewPath = "crm/rakipler/{id}",
        },
    ];
}
