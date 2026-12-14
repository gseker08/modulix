using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Boyss Petrokimya CRM verisinin diğer bölümlerin (sipariş, muhasebe) adıyla başvurduğu sabitleri: ürün kodları ve fiyat listesi adları.
/// </summary>
public static class BoyssCrmData
{
    /// <summary>Örnek veride kullanılan sabit USD/TRY kuru (teklifin raporlama kuru ve TL liste fiyatları).</summary>
    public const decimal UsdRate = 42.00m;

    public const string Lldpe = "PO-LLDPE-F";
    public const string Hdpe = "PO-HDPE-B";
    public const string PpHomo = "PO-PPH-R";
    public const string PpCopo = "PO-PPC-I";
    public const string Abs = "MP-ABS-GP";
    public const string Polikarbonat = "MP-PC-OPT";
    public const string Sbs = "TE-SBS-1475";
    public const string Sebs = "TE-SEBS-6150";
    public const string Tpu = "TE-TPU-85A";
    public const string SPvc = "PV-SPVC-K67";
    public const string Eva = "PV-EVA-18";
    public const string Sbr = "SK-SBR-1502";
    public const string Nbr = "SK-NBR-33";
    public const string Epdm = "SK-EPDM-70";
    public const string Br = "SK-BR-CIS";
    public const string Dcp99 = "OP-DCP-99";
    public const string Dcp40 = "OP-DCP-40";
    public const string Bipb = "OP-BIPB-96";
    public const string Tbpb = "OP-TBPB";
    public const string Bpo = "OP-BPO-75";
    public const string Ath = "AG-ATH-4";
    public const string Mdh = "AG-MDH-5";
    public const string Ato = "AG-ATO-998";
    public const string App = "AG-APP-II";
    public const string Dbdpe = "AG-DBDPE";
    public const string CaZnProfil = "PS-CAZN-P";
    public const string CaZnKablo = "PS-CAZN-K";
    public const string MetilKalay = "PS-MTIN-181";
    public const string Esbo = "PS-ESBO";
    public const string Ao1010 = "ST-AO-1010";
    public const string Ao168 = "ST-AO-168";
    public const string AoBlend = "ST-AO-B225";
    public const string Hals770 = "ST-HALS-770";
    public const string Hals944 = "ST-HALS-944";
    public const string Uv531 = "ST-UV-531";
    public const string Mbs = "PD-MBS-IM";
    public const string Cpe = "PD-CPE-135";
    public const string AkrilikProses = "PD-ACR-PA";
    public const string Erukamid = "PD-ERU-SL";
    public const string PeWax = "PD-PEW-L";
    public const string Vtmo = "BA-VTMO";
    public const string Ameo = "BA-AMEO";
    public const string Tespt = "BA-SI69";
    public const string PpMah = "BA-PPMAH";
    public const string Dbtdl = "MK-DBTDL";
    public const string CinkoOktoat = "MK-ZNOCT";
    public const string KobaltOktoat = "MK-COOCT";
    public const string Dotp = "PL-DOTP";
    public const string Dinp = "PL-DINP";
    public const string Doa = "PL-DOA";
    public const string Totm = "PL-TOTM";
    public const string TiO2 = "PG-TIO2-R";
    public const string KarbonSiyahi = "PG-CB-N330";
    public const string KalsiyumKarbonat = "PG-CACO3-K";
    public const string CinkoOksit = "PG-ZNO-995";
    public const string StearikAsit = "PG-STA-1801";
    public const string Mek = "SV-MEK";
    public const string EtilAsetat = "SV-ETAC";
    public const string Aseton = "SV-ACE";
    public const string SevkiyatKompleArac = "HZ-NAK-FTL";
    public const string SevkiyatAdrFarki = "HZ-NAK-ADR";
    public const string SevkiyatParsiyel = "HZ-NAK-PRS";
    public const string LaboratuvarDestegi = "HZ-LAB-ANL";
    public const string NumuneSeti = "HZ-NUM-SET";
    public const string AntrepoArdiye = "MS-ANT-ARD";
    public const string PaletDepozitosu = "MS-PLT-DEP";
    public const string PvcProfilPaketi = "PK-PVC-PROFIL";
    public const string XlpeKabloPaketi = "PK-XLPE-KABLO";
    public const string EpdmHamurPaketi = "PK-EPDM-PRK";

    public const string UsdListe = "Liste Fiyatları 2026 (USD)";
    public const string TlListe = "Liste Fiyatları 2026 (TL)";
    public const string BayiListe = "Bayi Fiyat Listesi 2026 (USD)";
    public const string MarmaraKabloListe = "Marmara Kablo Yıllık Anlaşma Fiyatları (USD)";
    public const string MaliyetArtiListe = "2027 1. Çeyrek Maliyet Artı Fiyat Taslağı (USD)";
    public const string OncekiYilListe = "Liste Fiyatları 2025 (USD) – Arşiv";
}

// Boyss Petrokimya kataloğu: birim grupları (ambalaj birimleriyle), kategoriler, ürünler, formülasyon paketleri (isteğe bağlı bileşenli),
// ilişkili ürünler, indirim listeleri (hacim aralıklı), fiyat listeleri (tutar, liste yüzdesi, maliyet artı; kalem birimi ve indirim
// listesi bağıyla), ek ücret kuralı ve indirim politikaları. Ürün grupları firmanın genel web sitesindeki başlıklardır; kalite adları
// jenerik kimyasal adlardır, kodlar, fiyatlar ve maliyetler uydurmadır.
internal sealed partial class CrmDemoRun
{
    /// <summary>Birim grubu: temel birim ve ona (ya da <see cref="BoyssUnit.Parent"/> birimine) göre tanımlı ambalaj birimleri.</summary>
    private sealed record BoyssUnitGroup(string Name, string BaseCode, string BaseName, BoyssUnit[] Units);

    private sealed record BoyssUnit(string Code, string Name, string Parent, decimal Quantity);

    /// <summary>
    /// Ürün kartı. <see cref="Usd"/> temel birim (kg) başına USD liste fiyatıdır; hizmet ve masraflarda boştur, onlar <see cref="Try"/> ile
    /// yalnızca TL listesine girer. <see cref="PriceUnit"/> fiyat kaleminin birimidir (boşsa temel birim; ör. dolgular ton başına fiyatlanır).
    /// <see cref="Discount"/> fiyat kalemine bağlanan indirim listesinin anahtarıdır.
    /// </summary>
    private sealed record BoyssProduct(
        string Code, string Name, string Category, decimal? Usd, string Description, string? Discount = null, string Kind = "Product",
        string Unit = "KG", string? PriceUnit = null, decimal? Try = null, string Status = "Active", string? Tags = null, int Precision = 0,
        int? DurationMinutes = null, string? DeliveryMode = null);

    private sealed record BoyssDiscountList(string Key, string Name, string Kind, string? Currency, (decimal Begin, decimal? End, decimal Value)[] Ranges, bool Active = true);

    private const string TonajIndirimi = "tonaj";
    private const string KatkiIndirimi = "katki";
    private const string PeroksitIndirimi = "peroksit";
    private const string PlastifiyanIndirimi = "plastifiyan";
    private const string SolventIndirimi = "solvent";

    private static readonly BoyssUnitGroup[] BoyssUnitGroups =
    [
        new("Ağırlık", "KG", "Kilogram",
        [
            new("TON", "Ton", "KG", 1_000m),
            new("TORBA", "Torba (25 kg)", "KG", 25m),
            new("PALET", "Palet (40 torba)", "TORBA", 40m),
            new("BIGBAG", "Big bag (1 ton)", "TON", 1m),
            new("KOVA", "Kova (20 kg)", "KG", 20m),
            new("VARIL", "Varil (200 kg)", "KG", 200m),
            new("IBC", "IBC (5 varil)", "VARIL", 5m),
            new("TANKER", "Tanker (24 ton)", "TON", 24m),
        ]),
        new("Adet", "ADET", "Adet", [new("KOLI", "Koli (12 adet)", "ADET", 12m)]),
        new("Sevkiyat", "SEFER", "Sefer", []),
        new("Süre", "SAAT", "Saat", [new("GUN", "Gün (24 saat)", "SAAT", 24m)]),
    ];

    private static readonly CategoryRow[] BoyssCategories =
    [
        new("Polimerler", null),
        new("Poliolefinler", "Polimerler"),
        new("Mühendislik Plastikleri", "Polimerler"),
        new("Termoplastik Elastomerler", "Polimerler"),
        new("PVC ve EVA", "Polimerler"),
        new("Sentetik Kauçuklar", null),
        new("Organik Peroksitler", null),
        new("Alev Geciktiriciler", null),
        new("PVC Isı Stabilizatörleri", null),
        new("Polimer Stabilizatörleri", null),
        new("Antioksidanlar", "Polimer Stabilizatörleri"),
        new("Işık Stabilizatörleri", "Polimer Stabilizatörleri"),
        new("Polimer Düzenleyiciler", null),
        new("Bağlayıcı Ajanlar", null),
        new("Metal Katalizörler", null),
        new("Plastifiyanlar", null),
        new("Pigmentler ve Dolgular", null),
        new("Solventler", null),
        new("Hizmetler ve Masraflar", null),
        new("Formülasyon Paketleri", null),
    ];

    private static readonly BoyssProduct[] BoyssProducts =
    [
        new(BoyssCrmData.Lldpe, "LLDPE Film Sınıfı (MFI 1,0 – C4)", "Poliolefinler", 1.18m,
            "Streç ve ambalaj filmi için lineer düşük yoğunluklu polietilen; 25 kg torba, 1.375 kg palet.", TonajIndirimi, Tags: "polietilen, film"),
        new(BoyssCrmData.Hdpe, "HDPE Şişirme Sınıfı (MFI 0,35)", "Poliolefinler", 1.22m,
            "Bidon ve şişe şişirme için yüksek yoğunluklu polietilen.", TonajIndirimi, Tags: "polietilen, şişirme"),
        new(BoyssCrmData.PpHomo, "PP Homopolimer Rafya Sınıfı (MFI 3,0)", "Poliolefinler", 1.15m,
            "Rafya, çuval ve BOPP için polipropilen homopolimer.", TonajIndirimi, Tags: "polipropilen"),
        new(BoyssCrmData.PpCopo, "PP Kopolimer Enjeksiyon Sınıfı (MFI 25)", "Poliolefinler", 1.28m,
            "Otomotiv ve beyaz eşya parçaları için darbe dayanımlı blok kopolimer.", TonajIndirimi, Tags: "polipropilen, enjeksiyon, otomotiv"),
        new(BoyssCrmData.Abs, "ABS Genel Amaçlı Enjeksiyon Sınıfı", "Mühendislik Plastikleri", 1.85m,
            "Elektronik gövde ve otomotiv iç trim parçaları için ABS.", TonajIndirimi, Tags: "ABS, enjeksiyon"),
        new(BoyssCrmData.Polikarbonat, "Polikarbonat Şeffaf Ekstrüzyon Sınıfı", "Mühendislik Plastikleri", 2.60m,
            "Levha ve profil ekstrüzyonu için UV katkılı şeffaf polikarbonat.", TonajIndirimi, Tags: "polikarbonat"),
        new(BoyssCrmData.Sbs, "SBS Lineer Blok Kopolimer (stiren %31)", "Termoplastik Elastomerler", 2.35m,
            "Ayakkabı tabanı, bitüm modifikasyonu ve yapıştırıcı için SBS.", TonajIndirimi, Tags: "SBS, elastomer"),
        new(BoyssCrmData.Sebs, "SEBS Hidrojene Blok Kopolimer", "Termoplastik Elastomerler", 4.20m,
            "Yumuşak dokunuşlu TPE compound ve medikal uygulamalar için SEBS.", Tags: "SEBS, elastomer"),
        new(BoyssCrmData.Tpu, "TPU Ester Bazlı 85 Shore A", "Termoplastik Elastomerler", 3.80m,
            "Hortum, kablo kılıfı ve taban için aşınmaya dayanıklı termoplastik poliüretan.", Tags: "TPU"),
        new(BoyssCrmData.SPvc, "S-PVC K67 Süspansiyon Reçine", "PVC ve EVA", 0.98m,
            "Profil, boru ve kablo için süspansiyon PVC reçinesi; big bag ya da 25 kg torba.", TonajIndirimi, Tags: "PVC"),
        new(BoyssCrmData.Eva, "EVA %18 VA (MFI 2,5)", "PVC ve EVA", 1.75m,
            "Köpük taban, kablo ve sıcak eriyik yapıştırıcı için etilen vinil asetat.", TonajIndirimi, Tags: "EVA"),

        new(BoyssCrmData.Sbr, "SBR 1502 Emülsiyon Stiren Bütadien Kauçuk", "Sentetik Kauçuklar", 1.95m,
            "Lastik sırtı, konveyör bant ve taban için genel amaçlı SBR; 35 kg balya.", TonajIndirimi, Tags: "kauçuk, SBR"),
        new(BoyssCrmData.Nbr, "NBR %33 ACN Nitril Kauçuk", "Sentetik Kauçuklar", 2.85m,
            "Yağa dayanıklı conta, hortum ve o-ring için nitril kauçuk.", TonajIndirimi, Tags: "kauçuk, NBR"),
        new(BoyssCrmData.Epdm, "EPDM (Mooney 70, ENB %4,5)", "Sentetik Kauçuklar", 2.95m,
            "Otomotiv fitili ve çatı membranı için peroksit ve kükürtle kürlenebilir EPDM.", TonajIndirimi, Tags: "kauçuk, EPDM"),
        new(BoyssCrmData.Br, "BR Yüksek Cis Polibütadien Kauçuk", "Sentetik Kauçuklar", 2.10m,
            "Lastik ve darbe modifikasyonu için yüksek cis polibütadien.", TonajIndirimi, Tags: "kauçuk, BR"),

        new(BoyssCrmData.Dcp99, "Dikümil Peroksit %99 (DCP)", "Organik Peroksitler", 4.90m,
            "XLPE kablo ve kauçuk çapraz bağlama için kristal DCP; 20 kg kova. ADR sınıf 5.2, serin depolama.", PeroksitIndirimi, Tags: "peroksit, ADR, çapraz bağlama"),
        new(BoyssCrmData.Dcp40, "Dikümil Peroksit %40 (kalsiyum karbonat taşıyıcılı)", "Organik Peroksitler", 2.75m,
            "Kauçuk hamuru için toz DCP; 25 kg torba.", PeroksitIndirimi, Tags: "peroksit, kauçuk"),
        new(BoyssCrmData.Bipb, "BIPB %96 Kokusuz Çapraz Bağlayıcı", "Organik Peroksitler", 14.50m,
            "Koku istenmeyen EVA taban ve EPDM profil için düşük dozajlı çapraz bağlayıcı.", PeroksitIndirimi, Tags: "peroksit, kokusuz"),
        new(BoyssCrmData.Tbpb, "tert-Bütil Perbenzoat (TBPB)", "Organik Peroksitler", 5.60m,
            "SMC/BMC ve doymamış polyester kürlemesi için sıvı peroksit; ADR sınıf 5.2.", PeroksitIndirimi, Tags: "peroksit, ADR, polyester"),
        new(BoyssCrmData.Bpo, "Benzoil Peroksit %75 (su ıslatmalı)", "Organik Peroksitler", 4.10m,
            "Akrilik ve polyester reçine başlatıcısı; 25 kg kutu.", PeroksitIndirimi, Tags: "peroksit, ADR"),

        new(BoyssCrmData.Ath, "Alüminyum Hidroksit (ATH) İnce Öğütülmüş D50 4 µm", "Alev Geciktiriciler", 0.82m,
            "Halojensiz (HFFR) kablo compoundu için alev geciktirici dolgu; ton başına fiyatlanır.", KatkiIndirimi, PriceUnit: "TON", Tags: "HFFR, kablo"),
        new(BoyssCrmData.Mdh, "Magnezyum Hidroksit (MDH) Yüzey Kaplamalı", "Alev Geciktiriciler", 1.35m,
            "Yüksek proses sıcaklıklı HFFR compoundlar için kaplamalı MDH.", KatkiIndirimi, Tags: "HFFR"),
        new(BoyssCrmData.Ato, "Antimon Trioksit %99,8", "Alev Geciktiriciler", 32.00m,
            "Halojenli alev geciktirici sistemlerde sinerjist.", KatkiIndirimi, Tags: "sinerjist"),
        new(BoyssCrmData.App, "Amonyum Polifosfat Faz II", "Alev Geciktiriciler", 3.40m,
            "Kabaran (intumesan) boya ve poliolefinler için halojensiz alev geciktirici.", KatkiIndirimi, Tags: "intumesan, boya"),
        new(BoyssCrmData.Dbdpe, "Dekabromodifenil Etan (DBDPE)", "Alev Geciktiriciler", 6.20m,
            "Stirenik ve poliolefin compoundlar için bromlu alev geciktirici.", KatkiIndirimi, Tags: "bromlu"),

        new(BoyssCrmData.CaZnProfil, "Kalsiyum-Çinko Stabilizatör (profil için tek paket)", "PVC Isı Stabilizatörleri", 3.10m,
            "Kurşunsuz pencere profili formülasyonları için kayganlaştırıcı içeren tek paket stabilizatör.", KatkiIndirimi, Tags: "PVC, kurşunsuz"),
        new(BoyssCrmData.CaZnKablo, "Kalsiyum-Çinko Stabilizatör (kablo için)", "PVC Isı Stabilizatörleri", 3.35m,
            "70 °C ve 90 °C PVC kablo izolasyon ve kılıf compoundları için.", KatkiIndirimi, Tags: "PVC, kablo"),
        new(BoyssCrmData.MetilKalay, "Metil Kalay Merkaptit Stabilizatör", "PVC Isı Stabilizatörleri", 9.80m,
            "Şeffaf rijit PVC film ve levha için sıvı kalay stabilizatör; 220 kg varil.", KatkiIndirimi, Tags: "PVC, şeffaf"),
        new(BoyssCrmData.Esbo, "Epokside Soya Yağı (ESBO)", "PVC Isı Stabilizatörleri", 1.65m,
            "Yardımcı stabilizatör ve ikincil plastifiyan; IBC ya da varil.", PlastifiyanIndirimi, Tags: "PVC, yardımcı stabilizatör"),

        new(BoyssCrmData.Ao1010, "Antioksidan 1010 (fenolik)", "Antioksidanlar", 4.60m,
            "Poliolefin ve mühendislik plastikleri için birincil antioksidan.", KatkiIndirimi, Tags: "antioksidan"),
        new(BoyssCrmData.Ao168, "Antioksidan 168 (fosfit)", "Antioksidanlar", 4.20m,
            "Proses stabilitesi için ikincil antioksidan; 1010 ile sinerjik.", KatkiIndirimi, Tags: "antioksidan"),
        new(BoyssCrmData.AoBlend, "Antioksidan Blend B225 (1010/168 1:1)", "Antioksidanlar", 4.55m,
            "Tozumasız granül karışım; tek dozajla proses ve uzun dönem ısıl kararlılık.", KatkiIndirimi, Tags: "antioksidan, blend"),
        new(BoyssCrmData.Hals770, "HALS 770 Işık Stabilizatörü", "Işık Stabilizatörleri", 9.50m,
            "Kalın kesitli PP ve ABS parçalar için düşük molekül ağırlıklı HALS.", KatkiIndirimi, Tags: "HALS, UV"),
        new(BoyssCrmData.Hals944, "HALS 944 Polimerik Işık Stabilizatörü", "Işık Stabilizatörleri", 11.20m,
            "Sera filmi ve rafya için düşük göçlü polimerik HALS.", KatkiIndirimi, Tags: "HALS, UV, film"),
        new(BoyssCrmData.Uv531, "UV Absorber 531 (benzofenon)", "Işık Stabilizatörleri", 8.40m,
            "PE, PVC ve kaplamalar için UV soğurucu.", KatkiIndirimi, Tags: "UV"),

        new(BoyssCrmData.Mbs, "MBS Darbe Mukavemet Arttırıcı (şeffaf PVC)", "Polimer Düzenleyiciler", 3.25m,
            "Şeffaf PVC film ve şişe için darbe modifiye edici.", KatkiIndirimi, Tags: "PVC, darbe"),
        new(BoyssCrmData.Cpe, "CPE 135A Darbe Modifiye Edici", "Polimer Düzenleyiciler", 1.55m,
            "Rijit PVC profil ve boru için klorlu polietilen.", KatkiIndirimi, Tags: "PVC, darbe"),
        new(BoyssCrmData.AkrilikProses, "Akrilik Proses Yardımcısı", "Polimer Düzenleyiciler", 2.90m,
            "PVC'de jelleşmeyi hızlandırır, eriyik mukavemetini artırır.", KatkiIndirimi, Tags: "PVC, proses"),
        new(BoyssCrmData.Erukamid, "Erukamid Kaydırıcı (slip)", "Polimer Düzenleyiciler", 4.80m,
            "Poliolefin filmlerde sürtünme katsayısını düşüren kaydırıcı.", KatkiIndirimi, Tags: "film, slip"),
        new(BoyssCrmData.PeWax, "PE Wax (düşük yoğunluk)", "Polimer Düzenleyiciler", 2.15m,
            "Masterbatch ve PVC için dış kayganlaştırıcı ve dispersiyon yardımcısı.", KatkiIndirimi, Tags: "masterbatch, kayganlaştırıcı"),

        new(BoyssCrmData.Vtmo, "Vinil Trimetoksi Silan (VTMO)", "Bağlayıcı Ajanlar", 4.40m,
            "Silanla çapraz bağlanan PE (PEX-b) kablo ve boru için; 190 kg varil.", KatkiIndirimi, Tags: "silan, kablo"),
        new(BoyssCrmData.Ameo, "Amino Propil Trietoksi Silan (AMEO)", "Bağlayıcı Ajanlar", 6.90m,
            "Cam elyaf, mineral dolgu ve mastiklerde yapışma arttırıcı.", KatkiIndirimi, Tags: "silan, mastik"),
        new(BoyssCrmData.Tespt, "Kükürtlü Silan (TESPT) – lastik için", "Bağlayıcı Ajanlar", 5.30m,
            "Silika dolgulu lastik hamurlarında bağlayıcı ajan.", KatkiIndirimi, Tags: "silan, kauçuk"),
        new(BoyssCrmData.PpMah, "Maleik Anhidrit Aşılı PP Uyumlaştırıcı", "Bağlayıcı Ajanlar", 3.60m,
            "Cam elyaf ve mineral dolgulu PP compoundlarda uyumlaştırıcı.", KatkiIndirimi, Tags: "uyumlaştırıcı, compound"),

        new(BoyssCrmData.Dbtdl, "Dibütil Kalay Dilaurat (DBTDL)", "Metal Katalizörler", 16.50m,
            "Poliüretan, silan çapraz bağlama ve RTV silikon için organokalay katalizör; 25 kg bidon.", Tags: "organokalay, katalizör"),
        new(BoyssCrmData.CinkoOktoat, "Çinko Oktoat %18", "Metal Katalizörler", 3.90m,
            "Poliüretan ve alkid sistemler için yardımcı katalizör.", Tags: "katalizör"),
        new(BoyssCrmData.KobaltOktoat, "Kobalt Oktoat %10 (kurutucu)", "Metal Katalizörler", 12.40m,
            "Alkid boyalar için birincil kurutucu; polyester reçinede hızlandırıcı.", Tags: "kurutucu, boya"),

        new(BoyssCrmData.Dotp, "DOTP (Dioktil Tereftalat)", "Plastifiyanlar", 1.32m,
            "Ftalatsız genel amaçlı PVC plastifiyanı; tanker, IBC ya da varil.", PlastifiyanIndirimi, Tags: "plastifiyan, ftalatsız"),
        new(BoyssCrmData.Dinp, "DINP (Diizononil Ftalat)", "Plastifiyanlar", 1.38m,
            "Kablo, suni deri ve zemin kaplama için plastifiyan.", PlastifiyanIndirimi, Tags: "plastifiyan"),
        new(BoyssCrmData.Doa, "DOA (Dioktil Adipat)", "Plastifiyanlar", 2.05m,
            "Soğuğa dayanıklı streç film ve hortum için adipat plastifiyan.", PlastifiyanIndirimi, Tags: "plastifiyan, soğuk"),
        new(BoyssCrmData.Totm, "TOTM (Trioktil Trimellitat)", "Plastifiyanlar", 2.60m,
            "105 °C kablo ve otomotiv iç trim için düşük uçuculuklu plastifiyan.", PlastifiyanIndirimi, Tags: "plastifiyan, kablo"),

        new(BoyssCrmData.TiO2, "Titanyum Dioksit Rutil (klorür prosesi)", "Pigmentler ve Dolgular", 2.95m,
            "Boya, masterbatch ve PVC profil için yüksek örtücülüklü rutil pigment.", KatkiIndirimi, Tags: "pigment, beyaz"),
        new(BoyssCrmData.KarbonSiyahi, "Karbon Siyahı N330", "Pigmentler ve Dolgular", 1.45m,
            "Lastik ve teknik kauçuk için takviye edici dolgu; siyah masterbatch.", TonajIndirimi, Tags: "kauçuk, pigment"),
        new(BoyssCrmData.KalsiyumKarbonat, "Kalsiyum Karbonat Kaplamalı (2 µm)", "Pigmentler ve Dolgular", 0.21m,
            "Stearik asit kaplı mikronize kalsit; PVC ve poliolefin dolgusu. Ton başına fiyatlanır.", PriceUnit: "TON", Tags: "dolgu"),
        new(BoyssCrmData.CinkoOksit, "Çinko Oksit %99,5 (aktif)", "Pigmentler ve Dolgular", 2.70m,
            "Kauçuk vulkanizasyon aktivatörü.", KatkiIndirimi, Tags: "kauçuk, aktivatör"),
        new(BoyssCrmData.StearikAsit, "Stearik Asit (üçlü pres)", "Pigmentler ve Dolgular", 1.25m,
            "Kauçukta aktivatör, PVC'de kayganlaştırıcı.", KatkiIndirimi, Tags: "kauçuk, kayganlaştırıcı"),

        new(BoyssCrmData.Mek, "Metil Etil Keton (MEK)", "Solventler", 1.45m,
            "Boya, yapıştırıcı ve mürekkep için hızlı buharlaşan solvent; 165 kg varil ya da IBC. ADR sınıf 3.", SolventIndirimi, Tags: "solvent, ADR"),
        new(BoyssCrmData.EtilAsetat, "Etil Asetat", "Solventler", 1.10m,
            "Mürekkep ve laminasyon yapıştırıcıları için solvent. ADR sınıf 3.", SolventIndirimi, Tags: "solvent, ADR"),
        new(BoyssCrmData.Aseton, "Aseton", "Solventler", 0.95m,
            "Genel amaçlı solvent ve temizleyici; miktar kademeli fiyatlanır. ADR sınıf 3.", Tags: "solvent, ADR"),

        new(BoyssCrmData.SevkiyatKompleArac, "Yurt İçi Sevkiyat – Komple Araç", "Hizmetler ve Masraflar", null,
            "Tuzla ya da Çayırova depodan müşteri tesisine tenteli tır ile komple araç sevkiyat.", Kind: "Service", Unit: "SEFER", Try: 24_500m, Tags: "sevkiyat"),
        new(BoyssCrmData.SevkiyatAdrFarki, "ADR'li Sevkiyat Farkı", "Hizmetler ve Masraflar", null,
            "Peroksit ve solvent sevkiyatlarında ADR belgeli araç ve sürücü farkı; sefer başına.", Kind: "Service", Unit: "SEFER", Try: 6_500m, Tags: "sevkiyat, ADR"),
        new(BoyssCrmData.SevkiyatParsiyel, "Parsiyel Sevkiyat (palet başına)", "Hizmetler ve Masraflar", null,
            "Komple araç doldurmayan siparişlerde palet başına dağıtım bedeli.", Kind: "Service", Unit: "ADET", Try: 1_450m, Tags: "sevkiyat"),
        new(BoyssCrmData.LaboratuvarDestegi, "Laboratuvar Analizi ve Formülasyon Desteği", "Hizmetler ve Masraflar", null,
            "Müşteri numunesinde reometre, MFI ve ısıl kararlılık testleri; formülasyon önerisi raporu.", Kind: "Service", Unit: "SAAT", Try: 2_400m,
            Tags: "teknik destek", Precision: 1, DurationMinutes: 60, DeliveryMode: "Remote"),
        new(BoyssCrmData.NumuneSeti, "Numune Seti (5 × 1 kg)", "Hizmetler ve Masraflar", null,
            "Deneme üretimi için seçilen beş üründen birer kilogramlık numune; kargo dahil.", Unit: "ADET", Try: 1_250m, Tags: "numune", DeliveryMode: "Shipped"),
        new(BoyssCrmData.AntrepoArdiye, "Antrepo Ardiye Yansıtma", "Hizmetler ve Masraflar", null,
            "Müşteri talebiyle antrepoda bekletilen malın günlük ardiye bedeli.", Kind: "Expense", Unit: "GUN", Try: 950m, Tags: "masraf"),
        new(BoyssCrmData.PaletDepozitosu, "Palet Depozitosu (ahşap, ISPM-15)", "Hizmetler ve Masraflar", null,
            "İade edilmeyen palet başına yansıtılan bedel.", Kind: "Expense", Unit: "ADET", Try: 420m, Tags: "masraf"),

        new(BoyssCrmData.PvcProfilPaketi, "PVC Profil Formülasyon Paketi (124 kg karışım)", "Formülasyon Paketleri", 172.00m,
            "100 kg S-PVC reçine için kurşunsuz pencere profili reçetesi: stabilizatör, darbe modifiye edici, pigment ve dolgu. ESBO isteğe bağlıdır.",
            Unit: "ADET", Tags: "paket, PVC profil"),
        new(BoyssCrmData.XlpeKabloPaketi, "XLPE Kablo Çapraz Bağlama Paketi (102 kg karışım)", "Formülasyon Paketleri", 129.00m,
            "100 kg LLDPE için peroksitle çapraz bağlanan kablo izolasyon reçetesi: DCP ve antioksidan. Silan (VTMO) isteğe bağlıdır.",
            Unit: "ADET", Tags: "paket, kablo"),
        new(BoyssCrmData.EpdmHamurPaketi, "Peroksit Kürlü EPDM Hamur Paketi (162 kg karışım)", "Formülasyon Paketleri", 394.00m,
            "100 kg EPDM için otomotiv fitili reçetesi: karbon siyahı, DCP %40, çinko oksit ve stearik asit. TOTM isteğe bağlıdır.",
            Unit: "ADET", Tags: "paket, kauçuk"),

        // Satışta olmayan kartlar: taslak, pasif ve satıştan kaldırılmış (fiyat listesine girmez).
        new("TE-TPV-64A", "TPV 64 Shore A (EPDM/PP)", "Termoplastik Elastomerler", 3.95m,
            "Otomotiv körük ve conta için dinamik vulkanize TPE. 2027 portföyüne eklenecek; tedarikçi onayı bekleniyor.", Status: "Draft", Tags: "TPV, yeni"),
        new("PL-DOP", "DOP (Dioktil Ftalat)", "Plastifiyanlar", 1.30m,
            "REACH kısıtları nedeniyle satışı geçici olarak durduruldu; yerine DOTP önerilir.", Status: "Inactive", Tags: "plastifiyan"),
        new("AG-HBCD", "HBCD (Hekzabromosiklododekan)", "Alev Geciktiriciler", 7.10m,
            "Kalıcı organik kirletici mevzuatı nedeniyle 2025 sonunda portföyden çıkarıldı.", Status: "Withdrawn", Tags: "bromlu"),
    ];

    /// <summary>Paket bileşenleri: paket, bileşen, miktar (bileşenin temel biriminde, kg), isteğe bağlı mı.</summary>
    private static readonly (string Package, string Component, decimal Quantity, bool Optional)[] BoyssComponents =
    [
        (BoyssCrmData.PvcProfilPaketi, BoyssCrmData.SPvc, 100m, false),
        (BoyssCrmData.PvcProfilPaketi, BoyssCrmData.CaZnProfil, 4m, false),
        (BoyssCrmData.PvcProfilPaketi, BoyssCrmData.Cpe, 6m, false),
        (BoyssCrmData.PvcProfilPaketi, BoyssCrmData.AkrilikProses, 1.5m, false),
        (BoyssCrmData.PvcProfilPaketi, BoyssCrmData.TiO2, 4.5m, false),
        (BoyssCrmData.PvcProfilPaketi, BoyssCrmData.KalsiyumKarbonat, 8m, false),
        (BoyssCrmData.PvcProfilPaketi, BoyssCrmData.Esbo, 2m, true),
        (BoyssCrmData.XlpeKabloPaketi, BoyssCrmData.Lldpe, 100m, false),
        (BoyssCrmData.XlpeKabloPaketi, BoyssCrmData.Dcp99, 2m, false),
        (BoyssCrmData.XlpeKabloPaketi, BoyssCrmData.Ao1010, 0.3m, false),
        (BoyssCrmData.XlpeKabloPaketi, BoyssCrmData.Vtmo, 1.5m, true),
        (BoyssCrmData.EpdmHamurPaketi, BoyssCrmData.Epdm, 100m, false),
        (BoyssCrmData.EpdmHamurPaketi, BoyssCrmData.KarbonSiyahi, 50m, false),
        (BoyssCrmData.EpdmHamurPaketi, BoyssCrmData.Dcp40, 6m, false),
        (BoyssCrmData.EpdmHamurPaketi, BoyssCrmData.CinkoOksit, 5m, false),
        (BoyssCrmData.EpdmHamurPaketi, BoyssCrmData.StearikAsit, 1m, false),
        (BoyssCrmData.EpdmHamurPaketi, BoyssCrmData.Totm, 10m, true),
    ];

    /// <summary>İlişkili ürünler: ürün, ilişkili ürün, tür (UpSell, CrossSell, Accessory, Substitute), iki yönlü mü, geçerlilik sonu (gün farkı).</summary>
    private static readonly (string Product, string Related, string Type, bool TwoWay, int? ValidToDays)[] BoyssRelations =
    [
        (BoyssCrmData.Dcp99, BoyssCrmData.Bipb, "UpSell", false, null),
        (BoyssCrmData.Dcp99, BoyssCrmData.Dcp40, "Substitute", true, null),
        (BoyssCrmData.Dcp99, BoyssCrmData.SevkiyatAdrFarki, "Accessory", false, null),
        (BoyssCrmData.Tbpb, BoyssCrmData.SevkiyatAdrFarki, "Accessory", false, null),
        (BoyssCrmData.Tbpb, BoyssCrmData.KobaltOktoat, "CrossSell", false, null),
        (BoyssCrmData.Ao1010, BoyssCrmData.Ao168, "CrossSell", true, null),
        (BoyssCrmData.Ao1010, BoyssCrmData.AoBlend, "UpSell", false, null),
        (BoyssCrmData.Hals770, BoyssCrmData.Hals944, "UpSell", false, null),
        (BoyssCrmData.Hals770, BoyssCrmData.Uv531, "CrossSell", true, null),
        (BoyssCrmData.SPvc, BoyssCrmData.CaZnProfil, "CrossSell", false, null),
        (BoyssCrmData.SPvc, BoyssCrmData.Dotp, "CrossSell", false, null),
        (BoyssCrmData.SPvc, BoyssCrmData.Mbs, "Accessory", false, null),
        (BoyssCrmData.SPvc, BoyssCrmData.PvcProfilPaketi, "UpSell", false, null),
        (BoyssCrmData.Dotp, BoyssCrmData.Dinp, "Substitute", true, null),
        (BoyssCrmData.Dotp, BoyssCrmData.Esbo, "CrossSell", false, null),
        (BoyssCrmData.Ath, BoyssCrmData.Mdh, "Substitute", true, null),
        (BoyssCrmData.Dbdpe, BoyssCrmData.Ato, "CrossSell", false, null),
        (BoyssCrmData.Sbr, BoyssCrmData.KarbonSiyahi, "CrossSell", false, null),
        (BoyssCrmData.Sbr, BoyssCrmData.Tespt, "CrossSell", false, null),
        (BoyssCrmData.Sbr, BoyssCrmData.Br, "CrossSell", true, null),
        (BoyssCrmData.Epdm, BoyssCrmData.Dcp40, "CrossSell", false, null),
        (BoyssCrmData.Epdm, BoyssCrmData.EpdmHamurPaketi, "UpSell", false, null),
        (BoyssCrmData.Lldpe, BoyssCrmData.Erukamid, "Accessory", false, null),
        (BoyssCrmData.Lldpe, BoyssCrmData.XlpeKabloPaketi, "UpSell", false, null),
        (BoyssCrmData.PpCopo, BoyssCrmData.PpMah, "CrossSell", false, null),
        (BoyssCrmData.Mek, BoyssCrmData.EtilAsetat, "Substitute", true, -30),
    ];

    /// <summary>İndirim listeleri: miktar (kg) aralığına göre yüzde ya da kg başına tutar. Sonuncusu sona ermiş kampanyadır (pasif).</summary>
    private static readonly BoyssDiscountList[] BoyssDiscountLists =
    [
        new(TonajIndirimi, "Polimer ve kauçuk tonaj indirimi", "Percent", null, [(10_000m, 24_999.99m, 1.5m), (25_000m, 99_999.99m, 3m), (100_000m, null, 4.5m)]),
        new(KatkiIndirimi, "Katkı ve stabilizatör hacim indirimi", "Percent", null, [(500m, 1_999.99m, 2m), (2_000m, 4_999.99m, 4m), (5_000m, null, 6m)]),
        new(PeroksitIndirimi, "Organik peroksit palet indirimi", "Percent", null, [(400m, 799.99m, 2.5m), (800m, null, 5m)]),
        new(PlastifiyanIndirimi, "Plastifiyan tanker indirimi (USD/kg)", "Amount", "USD", [(20_000m, 47_999.99m, 0.02m), (48_000m, null, 0.035m)]),
        new(SolventIndirimi, "Solvent IBC indirimi (TL/kg)", "Amount", "TRY", [(5_000m, 19_999.99m, 1m), (20_000m, null, 1.75m)]),
        new("kampanya", "2025 kauçuk fuarı kampanya indirimi", "Percent", null, [(1_000m, null, 3m)], Active: false),
    ];

    private readonly Dictionary<string, Guid> discountLists = new(StringComparer.Ordinal);

    public async Task SeedBoyssSettingsAsync()
    {
        (string Key, string Value)[] settings =
        [
            ("crm.quote.seller-details", "Boyss Petrokimya San. ve Tic. A.Ş. · Tatlısu Mah. Erkaya Sok. No: 1, Ümraniye / İstanbul · 0216 555 70 70 · Ümraniye V.D."),
            ("crm.quote.footer-note", "Fiyatlara KDV dahil değildir. Dövizli tekliflerde fatura tarihindeki TCMB döviz satış kuru esas alınır."),
            ("crm.quote.expiry-reminder-days", "3"),
            ("crm.quote.follow-up-days", "2"),
        ];
        JsonObject values = [];
        foreach ((string key, string value) in settings)
        {
            values[key] = new JsonObject { ["value"] = value, ["version"] = 0 };
        }

        await context.Api.PutAsync("/api/settings", new JsonObject { ["values"] = values }, ct);
    }

    public async Task SeedBoyssCatalogAsync()
    {
        DemoApi api = await As("volkan");

        // Birim grupları: grup temel birimiyle açılır; ambalaj birimleri temel birime ya da başka bir birime (zincir) bağlanır.
        foreach (BoyssUnitGroup group in BoyssUnitGroups)
        {
            Guid groupId = await CreateAsync(api, "crm.unit-group", new JsonObject
            {
                ["name"] = group.Name, ["baseUnitCode"] = group.BaseCode, ["baseUnitName"] = group.BaseName,
            });
            JsonArray created = await ListAsync(api, "crm.measure-unit", $"unitGroupId={groupId}");
            units[group.BaseCode] = created.Single()!["id"]!.GetValue<Guid>();
            foreach (BoyssUnit unit in group.Units)
            {
                units[unit.Code] = await CreateAsync(api, "crm.measure-unit", new JsonObject
                {
                    ["code"] = unit.Code, ["name"] = unit.Name, ["unitGroupId"] = groupId.ToString(),
                    ["parentUnitId"] = units[unit.Parent].ToString(), ["quantity"] = unit.Quantity,
                });
            }
        }

        Dictionary<string, Guid> categories = new(StringComparer.Ordinal);
        foreach (CategoryRow category in BoyssCategories)
        {
            categories[category.Name] = await CreateAsync(api, "crm.product-category", new JsonObject
            {
                ["name"] = category.Name,
                ["parentId"] = category.Parent is null ? null : categories[category.Parent].ToString(),
            });
        }

        await SeedTaxRatesAsync();

        foreach (BoyssProduct product in BoyssProducts)
        {
            // Maliyet ve liste fiyatı ithal mallarda USD'dir (maliyet liste fiyatının yaklaşık %84'ü); hizmetlerde TL.
            decimal? cost = product.Usd is { } usd ? decimal.Round(usd * 0.84m, 2) : product.Kind == "Expense" ? null : decimal.Round(product.Try!.Value * 0.72m, 2);
            string currency = product.Usd is null ? "TRY" : "USD";
            products[product.Code] = await CreateAsync(api, "crm.product", new JsonObject
            {
                ["code"] = product.Code,
                ["name"] = product.Name,
                ["description"] = product.Description,
                ["kind"] = product.Kind,
                ["status"] = product.Status,
                ["categoryId"] = categories[product.Category].ToString(),
                ["baseUnitId"] = units[product.Unit].ToString(),
                ["taxCategory"] = "KDV20",
                ["tags"] = product.Tags,
                ["quantityPrecision"] = product.Precision,
                ["cost"] = cost,
                ["costCurrency"] = currency,
                ["standardCost"] = cost is null ? null : decimal.Round(cost.Value * 0.98m, 2),
                ["listPrice"] = product.Usd ?? product.Try,
                ["listPriceCurrency"] = currency,
                ["serviceDurationMinutes"] = product.DurationMinutes,
                ["deliveryMode"] = product.DeliveryMode ?? (product.Kind == "Product" ? "Shipped" : null),
                ["chargeType"] = "OneTime",
                ["saleStart"] = product.Status == "Draft" ? Day(new DateOnly(Today.Year + 1, 1, 1)) : null,
                ["saleEnd"] = product.Status == "Withdrawn" ? Day(new DateOnly(Today.Year - 1, 12, 31)) : null,
            });
        }

        foreach ((string package, string component, decimal quantity, bool optional) in BoyssComponents)
        {
            await CreateAsync(api, "crm.product-component", new JsonObject
            {
                ["packageId"] = Product(package).ToString(), ["componentId"] = Product(component).ToString(), ["quantity"] = quantity,
                ["isOptional"] = optional,
            });
        }

        foreach ((string product, string related, string type, bool twoWay, int? validToDays) in BoyssRelations)
        {
            await CreateAsync(api, "crm.product-relationship", new JsonObject
            {
                ["productId"] = Product(product).ToString(), ["relatedProductId"] = Product(related).ToString(), ["type"] = type,
                ["direction"] = twoWay ? "TwoWay" : "OneWay",
                ["validTo"] = validToDays is { } days ? Day(Today.AddDays(days)) : null,
            });
        }
    }

    public async Task SeedBoyssPricingAsync()
    {
        DemoApi api = await As("nilay");
        DateTimeOffset yearStart = new(Today.Year, 1, 1, 0, 0, 0, TimeSpan.FromHours(3));
        BoyssProduct[] sellable = [.. BoyssProducts.Where(p => p.Status == "Active")];
        BoyssProduct[] goods = [.. sellable.Where(p => p.Usd is not null)];

        foreach (BoyssDiscountList list in BoyssDiscountLists)
        {
            Guid id = await CreateAsync(api, "crm.discount-list", new JsonObject { ["name"] = list.Name, ["kind"] = list.Kind, ["currency"] = list.Currency });
            foreach ((decimal begin, decimal? end, decimal value) in list.Ranges)
            {
                await CreateAsync(api, "crm.discount-list-range", new JsonObject
                {
                    ["discountListId"] = id.ToString(), ["beginQuantity"] = begin, ["endQuantity"] = end, ["value"] = value,
                });
            }

            if (!list.Active)
            {
                await api.UpdateRecordAsync("crm.discount-list", id, new JsonObject { ["isActive"] = false }, ct);
            }

            discountLists[list.Key] = id;
        }

        // USD liste: ithal malların tamamı. Kalem birimi boşsa kg; dolgular ton başına. Asetonda miktar kademesi, diğerlerinde indirim listesi.
        Guid usd = await CreateListAsync(api, BoyssCrmData.UsdListe, "USD", from: yearStart);
        foreach (BoyssProduct product in goods.Where(p => p.Code != BoyssCrmData.Aseton))
        {
            await AddBoyssPriceAsync(api, usd, product, product.Usd!.Value, "USD");
        }

        await AddPriceAsync(api, usd, BoyssCrmData.Aseton, 0.95m, 0m, 5_000m);
        await AddPriceAsync(api, usd, BoyssCrmData.Aseton, 0.91m, 5_000m, 20_000m);
        await AddPriceAsync(api, usd, BoyssCrmData.Aseton, 0.88m, 20_000m);
        await PublishAsync(api, usd);

        // TL liste: bütün satılabilir kalemler; ithal mallar sabit kurdan çevrilir, hizmet ve masraflar yalnızca bu listededir.
        Guid lira = await CreateListAsync(api, BoyssCrmData.TlListe, "TRY", from: yearStart);
        foreach (BoyssProduct product in sellable)
        {
            await AddBoyssPriceAsync(api, lira, product, product.Try ?? decimal.Round(product.Usd!.Value * BoyssCrmData.UsdRate, 2), "TRY");
        }

        await PublishAsync(api, lira);

        // Bayi listesi: liste fiyatının yüzdesi; fiyat yayımda hesaplanıp dondurulur, sente yuvarlanır.
        Guid dealer = await CreateListAsync(api, BoyssCrmData.BayiListe, "USD", "Segment", segment: "bayi", from: yearStart);
        string[] dealerProducts =
        [
            BoyssCrmData.Lldpe, BoyssCrmData.Hdpe, BoyssCrmData.PpHomo, BoyssCrmData.PpCopo, BoyssCrmData.SPvc, BoyssCrmData.Dotp, BoyssCrmData.Dinp,
            BoyssCrmData.CaZnProfil, BoyssCrmData.Ao1010, BoyssCrmData.Ao168, BoyssCrmData.TiO2, BoyssCrmData.KarbonSiyahi, BoyssCrmData.StearikAsit,
            BoyssCrmData.CinkoOksit, BoyssCrmData.Mek, BoyssCrmData.EtilAsetat,
        ];
        foreach (string code in dealerProducts)
        {
            await CreateAsync(api, "crm.price-list-item", new JsonObject
            {
                ["priceListId"] = dealer.ToString(), ["productId"] = Product(code).ToString(), ["pricingMethod"] = "PercentOfList",
                ["percent"] = code.StartsWith("PO-", StringComparison.Ordinal) ? 96m : 93m,
                ["roundingPolicy"] = "Nearest", ["roundingOption"] = "MultipleOf", ["roundingAmount"] = 0.01m,
            });
        }

        await PublishAsync(api, dealer);

        // Müşteriye özel yıllık anlaşma fiyatları.
        Guid cable = await CreateListAsync(api, BoyssCrmData.MarmaraKabloListe, "USD", "Customer", company: BoyssDemoData.MarmaraKablo, from: yearStart);
        (string Code, decimal Price)[] cablePrices =
        [
            (BoyssCrmData.Lldpe, 1.12m), (BoyssCrmData.Dcp99, 4.65m), (BoyssCrmData.Ao1010, 4.35m), (BoyssCrmData.Ath, 0.78m), (BoyssCrmData.CaZnKablo, 3.15m),
            (BoyssCrmData.Totm, 2.48m), (BoyssCrmData.Vtmo, 4.20m),
        ];
        foreach ((string code, decimal price) in cablePrices)
        {
            await AddPriceAsync(api, cable, code, price);
        }

        await PublishAsync(api, cable);

        // Gelecek çeyreğin taslağı: polimerler güncel maliyet üzerine kâr yüzdesiyle (maliyet artı), yukarı yuvarlanır; henüz yayımlanmadı.
        Guid costPlus = await CreateListAsync(api, BoyssCrmData.MaliyetArtiListe, "USD", from: yearStart.AddYears(1));
        foreach (BoyssProduct product in goods.Where(p => p.Category is "Poliolefinler" or "Mühendislik Plastikleri" or "Sentetik Kauçuklar"))
        {
            await CreateAsync(api, "crm.price-list-item", new JsonObject
            {
                ["priceListId"] = costPlus.ToString(), ["productId"] = Product(product.Code).ToString(), ["pricingMethod"] = "MarkupCurrentCost",
                ["costPercent"] = product.Category == "Poliolefinler" ? 16m : 21m,
                ["roundingPolicy"] = "Up", ["roundingOption"] = "MultipleOf", ["roundingAmount"] = 0.01m,
            });
        }

        // Önceki yılın listesi: yayımlandı, yıl sonunda arşivlendi.
        Guid previous = await CreateListAsync(api, BoyssCrmData.OncekiYilListe, "USD", from: yearStart.AddYears(-1), to: yearStart);
        foreach (BoyssProduct product in goods.Where(p => p.PriceUnit is null && p.Unit == "KG").Take(24))
        {
            await AddPriceAsync(api, previous, product.Code, decimal.Round(product.Usd!.Value * 0.94m, 2));
        }

        await PublishAsync(api, previous);
        await api.UpdateRecordAsync("crm.price-list", previous, new JsonObject { ["status"] = "Archived" }, ct);

        priceLists[BoyssCrmData.UsdListe] = usd;
        priceLists[BoyssCrmData.TlListe] = lira;

        await SeedBoyssMorePricingAsync(api, yearStart);
        await SeedBoyssSurchargeRulesAsync(api);
        await SeedBoyssDiscountPoliciesAsync(api);
    }

    /// <summary>Tutar yöntemli fiyat kalemi: ürünün fiyat birimi (ör. ton) ve para birimi uyan indirim listesiyle.</summary>
    private Task AddBoyssPriceAsync(DemoApi api, Guid listId, BoyssProduct product, decimal baseUnitPrice, string currency)
    {
        BoyssUnit? priceUnit = product.PriceUnit is null ? null : BoyssUnitGroups.SelectMany(g => g.Units).First(u => u.Code == product.PriceUnit);
        BoyssDiscountList? discount = product.Discount is null ? null : BoyssDiscountLists.First(d => d.Key == product.Discount);
        bool discountFits = discount is not null && (discount.Kind == "Percent" || discount.Currency == currency);
        return CreateAsync(api, "crm.price-list-item", new JsonObject
        {
            ["priceListId"] = listId.ToString(),
            ["productId"] = Product(product.Code).ToString(),
            ["minQuantity"] = 0m,
            ["unitPrice"] = priceUnit is null ? baseUnitPrice : baseUnitPrice * priceUnit.Quantity,
            ["unitId"] = priceUnit is null ? null : units[priceUnit.Code].ToString(),
            ["quantitySelling"] = product.Kind == "Service" && product.Unit != "SAAT" ? "Whole" : null,
            ["discountListId"] = discountFits ? discountLists[discount!.Key].ToString() : null,
        });
    }

    private async Task SeedBoyssSurchargeRulesAsync(DemoApi api)
    {
        JsonObject[] rules =
        [
            new()
            {
                ["name"] = "ADR evrak ve etiketleme bedeli", ["description"] = "Dikümil peroksit içeren tekliflerde tehlikeli madde evrakı ve etiketleme bedeli.",
                ["kind"] = "Fixed", ["amount"] = 85m, ["currency"] = "USD", ["priority"] = 10, ["taxRatePercent"] = 20m,
                ["conditions"] = new JsonArray(new JsonObject { ["key"] = $"quantity.{BoyssCrmData.Dcp99.ToLowerInvariant()}", ["operator"] = "GreaterThan", ["value"] = "0" }),
                ["presentation"] = "SeparateLine",
            },
            new()
            {
                ["name"] = "Asgari sipariş farkı", ["description"] = "Küçük siparişlerde elleçleme farkı. Yeni tarife yürürlüğe girene kadar pasif.",
                ["kind"] = "Fixed", ["amount"] = 2_500m, ["currency"] = "TRY", ["priority"] = 20, ["taxRatePercent"] = 20m,
                ["presentation"] = "SeparateLine", ["isActive"] = false,
            },
        ];
        foreach (JsonObject rule in rules)
        {
            await CreateAsync(api, "crm.surcharge-rule", rule);
        }
    }

    private async Task SeedBoyssDiscountPoliciesAsync(DemoApi api)
    {
        JsonObject[] policies =
        [
            new()
            {
                ["name"] = "Yıllık tonaj taahhüdü indirimi", ["percent"] = 3m, ["priority"] = 10, ["stackable"] = true,
                ["maxTotalPercent"] = 8m, ["approvalAbovePercent"] = 5m, ["validFrom"] = Day(new DateOnly(Today.Year, 1, 1)),
            },
            new()
            {
                ["name"] = "Peşin ödeme indirimi", ["percent"] = 1.5m, ["priority"] = 20, ["stackable"] = true, ["maxTotalPercent"] = 8m,
            },
            new()
            {
                ["name"] = "Bayi çeyrek ciro primi", ["percent"] = 2m, ["priority"] = 30, ["stackable"] = true, ["maxTotalPercent"] = 8m,
                ["approvalAbovePercent"] = 5m,
            },
            new()
            {
                ["name"] = "Yeni müşteri ilk sipariş indirimi", ["amount"] = 750m, ["currency"] = "USD", ["priority"] = 40, ["stackable"] = false,
                ["validFrom"] = Day(Today.AddMonths(-2)), ["validTo"] = Day(Today.AddMonths(4)),
            },
            new()
            {
                ["name"] = "Plastik fuarı kampanyası (sona erdi)", ["percent"] = 4m, ["priority"] = 50, ["stackable"] = false,
                ["validFrom"] = Day(Today.AddMonths(-3)), ["validTo"] = Day(Today.AddMonths(-2)), ["isActive"] = false,
            },
        ];
        foreach (JsonObject policy in policies)
        {
            await CreateAsync(api, "crm.discount-policy", policy);
        }
    }
}
