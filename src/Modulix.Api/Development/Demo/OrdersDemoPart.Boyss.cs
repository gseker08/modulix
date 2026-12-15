using static Modulix.Api.Development.Demo.BoyssDemoData;

namespace Modulix.Api.Development.Demo;

public sealed partial class OrdersDemoPart
{
    private const string BoyssPaymentTerms = "Fatura tarihinden itibaren 60 gün vadeli; dövizli faturada fatura tarihindeki TCMB döviz satış kuru esas alınır";
    private const string BoyssDeliveryTerms = "Teslim Tuzla ya da Çayırova depo çıkışlıdır; her lot analiz sertifikası (CoA) ve güvenlik bilgi formu (SDS) ile sevk edilir";

    private const string Kg = "Kilogram";
    private const string BoyssEpdm = "EPDM Kauçuk (orta ENB, Mooney 60)";
    private const string BoyssN330 = "Karbon Siyahı N330";
    private const string BoyssDcp40 = "Dikümil Peroksit %40 (DCP-40, taşıyıcılı)";
    private const string BoyssTiO2 = "Titanyum Dioksit (rutil, klorür prosesi)";
    private const string BoyssPeWax = "Polietilen Wax";
    private const string BoyssLldpe = "LLDPE Film Sınıfı (MFI 1,0 – C4)";
    private const string BoyssErukamid = "Erukamid (kaydırıcı katkı)";
    private const string BoyssMek = "Metil Etil Keton (MEK)";
    private const string BoyssEtilAsetat = "Etil Asetat";
    private const string BoyssDotp = "DOTP Plastifiyan";
    private const string BoyssCaZn = "Ca-Zn Stabilizatör (profil tipi, tek paket)";
    private const string BoyssPpCopo = "PP Kopolimer Enjeksiyon Sınıfı";
    private const string BoyssSevkDilovasi = "Yurt içi sevkiyat: Tuzla–Dilovası (komple araç)";
    private const string BoyssSevkCerkezkoy = "ADR'li komple araç sevkiyat: Çayırova–Çerkezköy";

    /// <summary>
    /// Boyss Petrokimya'nın siparişleri: depodan müşteriye kimyasal hammadde sevkiyatları (çoğu USD, kg bazında) ve sevkiyat hizmeti;
    /// yaşam döngüsünün her aşamasından örnek. Sahip anahtarları Boyss üyeleridir (baris, ozge, kerem).
    /// </summary>
    private static readonly DemoOrder[] BoyssOrders =
    [
        new(AnadoluKaucuk, "EPDM ve peroksit kür sistemi – 4. çeyrek sevkiyatları", "baris", "USD", DemoOrderStage.InOperation, -30, -4,
            "Selçuklu / Konya", "Konya OSB Evrenköy Cad. No: 34, Selçuklu / Konya",
            "Otomotiv fitili hattı için 48 ton EPDM, 24 ton N330 ve 2,4 ton DCP-40; Tuzla depodan üç parti halinde sevk.",
            "Peroksit 30 °C üzerinde taşınamaz; yaz aylarında frigorifik araç gerekir.",
            [new(P, BoyssEpdm, 48_000m, Kg, 2.95m), new(P, BoyssN330, 24_000m, Kg, 1.25m), new(P, BoyssDcp40, 2_400m, Kg, 3.40m)])
        {
            InfoRound = true,
            Deliveries =
            [
                new(-25, "Delivered", [(BoyssEpdm, 16_000m), (BoyssN330, 8_000m), (BoyssDcp40, 2_400m)], "Ayça Durmaz", "Lot analiz sertifikaları teslim edildi; peroksit soğuk odaya alındı.", true),
                new(-14, "Delivered", [(BoyssEpdm, 16_000m), (BoyssN330, 8_000m)], "Ayça Durmaz", "Balyalar sayılarak teslim alındı.", true),
                new(-5, "Delivered", [(BoyssEpdm, 16_000m), (BoyssN330, 8_000m)], "Mustafa Karataş", "Son parti; eksik ve hasar yok.", true),
            ],
            Final = "Close",
        },
        new(CukurovaAmbalaj, "LLDPE ikinci yarı anlaşması – Aralık çekişi", "baris", "USD", DemoOrderStage.InOperation, -20, -6,
            "Sarıçam / Adana", "Adana Hacı Sabancı OSB Turgut Özal Bulvarı No: 41, Sarıçam / Adana",
            "Aralık ayı çekişi: 175 ton LLDPE film sınıfı ve 1,5 ton erukamid; Çayırova antrepodan iki parti.",
            "İthalat partisinin gümrük işlemi gecikirse ikinci sevkiyat bir hafta kayar.",
            [new(P, BoyssLldpe, 175_000m, Kg, 1.15m), new(P, BoyssErukamid, 1_500m, Kg, 4.80m)])
        {
            Deliveries =
            [
                new(-18, "Delivered", [(BoyssLldpe, 100_000m)], "Okan Çetin", "Dört araç; big bag'ler hasarsız teslim alındı.", true),
                new(-8, "Delivered", [(BoyssLldpe, 75_000m), (BoyssErukamid, 1_500m)], "Okan Çetin", "Üç araç; erukamid torbaları ayrı palette.", true),
            ],
        },
        new(KorfezMasterbatch, "TiO2 ve karbon siyahı çeyrek alımı", "ozge", "USD", DemoOrderStage.InOperation, -9, 20,
            "Dilovası / Kocaeli", "Dilovası OSB 3. Kısım Tuna Cad. No: 9, Dilovası / Kocaeli",
            "40 ton rutil TiO2, 48 ton N330 ve 6 ton PE wax; Tuzla depodan dört komple araçla iki parti sevk.",
            "Karbon siyahı ayrı ambar kapısından teslim edilir; aynı araca TiO2 ile birlikte yüklenmez.",
            [
                new(P, BoyssTiO2, 40_000m, Kg, 2.95m), new(P, BoyssN330, 48_000m, Kg, 1.25m), new(P, BoyssPeWax, 6_000m, Kg, 2.15m),
                new(S, BoyssSevkDilovasi, 4m, "Sefer", 450m),
            ])
        {
            Priority = "High",
            Deliveries =
            [
                new(-7, "Delivered", [(BoyssTiO2, 20_000m), (BoyssN330, 24_000m)], "Melis Tan", "İlk parti; palet depozitosu tutanağa yazıldı.", true),
                new(6, "Planned", [(BoyssTiO2, 20_000m), (BoyssN330, 24_000m), (BoyssPeWax, 6_000m)], Note: "İkinci parti; PE wax aynı araçla gönderilecek."),
            ],
            Services = [new(BoyssSevkDilovasi, -7, "Confirmed", "Gökhan Ersoy")],
        },
        new(TrakyaBoya, "Solvent ve kurutucu çeyrek sevkiyatları", "ozge", "TRY", DemoOrderStage.InOperation, -3, 40,
            "Çerkezköy / Tekirdağ", "Çerkezköy OSB Fatih Bulvarı No: 19, Çerkezköy / Tekirdağ",
            "40 ton MEK ve 30 ton etil asetat (IBC) ile 500 kg kobalt oktoat; Çayırova antrepodan dört ADR'li araç.",
            "Sınıf 3 yanıcı sıvı: ADR belgeli sürücü ve araç zorunlu; IBC iadesi aynı araçla yapılır.",
            [
                new(P, BoyssMek, 40_000m, Kg, 60.90m), new(P, BoyssEtilAsetat, 30_000m, Kg, 46.20m),
                new(P, "Kobalt Oktoat %10 (kurutucu)", 500m, Kg, 520.80m), new(S, BoyssSevkCerkezkoy, 4m, "Sefer", 31_000m),
            ])
        {
            Priority = "High",
            Changes =
            [
                new("Approved", "Müşteri tank sahasındaki bakım nedeniyle teslimatların sabah vardiyasında yapılmasını istedi.",
                    [("operationsNotes", "Teslimatlar 08.00–12.00 arasında yapılacak; ADR ekipmanı girişte kontrol edilir.")],
                    DecisionNote: "Sevkiyat planı uygun, onaylandı."),
            ],
            Deliveries =
            [
                new(-2, "Rescheduled", [(BoyssMek, 10_000m)], Note: "Müşteri tank sahasında dolum hattı arızası; araç geri döndü."),
                new(9, "Planned", [(BoyssEtilAsetat, 15_000m)], Note: "İlk etil asetat partisi; 15 IBC."),
            ],
            Services = [new(BoyssSevkCerkezkoy, 9, "Planned")],
        },
        new(GuneyKimya, "Plastifiyan tanker siparişi (Kasım)", "kerem", "USD", DemoOrderStage.InOperation, -35, -20,
            "Akdeniz / Mersin", "Mersin Tarsus OSB 5. Cad. No: 3, Akdeniz / Mersin",
            "Bayi stoğu için iki tanker (48 ton) DOTP; Çayırova antrepodan dökme sevk.",
            "Tanker temizlik sertifikası olmadan dolum yapılmaz.",
            [new(P, BoyssDotp, 48_000m, Kg, 1.30m)])
        {
            Deliveries =
            [
                new(-30, "Delivered", [(BoyssDotp, 24_000m)], "Cansu Yıldırım", "İlk tanker; numune alındı, analiz uygun.", true),
                new(-22, "Cancelled", [(BoyssDotp, 24_000m)], Note: "Bayi ikinci tankeri stok fazlası nedeniyle erteledi."),
            ],
            Final = "ForceClose",
            FinalReason = "Bayi ikinci tankeri istemedi; kalan 24 ton sipariş kapatıldı.",
        },
        new(GuneyKimya, "Bayi stok siparişi – Aralık", "kerem", "USD", DemoOrderStage.Accepted, 4, 12,
            "Akdeniz / Mersin", "Mersin Tarsus OSB 5. Cad. No: 3, Akdeniz / Mersin",
            "Bayi fiyat listesiyle 24 ton DOTP, 48 ton PP homopolimer ve 5 ton Ca-Zn stabilizatör.",
            "Bayi deposu teslimatı yalnızca perşembe günleri kabul ediyor.",
            [new(P, BoyssDotp, 24_000m, Kg, 1.25m), new(P, "PP Homopolimer Rafya Sınıfı", 48_000m, Kg, 1.06m), new(P, BoyssCaZn, 5_000m, Kg, 2.95m)])
        {
            Team = "Depo ve sevkiyat ekibi",
            Jobs = "Awaiting",
        },
        new(MarmaraKablo, "Aralık XLPE hammadde çekişi", "baris", "USD", DemoOrderStage.HandoverSent, 3, 25,
            "Gebze / Kocaeli", "Gebze OSB 1600. Sok. No: 12, Gebze / Kocaeli",
            "Yıllık anlaşma kapsamında aylık çekiş: 80 ton LLDPE, 1,6 ton dikümil peroksit ve 240 kg antioksidan; haftalık sevkiyat.",
            "Peroksit teslimatı için ADR belgeli araç ve müşteri soğuk odasında yer teyidi gerekir.",
            [new(P, BoyssLldpe, 80_000m, Kg, 1.12m), new(P, "Dikümil Peroksit %99 (DCP)", 1_600m, Kg, 4.65m), new(P, "Antioksidan 1010 (fenolik)", 240m, Kg, 4.35m)])
        {
            Priority = "High",
        },
        new(BursaOtomotivPlastik, "PP kopolimer deneme partisi", "baris", "USD", DemoOrderStage.HandoverInfoRequested, 5, 15,
            "Nilüfer / Bursa", "Nilüfer OSB Sarı Cad. No: 22, Nilüfer / Bursa",
            "Tampon compoundu denemesi için 24 ton PP kopolimer enjeksiyon sınıfı.",
            "Deneme partisi OEM onay takvimine bağlı; gecikme çerçeve siparişi erteler.",
            [new(P, BoyssPpCopo, 24_000m, Kg, 1.30m)])
        {
            StageNote = "Teslimat silo dolumu mu olacak, big bag mi? Dökme araç için müşterinin silo bağlantı tipini teyit eder misiniz?",
        },
        new(EgeProfil, "Stabilizatör ve TiO2 – Ocak sevkiyatı", "ozge", "USD", DemoOrderStage.Approved, 15, 22,
            "Kemalpaşa / İzmir", "Kemalpaşa OSB 12. Cad. No: 7, Kemalpaşa / İzmir",
            "Ocak ayı için 8 ton tek paket Ca-Zn stabilizatör ve 9 ton rutil TiO2.",
            "Big bag teslimatında rampa 2 kullanılacak; randevu bir gün önce alınır.",
            [new(P, BoyssCaZn, 8_000m, Kg, 3.10m), new(P, BoyssTiO2, 9_000m, Kg, 2.95m)])
        {
            Changes =
            [
                new("Pending", "Müşteri yılbaşı duruşu nedeniyle teslimatı bir hafta ertelemek istiyor.",
                    [("plannedStartDate", "+22"), ("plannedDeliveryDate", "+29"), ("commitments", "Teslimat fabrika açılış günü sabah vardiyasında yapılacak.")]),
            ],
        },
        new(KorfezMasterbatch, "Erukamid deneme siparişi", "ozge", "USD", DemoOrderStage.PendingApproval, 20, 30,
            "Dilovası / Kocaeli", "Dilovası OSB 3. Kısım Tuna Cad. No: 9, Dilovası / Kocaeli",
            "Film masterbatch serisi denemesi için 1 ton erukamid.", "Numune onayı çıkmazsa sipariş iptal edilebilir.",
            [new(P, BoyssErukamid, 1_000m, Kg, 4.80m)]),
        new(AnadoluKaucuk, "2027 1. çeyrek EPDM ön siparişi", "baris", "USD", DemoOrderStage.Draft, 30, 90,
            "Selçuklu / Konya", "Konya OSB Evrenköy Cad. No: 34, Selçuklu / Konya",
            "2027 ilk çeyrek için 48 ton EPDM ön siparişi; ithalat partisi Ocak sonunda limanda.", "Navlun artışı fiyatı etkileyebilir.",
            [new(P, BoyssEpdm, 48_000m, Kg, 2.90m), new(P, BoyssN330, 24_000m, Kg, 1.25m)])
        {
            Partial = [(BoyssEpdm, 24_000m)],
        },
        new(TrakyaBoya, "Aseton spot siparişi", "ozge", "TRY", DemoOrderStage.ReturnedToDraft, 8, 12,
            "Çerkezköy / Tekirdağ", "Çerkezköy OSB Fatih Bulvarı No: 19, Çerkezköy / Tekirdağ",
            "Temizlik hattı için 10 ton aseton (IBC).", "Müşterinin açık hesap limiti dolmak üzere.",
            [new(P, "Aseton", 10_000m, Kg, 38.50m)])
        {
            StageNote = "Müşterinin vadesi geçmiş bakiyesi var; tahsilat yapılmadan sipariş onaylanamaz.",
        },
        new(EgeProfil, "CPE deneme partisi", "ozge", "USD", DemoOrderStage.CancelledDraft, 10, 14,
            "Kemalpaşa / İzmir", "Kemalpaşa OSB 12. Cad. No: 7, Kemalpaşa / İzmir",
            "Darbe modifiye edici denemesi için 6 ton CPE 135A.", "Müşteri alternatif tedarikçiyle de görüşüyor.",
            [new(P, "Klorlu Polietilen (CPE 135A)", 6_000m, Kg, 1.75m)])
        {
            StageNote = "Müşteri CPE'de başka tedarikçiyle anlaştı; sipariş iptal edildi.",
        },
    ];
}
