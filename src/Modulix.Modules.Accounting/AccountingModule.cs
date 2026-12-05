using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Numbering;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Reporting;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Hosting;
using Modulix.Modules.Accounting.Endpoints;
using Modulix.Modules.Accounting.Records;
using Modulix.Modules.Accounting.Reporting;

namespace Modulix.Modules.Accounting;

/// <summary>
/// Muhasebe (yol haritası M5, karar K4: önce ön muhasebe). Dilim 1: şirket bazlı cari hesap ve satış/alış faturası (taslak, kesildi, iptal;
/// satışta boşluksuz numara). Tahsilat/ödeme ve kasa/banka dilim 2, hesap planı ve yevmiye dilim 3'tür; e-Fatura/e-Arşiv ayrı fazdır.
/// Kesilen fatura ön muhasebe belgesidir, yasal e-belge yerine geçmez. Cari ve fatura şirket kapsamlıdır (ADR-0008).
/// </summary>
public sealed class AccountingModule : IModule, IModuleEndpoints
{
    public const string ModuleKey = "accounting";

    /// <summary>Satış faturası numara serisi (ADR-0049): yıllık, kesimde verilir (ör. <c>SF-2026-00001</c>).</summary>
    public const string SalesInvoiceNumberSeries = "accounting.sales-invoice";

    public static class Permissions
    {
        public const string AccountsRead = "accounting.accounts.read";
        public const string AccountsWrite = "accounting.accounts.write";
        public const string SalesInvoicesRead = "accounting.sales-invoices.read";
        public const string SalesInvoicesWrite = "accounting.sales-invoices.write";
        public const string SalesInvoicesIssue = "accounting.sales-invoices.issue";
        public const string SalesInvoicesCancel = "accounting.sales-invoices.cancel";
        public const string PurchaseInvoicesRead = "accounting.purchase-invoices.read";
        public const string PurchaseInvoicesWrite = "accounting.purchase-invoices.write";
        public const string PurchaseInvoicesIssue = "accounting.purchase-invoices.issue";
        public const string PurchaseInvoicesCancel = "accounting.purchase-invoices.cancel";
    }

    public static class Entities
    {
        public const string Account = "accounting.account";
        public const string SalesInvoice = "accounting.sales-invoice";
        public const string PurchaseInvoice = "accounting.purchase-invoice";
    }

    /// <summary>Firma bazında kapatılabilen bölümler (ADR-0062); cari hesap çekirdektir, kapatılamaz.</summary>
    public static class Features
    {
        public const string SalesInvoices = "accounting.sales-invoices";
        public const string PurchaseInvoices = "accounting.purchase-invoices";
    }

    public string Key => ModuleKey;

    public string DisplayName => "Muhasebe";

    IReadOnlyList<PermissionDefinition> IModule.Permissions { get; } =
    [
        new(Permissions.AccountsRead, "Cari hesapları görüntüler", "Cari hesaplar"),
        new(Permissions.AccountsWrite, "Cari hesap ekler, düzenler ve siler", "Cari hesaplar"),
        new(Permissions.SalesInvoicesRead, "Satış faturalarını görüntüler", "Satış faturaları"),
        new(Permissions.SalesInvoicesWrite, "Satış faturası taslağı hazırlar, düzenler ve siler", "Satış faturaları"),
        new(Permissions.SalesInvoicesIssue, "Satış faturasını keser (numara verir)", "Satış faturaları"),
        new(Permissions.SalesInvoicesCancel, "Kesilmiş satış faturasını iptal eder", "Satış faturaları"),
        new(Permissions.PurchaseInvoicesRead, "Alış faturalarını görüntüler", "Alış faturaları"),
        new(Permissions.PurchaseInvoicesWrite, "Alış faturası taslağı girer, düzenler ve siler", "Alış faturaları"),
        new(Permissions.PurchaseInvoicesIssue, "Alış faturasını kaydeder (kesinleştirir)", "Alış faturaları"),
        new(Permissions.PurchaseInvoicesCancel, "Kesinleşmiş alış faturasını iptal eder", "Alış faturaları"),
    ];

    IReadOnlyList<NumberSeriesDefinition> IModule.NumberSeries { get; } =
    [
        new(SalesInvoiceNumberSeries, "Satış faturası", "SF", PerCompany: true),
    ];

    public static class SettingKeys
    {
        /// <summary>Kapalı bölüm anahtarları, virgülle (ADR-0062).</summary>
        public const string FeaturesDisabled = "accounting.features.disabled";
    }

    IReadOnlyList<SettingDefinition> IModule.Settings { get; } =
    [
        // Bölüm tercihi (ADR-0062): kapalı bölüm anahtarları virgülle. Ayar "Kullanılan bölümler" ekranından yazılır; doğrulama
        // (bilinmeyen anahtar, bağımlılık) Core'dadır. Boş ya da bozuk değer hiçbir bölümü kapatmaz.
        new(SettingKeys.FeaturesDisabled, "Kapalı muhasebe bölümleri", "Muhasebe Bölümler", SettingType.Text)
        {
            Description = "Firmada kullanılmayan muhasebe bölümleri (virgülle ayrılmış anahtarlar). Kapalı bölümün verisi silinmez, yalnızca gizlenir.",
            MaxLength = 200,
        },
    ];

    IReadOnlyList<ModuleFeature> IModule.OptionalFeatures { get; } =
    [
        new(
            Features.SalesInvoices,
            "Satış faturaları",
            [Entities.SalesInvoice],
            [Permissions.SalesInvoicesRead, Permissions.SalesInvoicesWrite, Permissions.SalesInvoicesIssue, Permissions.SalesInvoicesCancel],
            [])
        {
            Description = "Satış faturası taslağı, kesim ve iptal. Kapalıyken satış faturaları gizlenir; kayıtlar silinmez.",
        },
        new(
            Features.PurchaseInvoices,
            "Alış faturaları",
            [Entities.PurchaseInvoice],
            [Permissions.PurchaseInvoicesRead, Permissions.PurchaseInvoicesWrite, Permissions.PurchaseInvoicesIssue, Permissions.PurchaseInvoicesCancel],
            [])
        {
            Description = "Tedarikçi faturalarının girişi, kesinleştirme ve iptal. Kapalıyken alış faturaları gizlenir; kayıtlar silinmez.",
        },
    ];

    IReadOnlyList<OwnedRecordType> IModule.OwnedRecords { get; } =
    [
        new(Entities.SalesInvoice, "satış faturası") { Path = "muhasebe/satis-faturalari/{id}" },
        new(Entities.PurchaseInvoice, "alış faturası") { Path = "muhasebe/alis-faturalari/{id}" },
    ];

    IReadOnlyList<RoleTemplate> IModule.RoleTemplates { get; } =
    [
        new(
            "accounting.accountant",
            "Muhasebeci",
            "Cari hesapları yönetir; satış ve alış faturalarını hazırlar, keser ve iptal eder.",
            [
                Permissions.AccountsRead, Permissions.AccountsWrite,
                Permissions.SalesInvoicesRead, Permissions.SalesInvoicesWrite, Permissions.SalesInvoicesIssue, Permissions.SalesInvoicesCancel,
                Permissions.PurchaseInvoicesRead, Permissions.PurchaseInvoicesWrite, Permissions.PurchaseInvoicesIssue, Permissions.PurchaseInvoicesCancel,
            ])
        {
            Scope = RecordScope.All,
        },
        new(
            "accounting.clerk",
            "Ön muhasebe personeli",
            "Cari hesapları yönetir; fatura taslaklarını hazırlar. Fatura kesemez ve iptal edemez.",
            [Permissions.AccountsRead, Permissions.AccountsWrite, Permissions.SalesInvoicesRead, Permissions.SalesInvoicesWrite, Permissions.PurchaseInvoicesRead, Permissions.PurchaseInvoicesWrite])
        {
            Scope = RecordScope.All,
        },
        new(
            "accounting.viewer",
            "Muhasebe izleyici",
            "Cari hesapları ve faturaları görüntüler.",
            [Permissions.AccountsRead, Permissions.SalesInvoicesRead, Permissions.PurchaseInvoicesRead])
        {
            Scope = RecordScope.All,
        },
    ];

    IReadOnlyList<AuditedEntity> IModule.AuditedEntities { get; } =
    [
        new(Entities.Account, "Cari hesap", Permissions.AccountsRead, new Dictionary<string, string>
        {
            ["companyId"] = "Şirket", ["partyId"] = "Firma", ["code"] = "Cari kodu", ["isCustomer"] = "Müşteri", ["isSupplier"] = "Tedarikçi",
            ["currency"] = "Para birimi", ["paymentTermDays"] = "Vade (gün)", ["riskLimit"] = "Risk limiti", ["status"] = "Durum", ["notes"] = "Notlar",
        }, "code")
        {
            References = new Dictionary<string, string> { ["partyId"] = SharedEntities.Party },
        },
        InvoiceAudit(Entities.SalesInvoice, "Satış faturası", Permissions.SalesInvoicesRead),
        InvoiceAudit(Entities.PurchaseInvoice, "Alış faturası", Permissions.PurchaseInvoicesRead),
    ];

    private static AuditedEntity InvoiceAudit(string entityKey, string displayName, string readPermission) =>
        new(entityKey, displayName, readPermission, new Dictionary<string, string>
        {
            ["companyId"] = "Şirket", ["accountId"] = "Cari hesap", ["kind"] = "Tür", ["number"] = "Fatura no",
            ["supplierDocumentNo"] = "Tedarikçi belge no", ["status"] = "Durum", ["invoiceDate"] = "Fatura tarihi", ["dueDate"] = "Vade tarihi",
            ["currency"] = "Para birimi", ["exchangeRate"] = "Kur", ["exchangeRateDate"] = "Kur tarihi", ["netTotal"] = "Ara toplam",
            ["taxTotal"] = "KDV", ["grossTotal"] = "Genel toplam", ["grossTotalLocal"] = "Genel toplam (TRY)", ["accountName"] = "Ünvan",
            ["taxNumber"] = "Vergi numarası", ["taxOffice"] = "Vergi dairesi", ["address"] = "Adres", ["ownerId"] = "Sorumlu", ["notes"] = "Notlar",
            ["issuedAt"] = "Kesim zamanı", ["issuedBy"] = "Kesen", ["cancelledAt"] = "İptal zamanı", ["cancelledBy"] = "İptal eden",
            ["cancelReason"] = "İptal gerekçesi", ["createdBy"] = "Oluşturan", ["lines"] = "Kalemler",
        }, "number")
        {
            References = new Dictionary<string, string> { ["accountId"] = Entities.Account },
            UserFields = ["ownerId", "issuedBy", "cancelledBy", "createdBy"],
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["draft"] = "Taslak", ["issued"] = "Kesildi", ["cancelled"] = "İptal edildi" },
            },
        };

    IReadOnlyList<CustomizableEntity> IModule.CustomizableEntities { get; } =
    [
        new(Entities.Account, "Cari hesap"),
        new(Entities.SalesInvoice, "Satış faturası"),
        new(Entities.PurchaseInvoice, "Alış faturası"),
    ];

    IReadOnlyList<LookupDefinition> IModule.Lookups => AccountingLookupDefinitions.All;

    IReadOnlyList<FormDefinition> IModule.Forms => AccountingForms.All;

    ModuleReporting IModule.Reports => AccountingReportDatasets.Reporting;

    /// <summary>Ortak kayıtlar (ADR-0006): cari firmaya bağlıdır; firma cari ya da fatura okuma izniyle okunur; cari yazma izni olan yeni firma da açabilir (CRM olmayan firmada cari açılabilsin).</summary>
    IReadOnlyList<SharedRecordAccess> IModule.SharedRecordAccess { get; } =
    [
        new(SharedEntities.Party, Permissions.AccountsRead, Permissions.AccountsWrite),
        new(SharedEntities.Party, Permissions.SalesInvoicesRead),
        new(SharedEntities.Party, Permissions.PurchaseInvoicesRead),
    ];

    /// <summary>Firmanın nerede kullanıldığı (silme ve birleştirme koruması).</summary>
    IReadOnlyList<SharedRecordReference> IModule.SharedRecordReferences { get; } =
    [
        new(SharedEntities.Party, Entities.Account, "partyId", "cari hesap"),
    ];

    /// <summary>Muhasebe uç noktaları (<c>/api/accounting</c>) modüldedir (ADR-0046); grup host tarafından açılır.</summary>
    public void MapEndpoints(IEndpointRouteBuilder routes) => AccountingEndpoints.MapEndpoints(routes);

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<InvoiceWorkflowGate>();
        services.AddScoped<AccountingStoreContext>();
        services.AddScoped<IRecordStore, AccountRecordStore>();
        services.AddScoped<IRecordStore, SalesInvoiceRecordStore>();
        services.AddScoped<IRecordStore, PurchaseInvoiceRecordStore>();
        services.AddScoped<IInvoiceWorkflow, InvoiceWorkflow>();
    }
}
