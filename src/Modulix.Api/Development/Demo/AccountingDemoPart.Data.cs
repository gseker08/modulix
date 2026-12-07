using static Modulix.Api.Development.Demo.DemoMasterData;

namespace Modulix.Api.Development.Demo;

// Muhasebe örnek verisinin tabloları. Cariler ana verideki firmalardır; tutarlar KDV hariç, KDV oranı hizmetlerde %20'dir.
public sealed partial class AccountingDemoPart
{
    private enum DemoInvoiceState
    {
        Draft,
        Issued,
        Cancelled,
    }

    private enum DemoJournalState
    {
        Draft,
        Posted,
        Reversed,
    }

    private sealed record DemoInvoiceLine(string Name, decimal Quantity, decimal UnitPrice, decimal TaxRate = 20m, decimal Discount = 0m);

    /// <summary>Fatura: <see cref="DaysAgo"/> gün önce düzenlendi. <see cref="DocumentNo"/> yalnızca alış faturasında (tedarikçinin belge numarası).</summary>
    private sealed record DemoInvoice(
        string Key, string Party, int DaysAgo, DemoInvoiceState State, DemoInvoiceLine[] Lines, string? Notes = null, string? DocumentNo = null,
        string? CancelReason = null);

    /// <summary>
    /// Tahsilat/ödeme. <see cref="InvoiceKey"/> verilirse o faturaya eşlenir (<see cref="Share"/> faturanın ne kadarı); verilmezse
    /// <see cref="Amount"/> en eski vadeden otomatik eşlenir, artan tutar caride avans kalır.
    /// </summary>
    private sealed record DemoPayment(
        string Party, int DaysAgo, string Method, string Reference, string? InvoiceKey = null, decimal Share = 1m, decimal? Amount = null,
        string? Notes = null, string? CancelReason = null);

    private sealed record DemoJournalLine(string Code, decimal Debit, decimal Credit);

    private sealed record DemoJournal(int DaysAgo, string Description, DemoJournalState State, DemoJournalLine[] Lines, string? ReverseReason = null);

    /// <summary>Kısmi iadesi yazılan satış faturası.</summary>
    private const string ReturnedInvoiceKey = "anka-depolama";

    /// <summary>e-Belge olarak gönderilen kesilmiş satış faturaları.</summary>
    private static readonly string[] EDocumentInvoiceKeys = ["anka-tasima", "ege-ihracat"];

    private static readonly DemoInvoice[] SalesInvoices =
    [
        new("anka-tasima", AnkaGida, 58, DemoInvoiceState.Issued,
        [
            new("İstanbul (Tuzla) – Ankara komple tır taşıması", 6m, 28500m),
            new("Soğuk zincir farkı (frigorifik dorse)", 6m, 4200m),
        ], "Ekim ayı sevkiyatları."),
        new("marmara-proje", MarmaraOtomotiv, 51, DemoInvoiceState.Issued,
        [
            new("Bursa – Kocaeli pres hattı proje taşıması (lowbed)", 2m, 64000m),
            new("Yol izin belgesi ve refakat aracı", 2m, 9500m),
        ]),
        new("ege-ihracat", EgeTekstil, 44, DemoInvoiceState.Issued,
        [
            new("İzmir (Çiğli) – İstanbul (Ambarlı) konteyner çekimi", 8m, 17250m),
            new("Liman bekleme ücreti (saat)", 12m, 950m, Discount: 10m),
        ], "İhracat yüklemeleri; liman bekleme %10 indirimli."),
        new("anka-depolama", AnkaGida, 37, DemoInvoiceState.Issued,
        [
            new("Depolama hizmeti (palet/ay)", 420m, 310m),
            new("Elleçleme: giriş-çıkış (palet)", 610m, 85m),
        ], "Kasım ayı depo hizmet bedeli."),
        new("marmara-milkrun", MarmaraOtomotiv, 30, DemoInvoiceState.Issued,
        [
            new("Bursa – Kocaeli milk-run seferi (günlük)", 22m, 9800m),
        ]),
        new("bosfor-adr", BosforKimya, 23, DemoInvoiceState.Issued,
        [
            new("Gebze – Mersin ADR'li tanker taşıması", 3m, 47500m),
            new("Antrepo ardiye bedeli (gün)", 18m, 1250m),
        ]),
        new("ege-dagitim", EgeTekstil, 16, DemoInvoiceState.Issued,
        [
            new("İstanbul içi mağaza dağıtımı (nokta)", 140m, 620m),
            new("Değerli yük sigorta primi", 1m, 6400m),
        ]),
        new("bosfor-iptal", BosforKimya, 14, DemoInvoiceState.Cancelled,
        [
            new("Mersin – Gebze ADR'li tanker dönüş taşıması", 4m, 39500m),
        ], CancelReason: "Müşteri unvanı hatalı girildi; fatura yeniden düzenlenecek."),
        new("bosfor-tasima", BosforKimya, 12, DemoInvoiceState.Issued,
        [
            new("Mersin – Gebze ADR'li tanker dönüş taşıması", 4m, 39500m),
        ]),
        new("kuzey-mobilya", KuzeyMobilya, 190, DemoInvoiceState.Issued,
        [
            new("Kayseri – İstanbul komple tır taşıması", 5m, 31000m),
            new("Yükleme-boşaltma hizmeti", 5m, 2750m),
        ], "Pasife alınan müşterinin son faturası; vadesi geçti, tahsil edilemedi."),
        new("marmara-taslak", MarmaraOtomotiv, 1, DemoInvoiceState.Draft,
        [
            new("Bursa – Kocaeli pres hattı proje taşıması (lowbed)", 1m, 64000m),
        ], "Teslim tutanağı bekleniyor; onaydan sonra kesilecek."),
        new("ege-taslak", EgeTekstil, 0, DemoInvoiceState.Draft,
        [
            new("İzmir (Çiğli) – İstanbul (Ambarlı) konteyner çekimi", 3m, 17250m),
        ]),
    ];

    private static readonly DemoInvoice[] PurchaseInvoices =
    [
        new("petro-ekim", PetroYakit, 55, DemoInvoiceState.Issued,
        [
            new("Motorin (litre) – filo yakıt kartı", 14200m, 44.85m),
        ], "Ekim ayı yakıt ekstresi.", DocumentNo: "PTR2026000018432"),
        new("yildiz-taseron", YildizNakliyat, 41, DemoInvoiceState.Issued,
        [
            new("Taşeron sefer bedeli: Adana – İstanbul", 5m, 33500m),
            new("Taşeron sefer bedeli: İstanbul – Gaziantep", 3m, 41000m),
        ], DocumentNo: "YLD2026000000771"),
        new("guven-kasko", GuvenSigorta, 34, DemoInvoiceState.Issued,
        [
            new("Filo kasko poliçesi yenileme (araç)", 8m, 38750m, TaxRate: 0m),
            new("Taşıyıcı sorumluluk sigortası (yıllık)", 1m, 96000m, TaxRate: 0m),
        ], "Sigorta primleri KDV'den istisnadır.", DocumentNo: "GVN2026000005208"),
        new("petro-kasim", PetroYakit, 25, DemoInvoiceState.Issued,
        [
            new("Motorin (litre) – filo yakıt kartı", 15650m, 45.10m),
            new("AdBlue (litre)", 820m, 21.50m),
        ], "Kasım ayı yakıt ekstresi.", DocumentNo: "PTR2026000020117"),
        new("sahin-musavirlik", SahinGumruk, 19, DemoInvoiceState.Issued,
        [
            new("Antrepo beyannamesi müşavirlik hizmeti", 14m, 3250m),
        ], DocumentNo: "SHN2026000000394"),
        new("yildiz-iptal", YildizNakliyat, 9, DemoInvoiceState.Cancelled,
        [
            new("Taşeron sefer bedeli: Adana – İstanbul", 2m, 33500m),
        ], DocumentNo: "YLD2026000000802", CancelReason: "Mükerrer kayıt; aynı seferler önceki faturada yer alıyor."),
        new("petro-taslak", PetroYakit, 2, DemoInvoiceState.Draft,
        [
            new("Motorin (litre) – filo yakıt kartı", 6100m, 45.40m),
        ], "Aralık ilk hafta ara ekstresi; mutabakat bekleniyor.", DocumentNo: "PTR2026000021560"),
    ];

    private static readonly DemoPayment[] Receipts =
    [
        new(AnkaGida, 30, "bank", "HVL-20261107-4471", InvoiceKey: "anka-tasima", Notes: "Vadesinde havale ile tahsil edildi."),
        new(MarmaraOtomotiv, 22, "bank", "EFT-20261115-1093", InvoiceKey: "marmara-proje", Share: 0.5m, Notes: "İlk taksit; kalan tutar ay sonunda."),
        new(EgeTekstil, 15, "bank", "HVL-20261122-7820", InvoiceKey: "ege-ihracat"),
        new(MarmaraOtomotiv, 8, "bank", "EFT-20261129-3316", Amount: 360000m, Notes: "Toplu ödeme; artan tutar avans olarak caride kaldı."),
        new(BosforKimya, 6, "cash", "KASA-0147", Amount: 25000m, Notes: "Ardiye bedeline mahsuben nakit tahsilat."),
        new(EgeTekstil, 4, "bank", "HVL-20261203-5502", Amount: 40000m, Notes: "Hatalı cari seçildi.", CancelReason: "Tahsilat yanlış cariye işlendi."),
    ];

    private static readonly DemoPayment[] Disbursements =
    [
        new(PetroYakit, 24, "bank", "EFT-20261113-9001", InvoiceKey: "petro-ekim"),
        new(YildizNakliyat, 12, "bank", "EFT-20261125-9014", InvoiceKey: "yildiz-taseron", Share: 0.6m, Notes: "Sefer evrakları tamamlanan kısım ödendi."),
        new(GuvenSigorta, 10, "bank", "EFT-20261127-9020", InvoiceKey: "guven-kasko"),
        new(SahinGumruk, 3, "bank", "EFT-20261204-9033", Amount: 60000m, Notes: "Fatura bedeli ve gelecek ay için avans."),
    ];

    // Tekdüzen hesap planı ana hesap kodları: 100 Kasa, 102 Bankalar, 257 Birikmiş Amortismanlar,
    // 770 Genel Yönetim Giderleri, 780 Finansman Giderleri.
    private static readonly DemoJournal[] JournalEntries =
    [
        new(40, "Banka hesap işletim ücreti ve EFT masrafları (Kasım)", DemoJournalState.Posted,
        [
            new("780", 1850m, 0m),
            new("102", 0m, 1850m),
        ]),
        new(27, "Kasadan bankaya para yatırma", DemoJournalState.Posted,
        [
            new("102", 45000m, 0m),
            new("100", 0m, 45000m),
        ]),
        new(18, "Ofis kira gideri (Aralık)", DemoJournalState.Reversed,
        [
            new("770", 85000m, 0m),
            new("102", 0m, 85000m),
        ], ReverseReason: "Kira tutarı hatalı girildi; doğru tutarla yeniden kaydedilecek."),
        new(17, "Ofis kira gideri (Aralık) – düzeltilmiş", DemoJournalState.Posted,
        [
            new("770", 82500m, 0m),
            new("102", 0m, 82500m),
        ]),
        new(1, "Dönem sonu amortisman kaydı (taslak)", DemoJournalState.Draft,
        [
            new("770", 126400m, 0m),
            new("257", 0m, 126400m),
        ]),
    ];
}
