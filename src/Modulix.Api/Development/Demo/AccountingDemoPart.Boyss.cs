using static Modulix.Api.Development.Demo.BoyssDemoData;

namespace Modulix.Api.Development.Demo;

// Boyss Petrokimya'nın muhasebe örnek verisi: yurt içi satışlar TL faturalanır (USD fiyat, fatura günü kuruyla); tutarlar KDV hariçtir.
public sealed partial class AccountingDemoPart
{
    /// <summary>Bir demo firmasının muhasebe veri kümesi; bölüm adımları bu tablolardan yazar.</summary>
    private sealed record DemoBooks(
        DemoInvoice[] Sales, DemoInvoice[] Purchases, DemoPayment[] Receipts, DemoPayment[] Disbursements, DemoJournal[] Journal,
        string ReturnedInvoiceKey, decimal ReturnQuantity, string ReturnDocumentNo, string ReturnNotes, string[] EDocumentInvoiceKeys);

    // Özellik (alan değil): diğer dosyadaki statik tablolar ilklendikten sonra okunur.
    private static DemoBooks LogisticsBooks => new(
        SalesInvoices, PurchaseInvoices, Receipts, Disbursements, JournalEntries,
        ReturnedInvoiceKey, 2m, "ANK2026000000318", "Teslimatta hasar tespit edilen 2 palet için iade.", EDocumentInvoiceKeys);

    private static DemoBooks BooksFor(DemoSeedContext context) =>
        context.Profile == DemoProfiles.Petrochemical ? BoyssBooks : LogisticsBooks;

    private const string BoyssLldpeLine = "LLDPE Film Sınıfı (MFI 1,0 – C4) (kg)";
    private const string BoyssEpdmLine = "EPDM Kauçuk (orta ENB, Mooney 60) (kg)";
    private const string BoyssN330Line = "Karbon Siyahı N330 (kg)";
    private const string BoyssTiO2Line = "Titanyum Dioksit (rutil, klorür prosesi) (kg)";
    private const string BoyssPpCopoLine = "PP Kopolimer Enjeksiyon Sınıfı (kg)";
    private const string BoyssArdiyeLine = "Antrepo ardiye bedeli (palet/ay)";
    private const string BoyssEllecLine = "Elleçleme: giriş-çıkış (palet)";
    private const string BoyssAdrSevkLine = "ADR'li komple araç sevkiyat: Çayırova–Çerkezköy";

    private static readonly DemoBooks BoyssBooks = new(
        Sales:
        [
            new("akdeniz-sbs", AkdenizTaban, 170, DemoInvoiceState.Issued,
            [
                new("SBS Termoplastik Elastomer (kg)", 12_000m, 88.20m),
            ], "Pasife alınan müşterinin son faturası; vadesi geçti, tahsil edilemedi."),
            new("trakya-solvent-ekim", TrakyaBoya, 52, DemoInvoiceState.Issued,
            [
                new("Metil Etil Keton (MEK) (kg)", 20_000m, 58.00m),
                new("Etil Asetat (kg)", 15_000m, 44.00m),
                new(BoyssAdrSevkLine, 2m, 29_500m),
            ], "Ekim ayı solvent sevkiyatları."),
            new("cukurova-lldpe-1", CukurovaAmbalaj, 48, DemoInvoiceState.Issued,
            [
                new(BoyssLldpeLine, 100_000m, 48.30m),
            ], "İkinci yarı anlaşması; USD 1,15/kg, fatura günü kuru 42,00."),
            new("marmara-kasim", MarmaraKablo, 44, DemoInvoiceState.Issued,
            [
                new(BoyssLldpeLine, 80_000m, 47.04m),
                new("Dikümil Peroksit %99 (DCP) (kg)", 1_600m, 195.30m),
                new("Antioksidan 1010 (fenolik) (kg)", 240m, 182.70m),
            ], "Kasım ayı XLPE hammadde çekişi."),
            new("cukurova-lldpe-2", CukurovaAmbalaj, 38, DemoInvoiceState.Issued,
            [
                new(BoyssLldpeLine, 75_000m, 48.30m),
                new("Erukamid (kaydırıcı katkı) (kg)", 1_500m, 201.60m),
            ]),
            new("ege-kasim", EgeProfil, 33, DemoInvoiceState.Issued,
            [
                new("Ca-Zn Stabilizatör (profil tipi, tek paket) (kg)", 8_000m, 130.20m, Discount: 6m),
                new(BoyssTiO2Line, 9_000m, 123.90m),
            ], "Stabilizatörde hacim indirimi %6."),
            new("guney-dotp", GuneyKimya, 30, DemoInvoiceState.Issued,
            [
                new("DOTP Plastifiyan (kg, dökme tanker)", 24_000m, 54.60m),
            ], "Bayi fiyat listesiyle."),
            new("anadolu-epdm-1", AnadoluKaucuk, 25, DemoInvoiceState.Issued,
            [
                new(BoyssEpdmLine, 16_000m, 123.90m),
                new(BoyssN330Line, 8_000m, 52.50m),
                new("Dikümil Peroksit %40 (DCP-40, taşıyıcılı) (kg)", 2_400m, 142.80m),
            ], "4. çeyrek sevkiyatları, 1. parti."),
            new("anadolu-epdm-2", AnadoluKaucuk, 14, DemoInvoiceState.Issued,
            [
                new(BoyssEpdmLine, 16_000m, 123.90m),
                new(BoyssN330Line, 8_000m, 52.50m),
            ], "4. çeyrek sevkiyatları, 2. parti."),
            new("bursa-iptal", BursaOtomotivPlastik, 12, DemoInvoiceState.Cancelled,
            [
                new(BoyssPpCopoLine, 24_000m, 56.70m),
            ], CancelReason: "Fatura kuru hatalı girildi; doğru kurla yeniden düzenlenecek."),
            new("bursa-pp", BursaOtomotivPlastik, 11, DemoInvoiceState.Issued,
            [
                new(BoyssPpCopoLine, 24_000m, 54.60m),
            ], "Deneme partisi."),
            new("korfez-pigment", KorfezMasterbatch, 7, DemoInvoiceState.Issued,
            [
                new(BoyssTiO2Line, 20_000m, 123.90m),
                new(BoyssN330Line, 24_000m, 52.50m),
                new("Yurt içi sevkiyat: Tuzla–Dilovası (komple araç)", 2m, 18_900m),
            ]),
            new("marmara-taslak", MarmaraKablo, 1, DemoInvoiceState.Draft,
            [
                new(BoyssLldpeLine, 20_000m, 47.04m),
            ], "Teslim tutanağı bekleniyor; onaydan sonra kesilecek."),
            new("ege-taslak", EgeProfil, 0, DemoInvoiceState.Draft,
            [
                new(BoyssTiO2Line, 9_000m, 123.90m),
            ]),
        ],
        Purchases:
        [
            new("liman-solvent-ekim", LimanSolvent, 56, DemoInvoiceState.Issued,
            [
                new("Metil Etil Keton (MEK) (kg) – IBC", 22_000m, 49.50m),
                new("Etil Asetat (kg) – IBC", 16_000m, 37.20m),
            ], "Ekim ayı yurt içi solvent alımı.", DocumentNo: "LMN2026000004127"),
            new("tuzla-ardiye-ekim", TuzlaAntrepo, 45, DemoInvoiceState.Issued,
            [
                new(BoyssArdiyeLine, 640m, 285m),
                new(BoyssEllecLine, 410m, 95m),
            ], "Ekim ayı depo hizmet bedeli.", DocumentNo: "TZA2026000001893"),
            new("doruk-sevk-kasim", DorukAdr, 36, DemoInvoiceState.Issued,
            [
                new(BoyssAdrSevkLine, 6m, 24_500m),
                new("Komple araç sevkiyat: Tuzla–Konya", 4m, 27_000m),
            ], DocumentNo: "DRK2026000000642"),
            new("kuzey-musavirlik", KuzeyGumruk, 28, DemoInvoiceState.Issued,
            [
                new("İthalat beyannamesi müşavirlik hizmeti", 9m, 4_250m),
                new("Antrepo beyannamesi müşavirlik hizmeti", 6m, 3_250m),
            ], DocumentNo: "KZY2026000000517"),
            new("tuzla-ardiye-kasim", TuzlaAntrepo, 16, DemoInvoiceState.Issued,
            [
                new(BoyssArdiyeLine, 710m, 285m),
                new(BoyssEllecLine, 465m, 95m),
            ], "Kasım ayı depo hizmet bedeli.", DocumentNo: "TZA2026000002041"),
            new("doruk-iptal", DorukAdr, 9, DemoInvoiceState.Cancelled,
            [
                new(BoyssAdrSevkLine, 2m, 24_500m),
            ], DocumentNo: "DRK2026000000688", CancelReason: "Mükerrer kayıt; aynı seferler önceki faturada yer alıyor."),
            new("liman-taslak", LimanSolvent, 2, DemoInvoiceState.Draft,
            [
                new("Aseton (kg) – IBC", 10_000m, 31.80m),
            ], "Miktar mutabakatı bekleniyor.", DocumentNo: "LMN2026000004395"),
        ],
        Receipts:
        [
            new(TrakyaBoya, 20, "bank", "HVL-20261124-2284", Amount: 1_500_000m, Notes: "Toplu ödeme; en eski vadeden eşlendi."),
            new(CukurovaAmbalaj, 18, "bank", "EFT-20261126-6120", InvoiceKey: "cukurova-lldpe-1", Share: 0.5m, Notes: "İlk taksit; kalan tutar ay sonunda."),
            new(MarmaraKablo, 12, "bank", "HVL-20261202-7745", InvoiceKey: "marmara-kasim", Notes: "Vadesinden önce havale ile tahsil edildi."),
            new(AnadoluKaucuk, 8, "bank", "EFT-20261206-3091", InvoiceKey: "anadolu-epdm-1"),
            new(GuneyKimya, 5, "cash", "KASA-0212", Amount: 75_000m, Notes: "Bayi cari hesabına mahsuben nakit tahsilat."),
            new(EgeProfil, 4, "bank", "HVL-20261210-1508", Amount: 400_000m, Notes: "Hatalı cari seçildi.", CancelReason: "Tahsilat yanlış cariye işlendi."),
        ],
        Disbursements:
        [
            new(LimanSolvent, 26, "bank", "EFT-20261118-9101", InvoiceKey: "liman-solvent-ekim"),
            new(DorukAdr, 14, "bank", "EFT-20261130-9117", InvoiceKey: "doruk-sevk-kasim", Share: 0.6m, Notes: "Teslim tutanakları tamamlanan seferler ödendi."),
            new(TuzlaAntrepo, 12, "bank", "EFT-20261202-9123", InvoiceKey: "tuzla-ardiye-ekim"),
            new(KuzeyGumruk, 3, "bank", "EFT-20261211-9140", Amount: 80_000m, Notes: "Fatura bedeli ve gelecek ay beyannameleri için avans."),
        ],
        Journal:
        [
            new(40, "Banka hesap işletim ücreti ve akreditif masrafları (Kasım)", DemoJournalState.Posted,
            [
                new("780", 18_750m, 0m),
                new("102", 0m, 18_750m),
            ]),
            new(27, "Kasadan bankaya para yatırma", DemoJournalState.Posted,
            [
                new("102", 60_000m, 0m),
                new("100", 0m, 60_000m),
            ]),
            new(18, "Ümraniye merkez ofis kira gideri (Aralık)", DemoJournalState.Reversed,
            [
                new("770", 145_000m, 0m),
                new("102", 0m, 145_000m),
            ], ReverseReason: "Kira tutarı hatalı girildi; doğru tutarla yeniden kaydedilecek."),
            new(17, "Ümraniye merkez ofis kira gideri (Aralık) – düzeltilmiş", DemoJournalState.Posted,
            [
                new("770", 142_500m, 0m),
                new("102", 0m, 142_500m),
            ]),
            new(1, "Dönem sonu amortisman kaydı (taslak)", DemoJournalState.Draft,
            [
                new("770", 38_400m, 0m),
                new("257", 0m, 38_400m),
            ]),
        ],
        ReturnedInvoiceKey: "cukurova-lldpe-2", ReturnQuantity: 500m, ReturnDocumentNo: "CKR2026000000274",
        ReturnNotes: "Ambalajı yırtık teslim edilen 20 torba (500 kg) LLDPE için iade.",
        EDocumentInvoiceKeys: ["marmara-kasim", "anadolu-epdm-1"]);
}
