using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Numbering;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Reporting;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Hosting;
using Modulix.Modules.Accounting.EDocuments;
using Modulix.Modules.Accounting.Endpoints;
using Modulix.Modules.Accounting.Records;
using Modulix.Modules.Accounting.Reporting;
using Modulix.Modules.Orders.Contracts.Billing;

namespace Modulix.Modules.Accounting;

/// <summary>
/// Muhasebe (yol haritası M5, karar K4: önce ön muhasebe). Dilim 1: şirket bazlı cari hesap ve satış/alış faturası (taslak, kesildi, iptal;
/// satışta boşluksuz numara). Dilim 2: tahsilat/ödeme, faturaya eşleme, cari bakiye ve ekstre. Dilim 3: hesap planı (Tekdüzen şablonu), yevmiye
/// fişi (kesinleştirme, ters kayıt), mizan ve faturadan/tahsilattan/ödemeden otomatik fiş. e-Fatura/e-Arşiv ayrı fazdır.
/// Kesilen fatura ön muhasebe belgesidir, yasal e-belge yerine geçmez. Cari ve fatura şirket kapsamlıdır (ADR-0008).
/// </summary>
public sealed class AccountingModule : IModule, IModuleEndpoints
{
    public const string ModuleKey = "accounting";

    /// <summary>Satış faturası numara serisi (ADR-0049): yıllık, kesimde verilir (ör. <c>SF-2026-00001</c>).</summary>
    public const string SalesInvoiceNumberSeries = "accounting.sales-invoice";

    /// <summary>Alıştan iade numara serisi: şirket başına, yıllık, kesimde verilir (ör. <c>IF-2026-00001</c>); satıştan iadede numara müşterinin belge numarasıdır.</summary>
    public const string PurchaseReturnNumberSeries = "accounting.purchase-return";

    /// <summary>Tahsilat makbuzu numara serisi: şirket başına, yıllık, kayıtta verilir (ör. <c>TH-2026-00001</c>).</summary>
    public const string ReceiptNumberSeries = "accounting.receipt";

    /// <summary>Ödeme numara serisi: şirket başına, yıllık, kayıtta verilir (ör. <c>OD-2026-00001</c>).</summary>
    public const string DisbursementNumberSeries = "accounting.disbursement";

    /// <summary>Müşteriye para iadesi numara serisi: şirket başına, yıllık, kayıtta verilir (ör. <c>MI-2026-00001</c>).</summary>
    public const string SalesRefundNumberSeries = "accounting.sales-refund";

    /// <summary>Tedarikçiden para iadesi numara serisi: şirket başına, yıllık, kayıtta verilir (ör. <c>TI-2026-00001</c>).</summary>
    public const string PurchaseRefundNumberSeries = "accounting.purchase-refund";

    /// <summary>Yevmiye fişi numara serisi: şirket başına, yıllık, kesinleştirmede verilir (ör. <c>YF-2026-00001</c>).</summary>
    public const string JournalNumberSeries = "accounting.journal";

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
        public const string SalesReturnsRead = "accounting.sales-returns.read";
        public const string SalesReturnsWrite = "accounting.sales-returns.write";
        public const string SalesReturnsIssue = "accounting.sales-returns.issue";
        public const string SalesReturnsCancel = "accounting.sales-returns.cancel";
        public const string PurchaseReturnsRead = "accounting.purchase-returns.read";
        public const string PurchaseReturnsWrite = "accounting.purchase-returns.write";
        public const string PurchaseReturnsIssue = "accounting.purchase-returns.issue";
        public const string PurchaseReturnsCancel = "accounting.purchase-returns.cancel";
        public const string ReceiptsRead = "accounting.receipts.read";
        public const string ReceiptsWrite = "accounting.receipts.write";
        public const string ReceiptsCancel = "accounting.receipts.cancel";
        public const string DisbursementsRead = "accounting.disbursements.read";
        public const string DisbursementsWrite = "accounting.disbursements.write";
        public const string DisbursementsCancel = "accounting.disbursements.cancel";
        public const string SalesRefundsRead = "accounting.sales-refunds.read";
        public const string SalesRefundsWrite = "accounting.sales-refunds.write";
        public const string SalesRefundsCancel = "accounting.sales-refunds.cancel";
        public const string PurchaseRefundsRead = "accounting.purchase-refunds.read";
        public const string PurchaseRefundsWrite = "accounting.purchase-refunds.write";
        public const string PurchaseRefundsCancel = "accounting.purchase-refunds.cancel";
        public const string LedgerRead = "accounting.ledger.read";
        public const string LedgerWrite = "accounting.ledger.write";
        public const string JournalRead = "accounting.journal.read";
        public const string JournalWrite = "accounting.journal.write";
        public const string JournalPost = "accounting.journal.post";
        public const string JournalReverse = "accounting.journal.reverse";
        public const string EDocumentsRead = "accounting.edocuments.read";
        public const string EDocumentsSend = "accounting.edocuments.send";
        public const string EDocumentsCancel = "accounting.edocuments.cancel";
        public const string EDocumentsSettings = "accounting.edocuments.settings";
    }

    public static class Entities
    {
        public const string Account = "accounting.account";
        public const string SalesInvoice = "accounting.sales-invoice";
        public const string PurchaseInvoice = "accounting.purchase-invoice";
        public const string SalesReturn = "accounting.sales-return";
        public const string PurchaseReturn = "accounting.purchase-return";
        public const string Receipt = "accounting.receipt";
        public const string Disbursement = "accounting.disbursement";
        public const string SalesRefund = "accounting.sales-refund";
        public const string PurchaseRefund = "accounting.purchase-refund";
        public const string LedgerAccount = "accounting.ledger-account";
        public const string JournalEntry = "accounting.journal-entry";
        public const string EDocument = "accounting.e-document";
        public const string EDocumentProfile = "accounting.e-document-profile";
    }

    /// <summary>Firma bazında kapatılabilen bölümler (ADR-0062); cari hesap çekirdektir, kapatılamaz.</summary>
    public static class Features
    {
        public const string SalesInvoices = "accounting.sales-invoices";
        public const string PurchaseInvoices = "accounting.purchase-invoices";
        public const string SalesReturns = "accounting.sales-returns";
        public const string PurchaseReturns = "accounting.purchase-returns";
        public const string GeneralLedger = "accounting.general-ledger";
        public const string EDocuments = "accounting.e-documents";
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
        new(Permissions.SalesReturnsRead, "Satıştan iade faturalarını görüntüler", "Satıştan iadeler"),
        new(Permissions.SalesReturnsWrite, "Satıştan iade taslağı hazırlar, düzenler ve siler", "Satıştan iadeler"),
        new(Permissions.SalesReturnsIssue, "Satıştan iadeyi keser (asıl faturadan düşer)", "Satıştan iadeler"),
        new(Permissions.SalesReturnsCancel, "Kesilmiş satıştan iadeyi iptal eder", "Satıştan iadeler"),
        new(Permissions.PurchaseReturnsRead, "Alıştan iade faturalarını görüntüler", "Alıştan iadeler"),
        new(Permissions.PurchaseReturnsWrite, "Alıştan iade taslağı hazırlar, düzenler ve siler", "Alıştan iadeler"),
        new(Permissions.PurchaseReturnsIssue, "Alıştan iadeyi keser (numara verir, asıl faturadan düşer)", "Alıştan iadeler"),
        new(Permissions.PurchaseReturnsCancel, "Kesilmiş alıştan iadeyi iptal eder", "Alıştan iadeler"),
        new(Permissions.ReceiptsRead, "Tahsilatları görüntüler", "Tahsilatlar"),
        new(Permissions.ReceiptsWrite, "Tahsilat kaydeder ve faturalara eşler", "Tahsilatlar"),
        new(Permissions.ReceiptsCancel, "Tahsilatı iptal eder", "Tahsilatlar"),
        new(Permissions.DisbursementsRead, "Ödemeleri görüntüler", "Ödemeler"),
        new(Permissions.DisbursementsWrite, "Ödeme kaydeder ve faturalara eşler", "Ödemeler"),
        new(Permissions.DisbursementsCancel, "Ödemeyi iptal eder", "Ödemeler"),
        new(Permissions.SalesRefundsRead, "Müşteriye para iadelerini görüntüler", "Müşteriye para iadeleri"),
        new(Permissions.SalesRefundsWrite, "Müşteriye para iadesi kaydeder ve satıştan iadeye bağlar", "Müşteriye para iadeleri"),
        new(Permissions.SalesRefundsCancel, "Müşteriye para iadesini iptal eder", "Müşteriye para iadeleri"),
        new(Permissions.PurchaseRefundsRead, "Tedarikçiden para iadelerini görüntüler", "Tedarikçiden para iadeleri"),
        new(Permissions.PurchaseRefundsWrite, "Tedarikçiden para iadesi kaydeder ve alıştan iadeye bağlar", "Tedarikçiden para iadeleri"),
        new(Permissions.PurchaseRefundsCancel, "Tedarikçiden para iadesini iptal eder", "Tedarikçiden para iadeleri"),
        new(Permissions.LedgerRead, "Hesap planını görüntüler", "Hesap planı"),
        new(Permissions.LedgerWrite, "Hesap planını düzenler ve Tekdüzen şablonunu yükler", "Hesap planı"),
        new(Permissions.JournalRead, "Yevmiye fişlerini ve mizanı görüntüler", "Yevmiye"),
        new(Permissions.JournalWrite, "Yevmiye fişi taslağı hazırlar, düzenler ve siler", "Yevmiye"),
        new(Permissions.JournalPost, "Yevmiye fişini kesinleştirir (numara verir)", "Yevmiye"),
        new(Permissions.JournalReverse, "Kesinleşmiş yevmiye fişinin ters kaydını alır", "Yevmiye"),
        new(Permissions.EDocumentsRead, "e-Belgeleri (e-Fatura, e-Arşiv) ve e-belge ayarını görüntüler", "e-Belge"),
        new(Permissions.EDocumentsSend, "Kesilmiş satış faturasını e-belge olarak gönderir ve hatalı gönderimi yeniden dener", "e-Belge"),
        new(Permissions.EDocumentsCancel, "e-Arşiv belgesini iptal eder, gönderilmemiş e-belgeyi geri çeker", "e-Belge"),
        new(Permissions.EDocumentsSettings, "Şirketin e-belge ayarını (satıcı bilgisi, seri ön ekleri, sağlayıcı) düzenler", "e-Belge"),
    ];

    IReadOnlyList<NumberSeriesDefinition> IModule.NumberSeries { get; } =
    [
        new(SalesInvoiceNumberSeries, "Satış faturası", "SF", PerCompany: true),
        new(PurchaseReturnNumberSeries, "Alıştan iade", "IF", PerCompany: true),
        new(ReceiptNumberSeries, "Tahsilat makbuzu", "TH", PerCompany: true),
        new(DisbursementNumberSeries, "Ödeme", "OD", PerCompany: true),
        new(SalesRefundNumberSeries, "Müşteriye para iadesi", "MI", PerCompany: true),
        new(PurchaseRefundNumberSeries, "Tedarikçiden para iadesi", "TI", PerCompany: true),
        new(JournalNumberSeries, "Yevmiye fişi", "YF", PerCompany: true),
    ];

    public static class SettingKeys
    {
        /// <summary>Kapalı bölüm anahtarları, virgülle (ADR-0062).</summary>
        public const string FeaturesDisabled = "accounting.features.disabled";

        /// <summary>Otomatik yevmiye fişi (dilim 3): "true" ise fatura, tahsilat ve ödemeden fiş yazılır.</summary>
        public const string AutoPost = "accounting.journal.auto-post";

        /// <summary>Siparişten faturada teslim sınırı: "true" ise ürün kalemi teslim edilenden fazla faturalanamaz.</summary>
        public const string DeliveredOnlyBilling = "accounting.order-billing.delivered-only";

        public const string MapReceivable = "accounting.journal.map.receivable";
        public const string MapSales = "accounting.journal.map.sales";
        public const string MapSalesTax = "accounting.journal.map.sales-tax";
        public const string MapPayable = "accounting.journal.map.payable";
        public const string MapPurchase = "accounting.journal.map.purchase";
        public const string MapPurchaseTax = "accounting.journal.map.purchase-tax";

        /// <summary>Satıştan iade hesabı (610); satıştan iadenin KDV hariç tutarı bu hesaba borç yazılır.</summary>
        public const string MapSalesReturn = "accounting.journal.map.sales-return";

        /// <summary>Kur farkı kârı (646) ve zararı (656); dövizli tahsilat/ödemede realize kur farkı bu hesaplara yazılır.</summary>
        public const string MapFxGain = "accounting.journal.map.fx-gain";
        public const string MapFxLoss = "accounting.journal.map.fx-loss";

        public const string MapCash = "accounting.journal.map.cash";
        public const string MapBank = "accounting.journal.map.bank";
        public const string MapCard = "accounting.journal.map.card";
        public const string MapCheckReceived = "accounting.journal.map.check-received";
        public const string MapCheckGiven = "accounting.journal.map.check-given";
        public const string MapOther = "accounting.journal.map.other";
        public const string MapPayrollExpense = "accounting.journal.map.payroll-expense";
        public const string MapPayrollPayable = "accounting.journal.map.payroll-payable";
        public const string MapPayrollTax = "accounting.journal.map.payroll-tax";
        public const string MapPayrollSgk = "accounting.journal.map.payroll-sgk";
        public const string MapPayrollDeduction = "accounting.journal.map.payroll-deduction";

        /// <summary>Masraf fişi: kaynak başına aç/kapa, gider ve karşı hesap eşlemeleri ve fişin yazılacağı şirket.</summary>
        public const string ExpenseHr = "accounting.journal.expense.hr";
        public const string ExpenseTrip = "accounting.journal.expense.trip";
        public const string ExpenseFleet = "accounting.journal.expense.fleet";
        public const string ExpenseCompany = "accounting.journal.expense-company";
        public const string MapExpenseHr = "accounting.journal.map.expense-hr";
        public const string MapExpenseHrCounter = "accounting.journal.map.expense-hr-counter";
        public const string MapExpenseTrip = "accounting.journal.map.expense-trip";
        public const string MapExpenseTripCounter = "accounting.journal.map.expense-trip-counter";
        public const string MapExpenseFleet = "accounting.journal.map.expense-fleet";
        public const string MapExpenseFleetCounter = "accounting.journal.map.expense-fleet-counter";
    }

    private const string JournalSettingsGroup = "Muhasebe Yevmiye";

    private static SettingDefinition MapSetting(string key, string displayName, string defaultCode, string description) =>
        new(key, displayName, JournalSettingsGroup, SettingType.Text, defaultCode)
        {
            Description = description,
            MaxLength = Domain.LedgerAccount.CodeMaxLength,
            Pattern = Domain.LedgerAccount.CodePattern,
            PatternMessage = "Hesap kodu girin (ör. 120 ya da 120.01).",
        };

    private static SettingDefinition ExpenseSetting(string key, string displayName, string defaultValue, string description) =>
        new(key, displayName, JournalSettingsGroup, SettingType.Choice, defaultValue)
        {
            Description = description,
            Options = [new SettingOption("false", "Hayır"), new SettingOption("true", "Evet")],
        };

    IReadOnlyList<SettingDefinition> IModule.Settings { get; } =
    [
        // Bölüm tercihi (ADR-0062): kapalı bölüm anahtarları virgülle. Ayar "Kullanılan bölümler" ekranından yazılır; doğrulama
        // (bilinmeyen anahtar, bağımlılık) Core'dadır. Boş ya da bozuk değer hiçbir bölümü kapatmaz.
        new(SettingKeys.FeaturesDisabled, "Kapalı muhasebe bölümleri", "Muhasebe Bölümler", SettingType.Text)
        {
            Description = "Firmada kullanılmayan muhasebe bölümleri (virgülle ayrılmış anahtarlar). Kapalı bölümün verisi silinmez, yalnızca gizlenir.",
            MaxLength = 200,
        },
        new(SettingKeys.AutoPost, "Otomatik yevmiye fişi", JournalSettingsGroup, SettingType.Choice, "false")
        {
            Description = "Evet seçilirse fatura kesimi, tahsilat ve ödeme kaydı yevmiye fişini kendiliğinden yazar; iptalde fiş ters kayıtla sıfırlanır. Yalnızca hesap planı yüklenmiş şirkette çalışır.",
            Options = [new SettingOption("false", "Hayır"), new SettingOption("true", "Evet")],
        },
        new(SettingKeys.DeliveredOnlyBilling, "Siparişten faturada yalnızca teslim edilen", "Muhasebe Faturalama", SettingType.Choice, "false")
        {
            Description = "Evet seçilirse siparişten oluşan satış faturasında ürün kalemi teslim edilen miktarı aşamaz; taslakta ve kesimde denetlenir. Hizmet ve serbest kalemler sipariş miktarıyla sınırlı kalır.",
            Options = [new SettingOption("false", "Hayır"), new SettingOption("true", "Evet")],
        },
        MapSetting(SettingKeys.MapReceivable, "Hesap eşlemesi: alıcılar", "120", "Satış faturası ve tahsilatta müşteri cari hesabı."),
        MapSetting(SettingKeys.MapSales, "Hesap eşlemesi: satışlar", "600", "Satış faturasının KDV hariç tutarı."),
        MapSetting(SettingKeys.MapSalesTax, "Hesap eşlemesi: hesaplanan KDV", "391", "Satış faturasının KDV tutarı."),
        MapSetting(SettingKeys.MapSalesReturn, "Hesap eşlemesi: satıştan iadeler", "610", "Satıştan iade faturasının KDV hariç tutarı (alıştan iade 153 ve 191 eşlemelerini kullanır)."),
        MapSetting(SettingKeys.MapFxGain, "Hesap eşlemesi: kur farkı kârları", "646", "Dövizli tahsilat/ödemede oluşan kur farkı kârı."),
        MapSetting(SettingKeys.MapFxLoss, "Hesap eşlemesi: kur farkı zararları", "656", "Dövizli tahsilat/ödemede oluşan kur farkı zararı."),
        MapSetting(SettingKeys.MapPayable, "Hesap eşlemesi: satıcılar", "320", "Alış faturası ve ödemede tedarikçi cari hesabı."),
        MapSetting(SettingKeys.MapPurchase, "Hesap eşlemesi: alışlar", "153", "Alış faturasının KDV hariç tutarı."),
        MapSetting(SettingKeys.MapPurchaseTax, "Hesap eşlemesi: indirilecek KDV", "191", "Alış faturasının KDV tutarı."),
        MapSetting(SettingKeys.MapCash, "Hesap eşlemesi: kasa", "100", "Nakit tahsilat ve ödemeler."),
        MapSetting(SettingKeys.MapBank, "Hesap eşlemesi: bankalar", "102", "Havale/EFT ile tahsilat ve ödemeler."),
        MapSetting(SettingKeys.MapCard, "Hesap eşlemesi: kredi kartı", "108", "Kredi kartıyla tahsilat ve ödemeler."),
        MapSetting(SettingKeys.MapCheckReceived, "Hesap eşlemesi: alınan çekler", "101", "Çekle yapılan tahsilatlar."),
        MapSetting(SettingKeys.MapCheckGiven, "Hesap eşlemesi: verilen çekler", "103", "Çekle yapılan ödemeler."),
        MapSetting(SettingKeys.MapOther, "Hesap eşlemesi: diğer ödeme yöntemleri", "102", "Diğer yöntemle yapılan tahsilat ve ödemeler."),
        MapSetting(SettingKeys.MapPayrollExpense, "Hesap eşlemesi: bordro gideri", "770", "Bordro tahakkuk fişinin borç tarafı: toplam brüt ücret ve işveren payları."),
        MapSetting(SettingKeys.MapPayrollPayable, "Hesap eşlemesi: ödenecek ücretler", "335", "Bordro tahakkuk fişinde çalışanlara ödenecek net ücret."),
        MapSetting(SettingKeys.MapPayrollTax, "Hesap eşlemesi: ödenecek vergiler", "360", "Bordro tahakkuk fişinde gelir vergisi ve damga vergisi."),
        MapSetting(SettingKeys.MapPayrollSgk, "Hesap eşlemesi: ödenecek SGK primleri", "361", "Bordro tahakkuk fişinde işçi ve işveren SGK ile işsizlik primleri."),
        MapSetting(SettingKeys.MapPayrollDeduction, "Hesap eşlemesi: bordro kesintileri (isteğe bağlı)", "", "Boşsa kesintiler ödenecek ücretler hesabına yazılır; doluysa (ör. 196) kesintiler bu hesaba alacak yazılır."),
        ExpenseSetting(SettingKeys.ExpenseHr, "İK masraf fişi", "true",
            "Evet seçilirse onaylanan İK masrafı yevmiye fişi yazar (otomatik yevmiye fişi açık olmalı)."),
        ExpenseSetting(SettingKeys.ExpenseTrip, "Sefer masraf fişi", "false",
            "Evet seçilirse onaylanan sefer masrafı yevmiye fişi yazar. Aynı gider alış faturası olarak da giriliyorsa çifte kayıt olur."),
        ExpenseSetting(SettingKeys.ExpenseFleet, "Filo bakım fişi", "false",
            "Evet seçilirse filo bakım kaydı yevmiye fişi yazar. Aynı gider alış faturası olarak da giriliyorsa çifte kayıt olur."),
        new(SettingKeys.ExpenseCompany, "Masraf fişi şirketi", JournalSettingsGroup, SettingType.Company)
        {
            Description = "Şirketi boş İK masrafı ve filo bakım kayıtlarında, hesap planı birden çok şirkette yüklüyse fişin yazılacağı şirket.",
        },
        MapSetting(SettingKeys.MapExpenseHr, "Hesap eşlemesi: İK masraf gideri", "770", "İK masraf fişinin borç tarafı (KDV hariç tutar)."),
        MapSetting(SettingKeys.MapExpenseHrCounter, "Hesap eşlemesi: İK masraf borcu", "335", "İK masraf fişinin alacak tarafı."),
        MapSetting(SettingKeys.MapExpenseTrip, "Hesap eşlemesi: sefer masraf gideri", "740", "Sefer masraf fişinin borç tarafı (KDV hariç tutar)."),
        MapSetting(SettingKeys.MapExpenseTripCounter, "Hesap eşlemesi: sefer masraf borcu", "336", "Sefer masraf fişinin alacak tarafı."),
        MapSetting(SettingKeys.MapExpenseFleet, "Hesap eşlemesi: filo bakım gideri", "740", "Filo bakım fişinin borç tarafı (KDV hariç tutar)."),
        MapSetting(SettingKeys.MapExpenseFleetCounter, "Hesap eşlemesi: filo bakım borcu", "320", "Filo bakım fişinin alacak tarafı."),
    ];

    IReadOnlyList<ModuleFeature> IModule.OptionalFeatures { get; } =
    [
        new(
            Features.SalesInvoices,
            "Satış faturaları",
            [Entities.SalesInvoice, Entities.Receipt],
            [
                Permissions.SalesInvoicesRead, Permissions.SalesInvoicesWrite, Permissions.SalesInvoicesIssue, Permissions.SalesInvoicesCancel,
                Permissions.ReceiptsRead, Permissions.ReceiptsWrite, Permissions.ReceiptsCancel,
            ],
            [])
        {
            Description = "Satış faturası taslağı, kesim ve iptal; müşteriden tahsilat. Kapalıyken satış faturaları ve tahsilatlar gizlenir; kayıtlar silinmez.",
        },
        new(
            Features.PurchaseInvoices,
            "Alış faturaları",
            [Entities.PurchaseInvoice, Entities.Disbursement],
            [
                Permissions.PurchaseInvoicesRead, Permissions.PurchaseInvoicesWrite, Permissions.PurchaseInvoicesIssue, Permissions.PurchaseInvoicesCancel,
                Permissions.DisbursementsRead, Permissions.DisbursementsWrite, Permissions.DisbursementsCancel,
            ],
            [])
        {
            Description = "Tedarikçi faturalarının girişi, kesinleştirme ve iptal; tedarikçiye ödeme. Kapalıyken alış faturaları ve ödemeler gizlenir; kayıtlar silinmez.",
        },
        new(
            Features.SalesReturns,
            "Satıştan iadeler",
            [Entities.SalesReturn, Entities.SalesRefund],
            [
                Permissions.SalesReturnsRead, Permissions.SalesReturnsWrite, Permissions.SalesReturnsIssue, Permissions.SalesReturnsCancel,
                Permissions.SalesRefundsRead, Permissions.SalesRefundsWrite, Permissions.SalesRefundsCancel,
            ],
            [Features.SalesInvoices])
        {
            Description = "Kesilmiş satış faturasından kalem bazında iade ve müşteriye para iadesi; asıl faturanın açık tutarını ve müşteri bakiyesini düşürür. Kapalıyken satıştan iadeler ve müşteriye para iadeleri gizlenir; kayıtlar silinmez.",
        },
        new(
            Features.PurchaseReturns,
            "Alıştan iadeler",
            [Entities.PurchaseReturn, Entities.PurchaseRefund],
            [
                Permissions.PurchaseReturnsRead, Permissions.PurchaseReturnsWrite, Permissions.PurchaseReturnsIssue, Permissions.PurchaseReturnsCancel,
                Permissions.PurchaseRefundsRead, Permissions.PurchaseRefundsWrite, Permissions.PurchaseRefundsCancel,
            ],
            [Features.PurchaseInvoices])
        {
            Description = "Kesinleşmiş alış faturasından kalem bazında iade ve tedarikçiden para iadesi; tedarikçi bakiyesini düşürür. Kapalıyken alıştan iadeler ve tedarikçiden para iadeleri gizlenir; kayıtlar silinmez.",
        },
        new(
            Features.GeneralLedger,
            "Genel muhasebe",
            [Entities.LedgerAccount, Entities.JournalEntry],
            [
                Permissions.LedgerRead, Permissions.LedgerWrite,
                Permissions.JournalRead, Permissions.JournalWrite, Permissions.JournalPost, Permissions.JournalReverse,
            ],
            [])
        {
            Description = "Hesap planı, yevmiye fişleri, mizan ve otomatik fiş. Kapalıyken bunlar gizlenir ve otomatik fiş yazılmaz; kayıtlar silinmez.",
        },
        new(
            Features.EDocuments,
            "e-Belge (e-Fatura, e-Arşiv)",
            [Entities.EDocument, Entities.EDocumentProfile],
            [Permissions.EDocumentsRead, Permissions.EDocumentsSend, Permissions.EDocumentsCancel, Permissions.EDocumentsSettings],
            [Features.SalesInvoices])
        {
            Description = "Kesilmiş satış faturasının e-Fatura ya da e-Arşiv olarak sağlayıcıya gönderimi ve durum takibi. Kapalıyken e-belgeler gizlenir ve gönderim yapılmaz; kayıtlar silinmez.",
        },
    ];

    IReadOnlyList<OwnedRecordType> IModule.OwnedRecords { get; } =
    [
        new(Entities.SalesInvoice, "satış faturası") { Path = "muhasebe/satis-faturalari/{id}" },
        new(Entities.PurchaseInvoice, "alış faturası") { Path = "muhasebe/alis-faturalari/{id}" },
        new(Entities.SalesReturn, "satıştan iade") { Path = "muhasebe/satis-iadeleri/{id}" },
        new(Entities.PurchaseReturn, "alıştan iade") { Path = "muhasebe/alis-iadeleri/{id}" },
        new(Entities.Receipt, "tahsilat") { Path = "muhasebe/tahsilatlar/{id}" },
        new(Entities.Disbursement, "ödeme") { Path = "muhasebe/odemeler/{id}" },
        new(Entities.SalesRefund, "müşteriye para iadesi") { Path = "muhasebe/satis-para-iadeleri/{id}" },
        new(Entities.PurchaseRefund, "tedarikçiden para iadesi") { Path = "muhasebe/alis-para-iadeleri/{id}" },
    ];

    IReadOnlyList<RoleTemplate> IModule.RoleTemplates { get; } =
    [
        new(
            "accounting.accountant",
            "Muhasebeci",
            "Cari hesapları yönetir; satış ve alış faturalarını ve iadelerini hazırlar, keser ve iptal eder; tahsilat, ödeme ve para iadelerini kaydeder ve iptal eder; hesap planını ve yevmiye fişlerini yönetir.",
            [
                Permissions.AccountsRead, Permissions.AccountsWrite,
                Permissions.SalesInvoicesRead, Permissions.SalesInvoicesWrite, Permissions.SalesInvoicesIssue, Permissions.SalesInvoicesCancel,
                Permissions.PurchaseInvoicesRead, Permissions.PurchaseInvoicesWrite, Permissions.PurchaseInvoicesIssue, Permissions.PurchaseInvoicesCancel,
                Permissions.SalesReturnsRead, Permissions.SalesReturnsWrite, Permissions.SalesReturnsIssue, Permissions.SalesReturnsCancel,
                Permissions.PurchaseReturnsRead, Permissions.PurchaseReturnsWrite, Permissions.PurchaseReturnsIssue, Permissions.PurchaseReturnsCancel,
                Permissions.ReceiptsRead, Permissions.ReceiptsWrite, Permissions.ReceiptsCancel,
                Permissions.DisbursementsRead, Permissions.DisbursementsWrite, Permissions.DisbursementsCancel,
                Permissions.SalesRefundsRead, Permissions.SalesRefundsWrite, Permissions.SalesRefundsCancel,
                Permissions.PurchaseRefundsRead, Permissions.PurchaseRefundsWrite, Permissions.PurchaseRefundsCancel,
                Permissions.LedgerRead, Permissions.LedgerWrite,
                Permissions.JournalRead, Permissions.JournalWrite, Permissions.JournalPost, Permissions.JournalReverse,
                Permissions.EDocumentsRead, Permissions.EDocumentsSend, Permissions.EDocumentsCancel, Permissions.EDocumentsSettings,
            ])
        {
            Scope = RecordScope.All,
        },
        new(
            "accounting.clerk",
            "Ön muhasebe personeli",
            "Cari hesapları yönetir; fatura ve iade taslaklarını ve yevmiye fişi taslaklarını hazırlar, tahsilat, ödeme ve para iadesi kaydeder. Fatura ve iade kesemez, fiş kesinleştiremez; fatura, iade, tahsilat, ödeme, para iadesi ve fiş iptal edemez.",
            [
                Permissions.AccountsRead, Permissions.AccountsWrite, Permissions.SalesInvoicesRead, Permissions.SalesInvoicesWrite, Permissions.PurchaseInvoicesRead,
                Permissions.PurchaseInvoicesWrite, Permissions.ReceiptsRead, Permissions.ReceiptsWrite, Permissions.DisbursementsRead, Permissions.DisbursementsWrite,
                Permissions.SalesReturnsRead, Permissions.SalesReturnsWrite, Permissions.PurchaseReturnsRead, Permissions.PurchaseReturnsWrite,
                Permissions.SalesRefundsRead, Permissions.SalesRefundsWrite, Permissions.PurchaseRefundsRead, Permissions.PurchaseRefundsWrite,
                Permissions.LedgerRead, Permissions.JournalRead, Permissions.JournalWrite, Permissions.EDocumentsRead,
            ])
        {
            Scope = RecordScope.All,
        },
        new(
            "accounting.viewer",
            "Muhasebe izleyici",
            "Cari hesapları, faturaları, iadeleri, tahsilat, ödeme ve para iadelerini, hesap planını, yevmiye fişlerini ve mizanı görüntüler.",
            [
                Permissions.AccountsRead, Permissions.SalesInvoicesRead, Permissions.PurchaseInvoicesRead, Permissions.ReceiptsRead, Permissions.DisbursementsRead,
                Permissions.SalesReturnsRead, Permissions.PurchaseReturnsRead, Permissions.SalesRefundsRead, Permissions.PurchaseRefundsRead,
                Permissions.LedgerRead, Permissions.JournalRead, Permissions.EDocumentsRead,
            ])
        {
            Scope = RecordScope.All,
        },
    ];

    /// <summary>CRM olmadan muhasebe tek başına çalışır; CRM'deki müşteri zaman çizelgesi fatura ve tahsilatları da gösterir (ADR-0051, ADR-0053).</summary>
    public IReadOnlyList<ModuleDependency> Dependencies { get; } =
    [
        new ModuleDependency("crm", ModuleDependencyKind.Optional, "Müşteri kartındaki zaman çizelgesinde fatura, tahsilat ve ödemeler"),
        new ModuleDependency("orders", ModuleDependencyKind.Optional, "Onaylı siparişten taslak satış faturası oluşturma"),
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
        InvoiceAudit(Entities.SalesReturn, "Satıştan iade", Permissions.SalesReturnsRead, "Müşteri belge no", Entities.SalesInvoice),
        InvoiceAudit(Entities.PurchaseReturn, "Alıştan iade", Permissions.PurchaseReturnsRead, originalEntity: Entities.PurchaseInvoice),
        PaymentAudit(Entities.Receipt, "Tahsilat", Permissions.ReceiptsRead),
        PaymentAudit(Entities.Disbursement, "Ödeme", Permissions.DisbursementsRead),
        PaymentAudit(Entities.SalesRefund, "Müşteriye para iadesi", Permissions.SalesRefundsRead),
        PaymentAudit(Entities.PurchaseRefund, "Tedarikçiden para iadesi", Permissions.PurchaseRefundsRead),
        new(Entities.LedgerAccount, "Hesap planı hesabı", Permissions.LedgerRead, new Dictionary<string, string>
        {
            ["companyId"] = "Şirket", ["code"] = "Hesap kodu", ["name"] = "Hesap adı", ["allowsPosting"] = "Hareket görür", ["status"] = "Durum",
        }, "code"),
        new(Entities.JournalEntry, "Yevmiye fişi", Permissions.JournalRead, new Dictionary<string, string>
        {
            ["companyId"] = "Şirket", ["number"] = "Fiş no", ["status"] = "Durum", ["source"] = "Kaynak", ["sourceId"] = "Kaynak belge",
            ["sourceNumber"] = "Kaynak belge no", ["entryDate"] = "Fiş tarihi", ["description"] = "Açıklama", ["totalDebit"] = "Borç toplamı",
            ["totalCredit"] = "Alacak toplamı", ["reversalOfId"] = "Ters kaydı alınan fiş", ["reversedById"] = "Ters kayıt fişi",
            ["reverseReason"] = "Ters kayıt gerekçesi", ["postedAt"] = "Kesinleşme zamanı", ["postedBy"] = "Kesinleştiren", ["createdBy"] = "Oluşturan",
            ["lines"] = "Satırlar",
        }, "number")
        {
            UserFields = ["postedBy", "createdBy"],
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["draft"] = "Taslak", ["posted"] = "Kesinleşti", ["reversed"] = "Ters kaydı alındı" },
            },
        },
        new(Entities.EDocument, "e-Belge", Permissions.EDocumentsRead, new Dictionary<string, string>
        {
            ["companyId"] = "Şirket", ["invoiceId"] = "Fatura", ["invoiceNumber"] = "Fatura no", ["kind"] = "Belge türü", ["scenario"] = "Senaryo",
            ["ettn"] = "ETTN", ["number"] = "Belge no", ["status"] = "Durum", ["provider"] = "Sağlayıcı", ["isSimulation"] = "Simülasyon",
            ["providerReference"] = "Sağlayıcı referansı", ["issueDate"] = "Belge tarihi", ["currency"] = "Para birimi", ["grossTotal"] = "Genel toplam",
            ["receiverName"] = "Alıcı", ["receiverTaxNumber"] = "Alıcı vergi numarası", ["receiverAlias"] = "Alıcı etiketi", ["xmlSha256"] = "İçerik özeti (SHA-256)",
            ["attempts"] = "Belirsiz deneme sayısı", ["lastError"] = "Son hata", ["sentAt"] = "Gönderim zamanı", ["completedAt"] = "Sonuç zamanı",
            ["cancelledAt"] = "İptal zamanı", ["cancelledBy"] = "İptal eden", ["cancelReason"] = "İptal gerekçesi", ["createdAt"] = "Oluşturma zamanı",
            ["createdBy"] = "Oluşturan", ["events"] = "Durum geçmişi",
        }, "number")
        {
            References = new Dictionary<string, string> { ["invoiceId"] = Entities.SalesInvoice },
            UserFields = ["cancelledBy", "createdBy"],
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = EDocumentStatusNames,
                ["kind"] = new Dictionary<string, string> { ["e-invoice"] = "e-Fatura", ["e-archive"] = "e-Arşiv" },
                ["scenario"] = new Dictionary<string, string> { ["basic"] = "Temel fatura", ["commercial"] = "Ticari fatura" },
            },
        },
        new(Entities.EDocumentProfile, "e-Belge ayarı", Permissions.EDocumentsRead, new Dictionary<string, string>
        {
            ["companyId"] = "Şirket", ["sellerName"] = "Satıcı ünvanı", ["taxNumber"] = "Vergi numarası", ["taxOffice"] = "Vergi dairesi",
            ["address"] = "Adres", ["district"] = "İlçe", ["city"] = "İl", ["eInvoiceEnabled"] = "e-Fatura mükellefi", ["senderAlias"] = "Gönderici etiketi",
            ["invoicePrefix"] = "e-Fatura ön eki", ["archivePrefix"] = "e-Arşiv ön eki", ["defaultScenario"] = "Varsayılan senaryo", ["provider"] = "Sağlayıcı",
        }, "sellerName")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["defaultScenario"] = new Dictionary<string, string> { ["basic"] = "Temel fatura", ["commercial"] = "Ticari fatura" },
            },
        },
    ];

    private static readonly IReadOnlyDictionary<string, string> EDocumentStatusNames = new Dictionary<string, string>
    {
        ["queued"] = "Kuyrukta", ["sending"] = "Gönderiliyor", ["sent"] = "Gönderildi", ["delivered"] = "GİB'e ulaştı", ["accepted"] = "Kabul edildi",
        ["rejected"] = "Reddedildi", ["failed"] = "Hata", ["cancelled"] = "İptal edildi",
    };

    /// <summary>
    /// Gönderim işinin sistem kimliği (ADR-0046): iş oturumsuz çalışır ve yalnızca bu aboneliğin bildirdiği izinleri taşır. Olay işlemez.
    /// </summary>
    IReadOnlyList<EventSubscription> IModule.EventSubscriptions { get; } =
    [
        EventSubscription.For<EDocumentSenderAnchor>(
            EDocumentSendJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.EDocument],
            [Permissions.EDocumentsRead, Permissions.EDocumentsSend]),
    ];

    /// <summary>
    /// e-belge gönderim işi (ADR-0046, ADR-0065): dakikada bir, kuyrukta iş varken 5 saniyede bir; muhasebe modülü yazılabilir olan her tenant için.
    /// Yapılandırma <c>Jobs:accounting.e-documents</c>.
    /// </summary>
    IReadOnlyList<ModuleJobDefinition> IModule.Jobs { get; } =
    [
        ModuleJobDefinition.For<EDocumentSendJob>(EDocumentSendJob.JobKey, TimeSpan.FromSeconds(60), EDocumentSendJob.Identity) with { BusyInterval = TimeSpan.FromSeconds(5) },
    ];

    private static AuditedEntity PaymentAudit(string entityKey, string displayName, string readPermission) =>
        new(entityKey, displayName, readPermission, new Dictionary<string, string>
        {
            ["companyId"] = "Şirket", ["accountId"] = "Cari hesap", ["kind"] = "Tür", ["number"] = "Makbuz no", ["status"] = "Durum",
            ["paymentDate"] = "Tarih", ["amount"] = "Tutar", ["currency"] = "Para birimi", ["method"] = "Ödeme yöntemi", ["reference"] = "Referans",
            ["notes"] = "Notlar", ["allocatedAmount"] = "Eşlenen tutar", ["unallocatedAmount"] = "Eşlenmeyen tutar (avans)", ["accountName"] = "Ünvan",
            ["ownerId"] = "Sorumlu", ["cancelledAt"] = "İptal zamanı", ["cancelledBy"] = "İptal eden", ["cancelReason"] = "İptal gerekçesi",
            ["createdBy"] = "Oluşturan", ["allocations"] = "Eşlenen faturalar",
            ["exchangeRate"] = "Kur", ["exchangeRateDate"] = "Kur tarihi", ["fxDifferenceLocal"] = "Kur farkı (TRY)",
        }, "number")
        {
            References = new Dictionary<string, string> { ["accountId"] = Entities.Account },
            UserFields = ["ownerId", "cancelledBy", "createdBy"],
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["recorded"] = "Kaydedildi", ["cancelled"] = "İptal edildi" },
                ["method"] = new Dictionary<string, string> { ["cash"] = "Nakit", ["bank"] = "Banka havalesi/EFT", ["card"] = "Kredi kartı", ["check"] = "Çek", ["other"] = "Diğer" },
            },
        };

    private static AuditedEntity InvoiceAudit(
        string entityKey, string displayName, string readPermission, string supplierDocumentLabel = "Tedarikçi belge no", string? originalEntity = null) =>
        new(entityKey, displayName, readPermission, new Dictionary<string, string>
        {
            ["companyId"] = "Şirket", ["accountId"] = "Cari hesap", ["kind"] = "Tür", ["number"] = "Fatura no",
            ["supplierDocumentNo"] = supplierDocumentLabel, ["status"] = "Durum", ["invoiceDate"] = "Fatura tarihi", ["dueDate"] = "Vade tarihi",
            ["currency"] = "Para birimi", ["exchangeRate"] = "Kur", ["exchangeRateDate"] = "Kur tarihi", ["netTotal"] = "Ara toplam",
            ["taxTotal"] = "KDV", ["grossTotal"] = "Genel toplam", ["grossTotalLocal"] = "Genel toplam (TRY)", ["accountName"] = "Ünvan",
            ["taxNumber"] = "Vergi numarası", ["taxOffice"] = "Vergi dairesi", ["address"] = "Adres", ["ownerId"] = "Sorumlu", ["notes"] = "Notlar",
            ["issuedAt"] = "Kesim zamanı", ["issuedBy"] = "Kesen", ["cancelledAt"] = "İptal zamanı", ["cancelledBy"] = "İptal eden",
            ["cancelReason"] = "İptal gerekçesi", ["createdBy"] = "Oluşturan", ["lines"] = "Kalemler", ["paidAmount"] = "Ödenen tutar",
            ["openAmount"] = "Açık tutar", ["paymentStatus"] = "Ödeme durumu", ["returnedAmount"] = "İade edilen tutar",
            ["originalInvoiceId"] = "Asıl fatura", ["originalInvoiceNumber"] = "Asıl fatura no",
            ["sourceOrderNumber"] = "Kaynak sipariş",
        }, "number")
        {
            References = originalEntity is null
                ? new Dictionary<string, string> { ["accountId"] = Entities.Account }
                : new Dictionary<string, string> { ["accountId"] = Entities.Account, ["originalInvoiceId"] = originalEntity },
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
        new(Entities.SalesReturn, "Satıştan iade"),
        new(Entities.PurchaseReturn, "Alıştan iade"),
        new(Entities.Receipt, "Tahsilat"),
        new(Entities.Disbursement, "Ödeme"),
        new(Entities.SalesRefund, "Müşteriye para iadesi"),
        new(Entities.PurchaseRefund, "Tedarikçiden para iadesi"),
        new(Entities.LedgerAccount, "Hesap planı hesabı"),
        new(Entities.JournalEntry, "Yevmiye fişi"),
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
        new(SharedEntities.Party, Permissions.SalesReturnsRead),
        new(SharedEntities.Party, Permissions.PurchaseReturnsRead),
    ];

    /// <summary>Firmanın nerede kullanıldığı (silme ve birleştirme koruması).</summary>
    IReadOnlyList<SharedRecordReference> IModule.SharedRecordReferences { get; } =
    [
        new(SharedEntities.Party, Entities.Account, "partyId", "cari hesap"),
    ];

    /// <summary>Muhasebe uç noktaları (<c>/api/accounting</c>) modüldedir (ADR-0046); grup host tarafından açılır.</summary>
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        AccountingEndpoints.MapEndpoints(routes);
        EDocumentEndpoints.MapEndpoints(routes);
    }

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<InvoiceWorkflowGate>();
        services.AddScoped<AccountingStoreContext>();
        services.AddScoped<IRecordStore, AccountRecordStore>();
        services.AddScoped<IRecordStore, SalesInvoiceRecordStore>();
        services.AddScoped<IRecordStore, PurchaseInvoiceRecordStore>();
        services.AddScoped<IRecordStore, SalesReturnRecordStore>();
        services.AddScoped<IRecordStore, PurchaseReturnRecordStore>();
        services.AddScoped<IReturnableLines, ReturnableLines>();
        services.AddScoped<IInvoiceWorkflow, InvoiceWorkflow>();
        services.AddScoped<IOrderInvoicing, OrderInvoicing>();
        services.AddScoped<IOrderBillingGuard, OrderBillingGuard>();
        services.AddScoped<IRecordStore, ReceiptRecordStore>();
        services.AddScoped<IRecordStore, DisbursementRecordStore>();
        services.AddScoped<IRecordStore, SalesRefundRecordStore>();
        services.AddScoped<IRecordStore, PurchaseRefundRecordStore>();
        services.AddScoped<IPaymentWorkflow, PaymentWorkflow>();
        services.AddScoped<IAccountStatement, AccountStatement>();
        services.AddScoped<BalanceVisibility>();
        services.AddScoped<IRecordStore, LedgerAccountRecordStore>();
        services.AddScoped<IRecordStore, JournalEntryRecordStore>();
        services.AddScoped<IJournalWorkflow, JournalWorkflow>();
        services.AddScoped<ITrialBalance, TrialBalance>();
        services.AddScoped<IFxRevaluation, FxRevaluation>();
        services.AddScoped<ILedgerTemplateLoader, LedgerTemplateLoader>();
        services.AddScoped<AutoJournal>();
        services.AddScoped<Modulix.Modules.Accounting.Contracts.IPayrollJournalPoster, PayrollJournalPoster>();
        services.AddScoped<Modulix.Modules.Accounting.Contracts.IExpenseJournalPoster, ExpenseJournalPoster>();
        services.AddScoped<Modulix.Modules.Accounting.Contracts.IPayrollPaymentJournalPoster, PayrollPaymentJournalPoster>();
        services.AddScoped<EDocumentGate>();
        services.AddScoped<IRecordStore, EDocumentRecordStore>();
        services.AddScoped<IRecordStore, EDocumentProfileRecordStore>();
        services.AddScoped<IEDocumentWorkflow, EDocumentWorkflow>();
        services.AddScoped<EDocumentSendJob>();
        services.AddScoped<EDocumentSenderAnchor>();
        services.AddSingleton<IEDocumentProvider, SimulationEDocumentProvider>();
        services.AddSingleton<IEDocumentProviders, EDocumentProviders>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, SalesInvoiceTimelineSource>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, PurchaseInvoiceTimelineSource>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, ReceiptTimelineSource>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, DisbursementTimelineSource>();
    }
}
