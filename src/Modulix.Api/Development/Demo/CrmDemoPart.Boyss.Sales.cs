using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Api.Jobs;
using static Modulix.Api.Development.Demo.BoyssCrmData;
using static Modulix.Api.Development.Demo.BoyssDemoData;

namespace Modulix.Api.Development.Demo;

// Boyss Petrokimya satış kayıtları: müşteri lokasyonları, müşteri adayları (web formu dahil), fırsatlar (ürün kalemleri ve rakiplerle),
// aktiviteler, teklifler (onay kuralları, sunum, kabul/ret) ve satış hedefleri. Tutarlar ağırlıkla USD'dir; kişiler ve firmalar uydurmadır.
internal sealed partial class CrmDemoRun
{
    private const string BoyssLeadFormOrigin = "https://www.boysspetrokimya.example";

    private static readonly LeadRow[] BoyssLeadRows =
    [
        new("kablosan", "baris", "HFFR kablo compoundu için ATH ve silan tedariki", "Cem", "Arıkan", "Kablosan Enerji Kabloları A.Ş.", "cem.arikan@kablosan.demo",
            "0532 555 61 01", "Satın Alma Müdürü", "Denizli", "elektrik-elektronik", "Event", "PlastEurasia İstanbul fuar standı", "High", "Alev geciktiriciler (ATH, MDH)",
            "Halojensiz kablo compoundu hattı devreye alınıyor; ayda 60 ton ATH ve 4 ton vinil silan için yıllık anlaşma isteniyor.",
            420_000m, 30, "Qualified", "Teknik şartname alındı; numune onayı sonrası fiyat çalışması yapılacak."),
        new("poliform", "ozge", "PVC pencere profilinde kurşunsuz stabilizatöre geçiş", "Sinem", "Karaca", "Poliform Yapı Profilleri A.Ş.", "sinem.karaca@poliform.demo",
            "0533 555 61 02", "Üretim Müdürü", "Sakarya", "insaat", "Referral", "Ege Plastik Profil tavsiyesi", "High", "PVC ısı stabilizatörleri",
            "Kurşun bazlı stabilizatörden kalsiyum-çinkoya geçiş; iki ekstrüzyon hattı için ayda 9 ton tek paket stabilizatör.",
            330_000m, 25, "Converted", "Deneme üretimi olumlu sonuçlandı."),
        new("baskent", "ozge", "MS polimer mastik için silan ve kalay katalizör", "Tuncay", "Öztürk", null, "tuncay.ozturk@baskentyapikimya.demo",
            "0541 555 48 11", "Teknik Müdür", "Ankara", "insaat", "Event", "Yapı kimyasalları teknik semineri", "Normal", "Bağlayıcı ajanlar ve metal katalizörler",
            "Yeni mastik serisi için amino silan ve DBTDL; ilk yıl 18 ton silan, 2 ton katalizör öngörülüyor.",
            160_000m, 40, "Converted", "Formülasyon onaylandı, ticari koşullar görüşülecek.", BaskentYapiKimya, "tuncay.ozturk@baskentyapikimya.demo"),
        new("hortum", "baris", "PVC hortum hattı için DOTP tanker alımı", "Yasin", "Demirel", null, "yasin.demirel@icanadoluhortum.demo",
            "0542 555 49 11", "Firma Sahibi", "Kayseri", "kimya-plastik-kaucuk", "Referral", "Güney Kimya yönlendirmesi", "High", "Plastifiyanlar (DOTP)",
            "Ayda iki tanker (48 ton) DOTP; mevcut tedarikçide teslim süresi uzadı.",
            760_000m, 15, "Converted", "Ödeme vadesi ve teslim planı konuşuldu.", IcAnadoluHortum, "yasin.demirel@icanadoluhortum.demo"),
        new("lastik", "baris", "Kaplama lastik hamuru için SBR ve karbon siyahı", "Erdem", "Bulut", "Doğu Kaplama Lastik Sanayi Ltd. Şti.", "erdem.bulut@dogukaplama.demo",
            "0535 555 61 05", "Fabrika Müdürü", "Erzurum", "otomotiv", "Phone", "Gelen arama", "Normal", "Sentetik kauçuklar",
            "Aylık 40 ton SBR 1502 ve 25 ton N330; parsiyel sevkiyat ve 60 gün vade isteniyor.", 1_350_000m, 60, "Contacting"),
        new("strec", "baris", "Streç film için LLDPE yıllık alım", "Hande", "Yücel", "Yıldız Streç Ambalaj A.Ş.", "hande.yucel@yildizstrec.demo",
            "0536 555 61 06", "Satın Alma Uzmanı", "Gaziantep", "kimya-plastik-kaucuk", "Advertising", "Arama ağı reklamı – LLDPE tedarikçisi", "Normal", "Poliolefinler (LLDPE)",
            "Üç hat için ayda 300 ton C4 LLDPE; mevcut yıllık sözleşmesi Mart sonunda bitiyor.",
            4_200_000m, 105, "Nurturing", "Sözleşmesi bitmeden iki ay önce yeniden aranacak.", null, null, "google", "cpc", "lldpe-tedarik"),
        new("kompozit", "ozge", "SMC kalıplama için TBPB ve kobalt hızlandırıcı", "Arda", "Şener", "Kompozit Tek Otomotiv Parçaları A.Ş.", "arda.sener@kompozittek.demo",
            "0537 555 61 07", "Proses Mühendisliği Müdürü", "Manisa", "otomotiv", "Referral", "Bursa Otomotiv Plastikleri tavsiyesi", "Urgent", "Organik peroksitler",
            "Mevcut peroksit tedarikçisinde kalite sapması var; ayda 3 ton TBPB için acil ikinci kaynak aranıyor.",
            210_000m, 20, "Qualified", "Numune sevk edildi; laboratuvar sonuçları bekleniyor."),
        new("renkci", "ozge", "Solvent bazlı boya hattı için MEK ve etil asetat", "Gül", "Aktaş", "Renkçi Boya Sanayi Ltd. Şti.", "gul.aktas@renkciboya.demo",
            "0538 555 61 08", "Satın Alma Sorumlusu", "Kayseri", "kimya-plastik-kaucuk", "Email", "info@ adresine gelen e-posta", "Normal", "Solventler",
            "IBC ile aylık 20 ton MEK ve 15 ton etil asetat; ADR'li teslimat şart.", 640_000m, 45, "New"),
        new("gubre", "irem", "Gübre hammaddesi fiyat talebi", "Kadir", "Yılmazer", "Bereket Tarım Girdileri Ltd. Şti.", "kadir.yilmazer@bereketgirdi.demo",
            "0539 555 61 09", "Firma Sahibi", "Konya", "tarim-hayvancilik", "Phone", "Gelen arama", "Low", "Üre ve amonyum sülfat",
            "Sezonluk gübre hammaddesi aranıyor.", null, 30, "Disqualified:NotATarget", "Gübre hammaddeleri ürün portföyümüzde yok."),
        new("spotpp", "baris", "Spot PP fiyat karşılaştırma talebi", "Selim", "Ateş", "Ateş Plastik Enjeksiyon Ltd. Şti.", "selim.ates@atesplastik.demo",
            "0541 555 61 10", "Firma Sahibi", "İstanbul", "kimya-plastik-kaucuk", "Advertising", "Sosyal medya reklamı", "Low", "Poliolefinler (PP)",
            "Tek seferlik 24 ton PP homopolimer; yalnızca en düşük fiyat aranıyor.", 28_000m, 7, "Disqualified:Competitor",
            "Mevcut tedarikçisi fiyat indirdi, onunla devam ediyor.", null, null, "instagram", "paid-social", "spot-pp"),
        new("medikal", "ozge", "Medikal hortum için SEBS", "Dr. Aylin", "Soylu", "Sağlam Medikal Plastik A.Ş.", "aylin.soylu@saglammedikal.demo",
            "0542 555 61 11", "Ar-Ge Müdürü", "İzmir", "ilac-saglik-urunleri", "Event", "Medikal plastikler çalıştayı", "Normal", "Termoplastik elastomerler (SEBS)",
            "PVC'siz serum seti hortumu projesi için medikal sınıf SEBS.", 90_000m, 120, "Disqualified:NoBudget",
            "Proje 2028 yatırım planına ertelendi."),
    ];

    private static readonly (string Key, JsonObject Fields, string Outcome)[] BoyssWebFormLeads =
    [
        ("webkablo", new JsonObject
        {
            ["submissionId"] = "boyss-web-0001", ["subject"] = "PVC kablo için Ca-Zn stabilizatör ve TOTM", ["firstName"] = "Kaan", ["lastName"] = "Tezcan",
            ["companyName"] = "Batı Kablo ve Tel Sanayi A.Ş.", ["email"] = "kaan.tezcan@batikablo.demo", ["phone"] = "0258 555 62 01",
            ["jobTitle"] = "Satın Alma Müdürü", ["country"] = "TR", ["city"] = "Denizli", ["productInterest"] = "PVC ısı stabilizatörleri, plastifiyanlar",
            ["message"] = "105 °C kablo compoundumuz için kablo tipi kalsiyum-çinko stabilizatör ve TOTM arıyoruz. Aylık ihtiyaç yaklaşık 6 ton stabilizatör, 20 ton TOTM.",
            ["referrer"] = "https://www.boysspetrokimya.example/urunler", ["utmSource"] = "google", ["utmMedium"] = "organic",
        }, "Contacting"),
        ("webmaster", new JsonObject
        {
            ["submissionId"] = "boyss-web-0002", ["subject"] = "Beyaz masterbatch için rutil TiO2", ["firstName"] = "Ebru", ["lastName"] = "Şahin",
            ["companyName"] = "Renk Masterbatch Sanayi Ltd. Şti.", ["email"] = "ebru.sahin@renkmasterbatch.demo", ["phone"] = "0212 555 62 02",
            ["jobTitle"] = "Kalite Kontrol Şefi", ["country"] = "TR", ["city"] = "İstanbul", ["productInterest"] = "Pigmentler (TiO2)",
            ["message"] = "Klorür prosesi rutil TiO2 için teknik bilgi formu ve numune rica ediyoruz. Aylık tüketim 25 ton.",
            ["referrer"] = "https://www.boysspetrokimya.example/is-bolumleri/plastik-kaucuk", ["utmSource"] = "linkedin", ["utmMedium"] = "paid-social",
            ["utmCampaign"] = "masterbatch-2026",
        }, "New"),
        ("webspam", new JsonObject
        {
            ["submissionId"] = "boyss-web-0003", ["subject"] = "Web siteniz için SEO paketi", ["firstName"] = "Dijital", ["lastName"] = "Ajans",
            ["email"] = "satis@seo-firsat.demo", ["message"] = "Sitenizi ilk sayfaya taşıyalım. Bu aya özel %50 indirimli SEO paketimizi inceleyin.",
            ["country"] = "TR",
        }, "Disqualified:Spam"),
    ];

    private static readonly OpportunityRow[] BoyssOpportunityRows =
    [
        new("marmara-yillik", "baris", "Marmara Kablo – 2027 yıllık XLPE hammadde anlaşması", MarmaraKablo, "serdar.akin@marmarakablo.demo", "Renewal", "Referral",
            1_180_000m, "USD", "M0", "Negotiation", "Quote", "High", "Confirmed",
            "2027 yılı için ayda 80 ton LLDPE, 1,6 ton dikümil peroksit ve antioksidan; Tuzla depodan haftalık sevkiyat.",
            "Revize fiyat tablosunun satın alma müdürüyle görüşülmesi", 3),
        new("marmara-hffr", "baris", "Marmara Kablo – HFFR compound için ATH ve MDH", MarmaraKablo, "pelin.yazici@marmarakablo.demo", "Upsell", "Referral",
            270_000m, "USD", "M1", "Proposal", "Quote", "Normal", "Unconfirmed",
            "Halojensiz kablo serisi için yıllık 240 ton ATH ve 60 ton MDH; Ar-Ge onayı tamamlandı.",
            "İndirim onayı çıkınca teklifin sunulması", 2),
        new("ege-stab", "ozge", "Ege Profil – kurşunsuz stabilizatör ve TiO2 yıllık alımı", EgeProfil, "hakan.turkmen@egeprofil.demo", "Renewal", "Event",
            616_000m, "USD", "M1", "Proposal", "Quote", "High", "Confirmed",
            "Dört ekstrüzyon hattı için yıllık 96 ton tek paket Ca-Zn stabilizatör ve 108 ton rutil TiO2.",
            "Onaylanan teklifin fabrika müdürüne sunulması", 1),
        new("ege-cpe", "ozge", "Ege Profil – CPE darbe modifiye edici alımı", EgeProfil, "burcu.sezgin@egeprofil.demo", "Upsell", "Event",
            146_000m, "USD", "-7", "Negotiation", "Quote", "Normal", "Confirmed",
            "Yıllık 72 ton CPE 135A ve 12 ton akrilik proses yardımcısı."),
        new("bursa-pp", "baris", "Bursa Otomotiv Plastikleri – PP kopolimer ve katkı çerçeve siparişi", BursaOtomotivPlastik, "engin.bozkurt@bursaotoplastik.demo", "Upsell", "Referral",
            795_000m, "USD", "M1", "Proposal", "Quote", "High", "Unconfirmed",
            "Tampon ve iç trim compoundları için yıllık 600 ton PP kopolimer, antioksidan blend ve HALS.",
            "Teklif hakkında tedarik zinciri müdürüyle görüşme", 4),
        new("bursa-abs", "baris", "Bursa Otomotiv Plastikleri – ABS ikinci kaynak", BursaOtomotivPlastik, "seda.kurt@bursaotoplastik.demo", "Upsell", "Referral",
            410_000m, "USD", "80", "Qualified", "Hold", "Normal", "Unknown",
            "Konsol parçaları için ABS'de ikinci tedarikçi onayı; OEM malzeme onay süreci gerekiyor.",
            EndNote: "OEM malzeme onay testi (PPAP) sonuçları bekleniyor; karar yeni model yılına kaldı."),
        new("anadolu-epdm", "baris", "Anadolu Kauçuk – EPDM ve peroksit kür sistemi", AnadoluKaucuk, "mustafa.karatas@anadolukaucuk.demo", "Upsell", "Referral",
            190_000m, "USD", "-10", "Negotiation", "Quote", "High", "Confirmed",
            "Otomotiv fitili hattı için çeyreklik 48 ton EPDM, karbon siyahı ve peroksit kür sistemi."),
        new("korfez-pigment", "ozge", "Körfez Masterbatch – TiO2 ve karbon siyahı çeyrek alımı", KorfezMasterbatch, "gokhan.ersoy@korfezmasterbatch.demo", "Renewal", "Referral",
            200_000m, "USD", "-4", "Negotiation", "Quote", "Normal", "Confirmed",
            "Beyaz ve siyah masterbatch üretimi için çeyreklik 40 ton TiO2, 48 ton N330 ve PE wax."),
        new("korfez-pewax", "ozge", "Körfez Masterbatch – erukamid ve antiblok katkı denemesi", KorfezMasterbatch, "melis.tan@korfezmasterbatch.demo", "Upsell", "Email",
            58_000m, "USD", "60", "Lead", "Open", "Normal", "Unknown",
            "Film masterbatch serisi için kaydırıcı katkı; numune denemesi yapılacak.", "Numune setinin gönderilmesi", 5),
        new("trakya-solvent", "ozge", "Trakya Boya – solvent ve kurutucu çeyrek alımı", TrakyaBoya, "nurcan.aslan@trakyaboya.demo", "Renewal", "Event",
            4_250_000m, "TRY", "-2", "Proposal", "Quote", "Normal", "Confirmed",
            "Sanayi boyaları hattı için 40 ton MEK, 30 ton etil asetat ve kobalt kurutucu; ADR'li teslimat."),
        new("cukurova-lldpe", "baris", "Çukurova Ambalaj – 2026 ikinci yarı LLDPE anlaşması", CukurovaAmbalaj, "okan.cetin@cukurovaambalaj.demo", "Renewal", "Event",
            1_240_000m, "USD", "-60", "Negotiation", "Won:-60", "High", "Confirmed",
            "Altı ay için ayda 175 ton LLDPE film sınıfı ve erukamid kaydırıcı.", EndNote: "Tonaj indirimi ve Mersin teslim koşuluyla anlaşıldı."),
        new("guney-bayi", "kerem", "Güney Kimya – 2026 bayi çerçeve anlaşması", GuneyKimya, "levent.aydemir@guneykimya.demo", "Renewal", "Referral",
            720_000m, "USD", "-120", "Negotiation", "Won:-120", "Normal", "Confirmed",
            "Akdeniz bölgesi bayiliği: poliolefin, plastifiyan ve katkılarda bayi fiyat listesiyle yıllık alım taahhüdü.",
            EndNote: "Bayi sözleşmesi bir yıl uzatıldı; çeyrek ciro primi koşulları eklendi."),
        new("akdeniz-sbs", "baris", "Akdeniz Taban – SBS yıllık alımı", AkdenizTaban, "ferhat.kilinc@akdeniztaban.demo", "Upsell", "Referral",
            180_000m, "USD", "-30", "Qualified", "Lost:Price", "Low", "None",
            "Ayakkabı tabanı compoundu için yıllık 76 ton SBS.", EndNote: "Müşteri üretimi küçülttü; spot piyasadan daha düşük fiyatla alım yaptı."),
    ];

    /// <summary>Fırsat ürün kalemleri: fırsat, ürün, miktar (kg), birim fiyat (fırsatın para biriminde, kg başına).</summary>
    private static readonly (string Opportunity, string Product, decimal Quantity, decimal UnitPrice)[] BoyssOpportunityLines =
    [
        ("marmara-yillik", Lldpe, 960_000m, 1.12m), ("marmara-yillik", Dcp99, 19_200m, 4.65m), ("marmara-yillik", Ao1010, 2_880m, 4.35m),
        ("ege-stab", CaZnProfil, 96_000m, 3.10m), ("ege-stab", TiO2, 108_000m, 2.95m),
        ("bursa-pp", PpCopo, 600_000m, 1.28m), ("bursa-pp", AoBlend, 1_800m, 4.55m), ("bursa-pp", Hals770, 1_200m, 9.50m),
        ("korfez-pewax", Erukamid, 9_000m, 4.80m), ("korfez-pewax", PeWax, 7_000m, 2.15m),
        ("bursa-abs", Abs, 220_000m, 1.85m),
    ];

    private static readonly ActivityRow[] BoyssActivityRows =
    [
        // Tamamlananlar
        new("baris", "Meeting", "Marmara Kablo 2027 yıllık anlaşma toplantısı", "Done", -8, 10, 90, MarmaraKablo, "serdar.akin@marmarakablo.demo", "marmara-yillik", null,
            "2027 hacimleri ve fiyat formülü konuşuldu. Müşteri LLDPE'de aylık endeks bağlantılı fiyat ve Tuzla'da 100 ton emniyet stoğu istiyor.",
            Location: "Marmara Kablo Gebze fabrikası, toplantı salonu", People: ["kerem", "pelin.yazici@marmarakablo.demo"]),
        new("baris", "Call", "Marmara Kablo – revize fiyat hakkında telefon görüşmesi", "Done", -3, 15, 20, MarmaraKablo, "serdar.akin@marmarakablo.demo", "marmara-yillik", null,
            "Tonaj taahhüdü karşılığı indirim önerildi; müşteri yönetimle görüşüp dönecek.", "Reached"),
        new("ozge", "Visit", "Ege Profil Kemalpaşa ekstrüzyon hattı ziyareti", "Done", -14, 11, 120, EgeProfil, "hakan.turkmen@egeprofil.demo", "ege-stab", null,
            "Dört hatta kurşunsuz reçete denemesi izlendi; jelleşme süresi ve renk kararlılığı uygun. Reçeteye proses yardımcısı eklenmesi önerildi.",
            Location: "Ege Plastik Profil Kemalpaşa fabrikası", People: ["volkan", "burcu.sezgin@egeprofil.demo"]),
        new("ozge", "Email", "Ege Profil – stabilizatör ve TiO2 teknik bilgi formlarının gönderilmesi", "Done", -12, 16, 10, EgeProfil, "burcu.sezgin@egeprofil.demo", "ege-stab", null,
            "Teknik bilgi formları, güvenlik bilgi formları ve analiz sertifikası örnekleri gönderildi.", "Sent"),
        new("baris", "Meeting", "Bursa Otomotiv Plastikleri – PP kopolimer çerçeve sipariş görüşmesi", "Done", -6, 14, 60, BursaOtomotivPlastik, "engin.bozkurt@bursaotoplastik.demo", "bursa-pp", null,
            "Yıllık 600 ton için aylık çekiş planı ve konsinye stok seçeneği görüşüldü. Kalite ekibi lot bazında analiz sertifikası istiyor.",
            Location: "Çevrim içi", People: ["irem", "seda.kurt@bursaotoplastik.demo"]),
        new("baris", "Call", "Anadolu Kauçuk – peroksit kür reçetesi teknik görüşmesi", "Done", -16, 11, 30, AnadoluKaucuk, "ayca.durmaz@anadolukaucuk.demo", "anadolu-epdm", null,
            "Reometre eğrileri paylaşıldı; DCP %40 dozajı 6 phr olarak teyit edildi.", "Reached"),
        new("ozge", "Task", "Körfez Masterbatch TiO2 ve N330 teklifinin hazırlanması", "Done", -9, 17, 0, KorfezMasterbatch, null, "korfez-pigment", null,
            "Çeyrek alım için fiyat ve sevkiyat planı hazırlandı."),
        new("ozge", "Call", "Trakya Boya – solvent sevkiyat takvimi", "Done", -5, 10, 15, TrakyaBoya, "nurcan.aslan@trakyaboya.demo", "trakya-solvent", null,
            "IBC teslimatları için haftalık ADR'li araç planı teyit edildi.", "Reached"),
        new("baris", "Call", "Doğu Kaplama Lastik – ilk görüşme", "Done", -2, 11, 15, null, null, null, "lastik",
            "Fabrika müdürüne ulaşıldı; aylık tüketim ve mevcut tedarikçi bilgisi alındı. Numune ve fiyat listesi gönderilecek.", "Reached"),
        new("ozge", "Call", "Kompozit Tek – TBPB numune geri bildirimi", "Done", -1, 14, 20, null, null, null, "kompozit",
            "Laboratuvar jel süresi sonuçları olumlu; üretim denemesi gelecek hafta.", "Reached"),
        new("irem", "Email", "Batı Kablo – web formu başvurusuna yanıt", "Done", -1, 9, 10, null, null, null, "webkablo",
            "Stabilizatör ve TOTM için teknik bilgi formları gönderildi; satış temsilcisi arayacak.", "Sent"),

        // Planlananlar
        new("baris", "Meeting", "Marmara Kablo – sunulan teklifin değerlendirme toplantısı", "Planned", 3, 10, 60, MarmaraKablo, "serdar.akin@marmarakablo.demo", "marmara-yillik", null,
            "Fiyat formülü ve emniyet stoğu koşulları netleştirilecek.", Priority: "High",
            Location: "Marmara Kablo Gebze fabrikası", People: ["kerem", "nilay"]),
        new("ozge", "Visit", "Ege Profil – onaylı teklifin sunumu ve hat denemesi", "Planned", 1, 13, 120, EgeProfil, "hakan.turkmen@egeprofil.demo", "ege-stab", null,
            "Teklif sunulacak; ikinci hatta tek paket stabilizatörle deneme yapılacak.", Location: "Ege Plastik Profil Kemalpaşa fabrikası", People: ["volkan"]),
        new("ozge", "Task", "Körfez Masterbatch'e erukamid numune setinin gönderilmesi", "Planned", 5, 17, 0, KorfezMasterbatch, "melis.tan@korfezmasterbatch.demo", "korfez-pewax", null,
            "Beş kalemlik numune seti ve teknik bilgi formları kargolanacak."),
        new("baris", "Call", "Yıldız Streç – sözleşme yenileme öncesi arama", "Planned", 50, 10, 20, null, null, null, "strec",
            "Mevcut sözleşmesi bitmeden LLDPE yıllık teklifi için görüşülecek."),
        new("kerem", "Meeting", "Güney Kimya – bayi çeyrek değerlendirme toplantısı", "Planned", 9, 11, 90, GuneyKimya, "levent.aydemir@guneykimya.demo", null, null,
            "Çeyrek ciro primi, stok devir hızı ve 2027 bölge hedefleri görüşülecek.", Location: "Çevrim içi", People: ["baris", "cansu.yildirim@guneykimya.demo"]),

        // Gecikenler, sürenler, engellenenler ve iptaller
        new("baris", "FollowUp", "Bursa Otomotiv Plastikleri – teklif geri dönüşünün takibi", "Overdue", -1, 10, 0, BursaOtomotivPlastik, "engin.bozkurt@bursaotoplastik.demo", "bursa-pp", null,
            "Teklif sunuldu; konsinye stok koşuluna yanıt bekleniyor.", Priority: "High"),
        new("volkan", "Task", "Bursa Otomotiv Plastikleri ABS numunesi için analiz sertifikası temini", "Blocked", 2, 17, 0, BursaOtomotivPlastik, null, "bursa-abs", null,
            "OEM onay dosyası için üretici analiz sertifikası ve RoHS beyanı gerekiyor.", Reason: "Üreticiden belge bekleniyor."),
        new("ozge", "Task", "Poliform Yapı Profilleri için stabilizatör teklifinin hazırlanması", "InProgress", 2, 17, 0, null, null, "poliform-stab", null,
            "Deneme üretimi verilerine göre dozaj ve yıllık tonaj üzerinden fiyat çalışılıyor."),
        new("baris", "Visit", "Akdeniz Taban fabrika ziyareti", "Cancelled", -20, 11, 90, AkdenizTaban, "ferhat.kilinc@akdeniztaban.demo", "akdeniz-sbs", null,
            "Yıllık SBS alımı için planlanan ziyaret.", Location: "Akdeniz Ayakkabı Taban Gaziantep fabrikası", Reason: "Müşteri üretimi küçülttüğünü bildirdi; ziyaret iptal edildi."),
    ];

    /// <summary>
    /// Teklif. <see cref="Flow"/>: Draft, Pending (iç onay bekliyor), Approved, Presented, Accepted, Rejected. Kalem miktarları ürünün temel
    /// birimindedir (kg); fiyat teklifin para birimindeki liste fiyatından gelir. Satır indirimi, kalemin bağlı olduğu indirim listesindeki
    /// aralığın oranıdır (teklif satırı hacim indirimini kendiliğinden uygulamaz; ürün seçici hesaplayıp satıra yazar).
    /// </summary>
    private sealed record BoyssQuoteRow(
        string Owner, string Title, string Company, string Contact, string Opportunity, string Flow, string[] Approvers, QuoteLineRow[] Lines,
        string Description, string Currency = "USD", decimal DocumentDiscountPercent = 0m, int ValidDays = 15, string? FlowNote = null,
        string PaymentTerms = "Fatura tarihinden itibaren 60 gün vadeli; fatura tarihindeki TCMB döviz satış kuru üzerinden TL ödeme.");

    private const string BoyssMarmaraYillikTeklif = "Marmara Kablo – 2027 yıllık XLPE hammadde teklifi";
    private const string BoyssBursaPpTeklif = "Bursa Otomotiv Plastikleri – PP kopolimer ve katkı teklifi";

    private static readonly BoyssQuoteRow[] BoyssQuoteRows =
    [
        new("baris", "Anadolu Kauçuk – EPDM ve peroksit kür sistemi teklifi", AnadoluKaucuk, "mustafa.karatas@anadolukaucuk.demo", "anadolu-epdm", "Accepted", [],
            [new(Epdm, 48_000m, "Kauçuk", 3m), new(KarbonSiyahi, 24_000m, "Dolgu"), new(Dcp40, 2_400m, "Kür sistemi"), new(CinkoOksit, 2_000m, "Kür sistemi")],
            "Çeyreklik 48 ton EPDM, 24 ton N330, peroksit ve aktivatör; Tuzla depodan aylık üç sevkiyat.", DocumentDiscountPercent: 2m,
            FlowNote: "Müşteri teklifi e-postayla onayladı; satın alma siparişi alındı."),
        new("ozge", "Körfez Masterbatch – TiO2 ve karbon siyahı çeyrek teklifi", KorfezMasterbatch, "gokhan.ersoy@korfezmasterbatch.demo", "korfez-pigment", "Accepted", [],
            [new(TiO2, 40_000m, "Pigment"), new(KarbonSiyahi, 48_000m, "Pigment"), new(PeWax, 6_000m, "Katkı")],
            "Çeyreklik 40 ton rutil TiO2, 48 ton N330 ve 6 ton PE wax; Dilovası teslim.",
            FlowNote: "Satın alma siparişi alındı (PO 4500207311)."),
        new("ozge", "Trakya Boya – solvent ve kurutucu çeyrek teklifi", TrakyaBoya, "nurcan.aslan@trakyaboya.demo", "trakya-solvent", "Accepted", [],
            [
                new(Mek, 40_000m, "Solvent"), new(EtilAsetat, 30_000m, "Solvent"), new(KobaltOktoat, 500m, "Kurutucu"),
                new(SevkiyatKompleArac, 4m, "Sevkiyat"), new(SevkiyatAdrFarki, 4m, "Sevkiyat"),
            ],
            "40 ton MEK ve 30 ton etil asetat (IBC), 500 kg kobalt oktoat; dört ADR'li komple araç sevkiyat dahil.", Currency: "TRY",
            FlowNote: "Müşteri TL teklifi kabul etti; sevkiyat takvimi teyit edildi.", PaymentTerms: "Fatura tarihinden itibaren 45 gün vadeli, banka havalesi ile."),
        new("baris", BoyssMarmaraYillikTeklif, MarmaraKablo, "serdar.akin@marmarakablo.demo", "marmara-yillik", "Presented", ["nilay"],
            [new(Lldpe, 960_000m, "Polimer", 4.5m), new(Dcp99, 19_200m, "Çapraz bağlayıcı"), new(Ao1010, 2_880m, "Katkı"), new(Vtmo, 3_800m, "Katkı", Optional: true)],
            "2027 yılı için ayda 80 ton LLDPE, 1,6 ton dikümil peroksit ve antioksidan; silan isteğe bağlı. Tuzla depoda 100 ton emniyet stoğu.",
            ValidDays: 20, FlowNote: "Tonaj taahhüdü ve 60 gün vade uygundur."),
        new("baris", BoyssBursaPpTeklif, BursaOtomotivPlastik, "engin.bozkurt@bursaotoplastik.demo", "bursa-pp", "Presented", ["nilay"],
            [new(PpCopo, 600_000m, "Polimer", 4.5m), new(AoBlend, 1_800m, "Katkı"), new(Hals770, 1_200m, "Katkı")],
            "Yıllık 600 ton PP kopolimer enjeksiyon sınıfı, antioksidan blend ve HALS; aylık çekiş planıyla.", ValidDays: 10,
            FlowNote: "Kur riski müşteride; USD fiyat uygundur."),
        new("ozge", "Ege Profil – stabilizatör ve TiO2 yıllık teklifi", EgeProfil, "hakan.turkmen@egeprofil.demo", "ege-stab", "Approved", ["nilay"],
            [new(CaZnProfil, 96_000m, "Stabilizatör", 6m), new(TiO2, 108_000m, "Pigment"), new(AkrilikProses, 6_000m, "Katkı", Optional: true)],
            "Yıllık 96 ton tek paket Ca-Zn stabilizatör ve 108 ton rutil TiO2; proses yardımcısı isteğe bağlı.",
            FlowNote: "Kârlılık hedefin üzerinde; onaylandı."),
        new("baris", "Marmara Kablo – HFFR compound için ATH ve MDH teklifi", MarmaraKablo, "pelin.yazici@marmarakablo.demo", "marmara-hffr", "Pending", [],
            [new(Ath, 240_000m, "Alev geciktirici", 10m), new(Mdh, 60_000m, "Alev geciktirici", 10m)],
            "Halojensiz kablo serisi için yıllık 240 ton ATH ve 60 ton MDH; yeni ürün grubu için giriş indirimi talep edildi."),
        new("ozge", "Ege Profil – CPE darbe modifiye edici teklifi", EgeProfil, "burcu.sezgin@egeprofil.demo", "ege-cpe", "Rejected", [],
            [new(Cpe, 72_000m, "Katkı"), new(AkrilikProses, 12_000m, "Katkı")],
            "Yıllık 72 ton CPE 135A ve 12 ton akrilik proses yardımcısı.",
            FlowNote: "Müşteri CPE'de fiyatı %6 daha düşük olan rakip teklifi seçti."),
        new("ozge", "Başkent Yapı Kimyasalları – mastik için silan ve katalizör teklifi", BaskentYapiKimya, "tuncay.ozturk@baskentyapikimya.demo", "baskent-silan", "Presented", [],
            [new(Ameo, 18_000m, "Bağlayıcı ajan"), new(Dbtdl, 2_000m, "Katalizör"), new(Vtmo, 3_000m, "Bağlayıcı ajan", Optional: true)],
            "Yeni mastik serisi için ilk yıl 18 ton amino silan ve 2 ton DBTDL; vinil silan isteğe bağlı.", ValidDays: 20),
        new("ozge", "Körfez Masterbatch – erukamid ve PE wax deneme teklifi", KorfezMasterbatch, "melis.tan@korfezmasterbatch.demo", "korfez-pewax", "Draft", [],
            [new(Erukamid, 9_000m, "Katkı"), new(PeWax, 7_000m, "Katkı")],
            "Film masterbatch serisi için numune denemesi sonrası ilk parti: 9 ton erukamid ve 7 ton PE wax."),
        new("baris", "İç Anadolu Hortum – DOTP tanker alımı teklifi", IcAnadoluHortum, "yasin.demirel@icanadoluhortum.demo", "hortum-dotp", "Draft", [],
            [new(Dotp, 48_000m, "Plastifiyan"), new(Esbo, 2_000m, "Yardımcı stabilizatör", Optional: true)],
            "Aylık iki tanker (48 ton) DOTP; ESBO isteğe bağlı. Teslim Kayseri fabrika."),
    ];

    public async Task SeedBoyssDirectoryAsync()
    {
        DemoApi api = await As("kerem");

        // Bayi ve ana tedarikçisi arasındaki ilişki; hizmet tedarikçilerinin birlikte çalışması.
        (string Parent, string Child, string Type, int StartYearsAgo, string Notes)[] relations =
        [
            (TuzlaAntrepo, KuzeyGumruk, "Other", 3, "Antrepo beyannamelerinde birlikte çalışılan çözüm ortakları."),
            (KorfezMasterbatch, CukurovaAmbalaj, "Other", 2, "Körfez Masterbatch, Çukurova Ambalaj'ın masterbatch tedarikçisi; katkı seçiminde birlikte karar veriliyor."),
        ];
        foreach ((string parent, string child, string type, int years, string notes) in relations)
        {
            await CreateAsync(api, "crm.company-relation", new JsonObject
            {
                ["parentCompanyId"] = Company(parent).ToString(), ["childCompanyId"] = Company(child).ToString(), ["type"] = type,
                ["startDate"] = Day(new DateOnly(Today.Year - years, 3, 1)), ["notes"] = notes,
            });
        }

        // Müşterilerin teslim noktaları, her biri sevk adresiyle.
        (string Company, string Name, string Code, string Type, string? Contact, string Line1, string District, string City, string Postal, string Notes)[] locations =
        [
            (MarmaraKablo, "Gebze Fabrika – Hammadde Ambarı", "MRK-GBZ", "Plant", "serdar.akin@marmarakablo.demo", "Gebze OSB 1600. Sok. No: 12", "Gebze", "Kocaeli", "41400",
                "Mal kabul hafta içi 08:00–16:00. Peroksit teslimatları ayrı soğuk odaya alınır; araç ADR belgeli olmalı."),
            (EgeProfil, "Kemalpaşa Fabrika", "EGP-KMP", "Plant", "burcu.sezgin@egeprofil.demo", "Kemalpaşa OSB 12. Cad. No: 7", "Kemalpaşa", "İzmir", "35730",
                "Big bag teslimatlarında forklift fabrikada mevcut; rampa 2 kullanılır."),
            (AnadoluKaucuk, "Konya Fabrika – Hamurhane", "ANK-KNY", "Plant", "ayca.durmaz@anadolukaucuk.demo", "Konya OSB Evrenköy Cad. No: 34", "Selçuklu", "Konya", "42300",
                "Kauçuk balyaları kapalı alana indirilir; her lot için analiz sertifikası teslimatla birlikte istenir."),
            (BursaOtomotivPlastik, "Nilüfer Compound Tesisi", "BOP-NLF", "Plant", "engin.bozkurt@bursaotoplastik.demo", "Nilüfer OSB Sarı Cad. No: 22", "Nilüfer", "Bursa", "16140",
                "Teslimat randevusu bir gün önce alınır; silo dolumu için dökme araç kabul edilir."),
            (KorfezMasterbatch, "Dilovası Üretim Tesisi", "KRF-DLV", "Plant", "gokhan.ersoy@korfezmasterbatch.demo", "Dilovası OSB 3. Kısım Tuna Cad. No: 9", "Dilovası", "Kocaeli", "41455",
                "Karbon siyahı teslimatları ayrı ambar kapısından yapılır."),
            (TrakyaBoya, "Çerkezköy Fabrika – Solvent Tank Sahası", "TRB-CRK", "Warehouse", "nurcan.aslan@trakyaboya.demo", "Çerkezköy OSB Fatih Bulvarı No: 19", "Çerkezköy", "Tekirdağ", "59500",
                "ADR ekipmanı ve sürücü belgesi girişte kontrol edilir; IBC iadesi aynı araçla yapılır."),
            (GuneyKimya, "Tarsus Bayi Deposu", "GNY-TRS", "Warehouse", "cansu.yildirim@guneykimya.demo", "Mersin Tarsus OSB 5. Cad. No: 3", "Akdeniz", "Mersin", "33400",
                "Bayi stok deposu; teslimatlar haftada bir, perşembe günleri."),
        ];
        foreach ((string company, string name, string code, string type, string? contact, string line1, string district, string city, string postal, string notes) in locations)
        {
            Guid locationId = await CreateAsync(api, "crm.location", new JsonObject
            {
                ["companyId"] = Company(company).ToString(), ["name"] = name, ["code"] = code, ["type"] = type,
                ["contactId"] = contact is null ? null : Contact(contact).ToString(), ["notes"] = notes,
            });
            await CreateAsync(api, "crm.address", new JsonObject
            {
                ["companyId"] = Company(company).ToString(), ["locationId"] = locationId.ToString(), ["type"] = "Shipping", ["country"] = "TR",
                ["city"] = city, ["district"] = district, ["postalCode"] = postal, ["line1"] = line1,
            });
        }
    }

    public async Task SeedBoyssLeadsAsync()
    {
        DemoApi admin = await As("kerem");

        Guid formId = await CreateAsync(admin, "crm.lead-form", new JsonObject
        {
            ["name"] = "Kurumsal site – Ürün ve numune talep formu", ["isActive"] = true, ["defaultOwnerId"] = UserId("irem").ToString(),
            ["allowedOrigins"] = BoyssLeadFormOrigin,
        });
        string formKey = (await admin.GetAsync($"/api/records/crm.lead-form/{formId}", ct))!["values"]!["formKey"]!.GetValue<string>();

        (string Name, string Field, string Operator, string? Value, int Points, string Description)[] rules =
        [
            ("Tavsiye ile gelen aday", "source", "equals", "Referral", 20, "Mevcut müşteri tavsiyesi dönüşüm oranını yükseltir."),
            ("Fuar / etkinlik görüşmesi", "source", "equals", "Event", 15, "Standda yüz yüze tanışılan adaylar."),
            ("Web formu başvurusu", "source", "equals", "WebForm", 10, "Kendi isteğiyle numune ya da teklif isteyen aday."),
            ("Karar verici unvan (müdür)", "jobTitle", "contains", "Müdür", 15, "Müdür ve üzeri unvanlar."),
            ("Kurumsal telefon var", "phone", "isSet", null, 5, "Telefonla ulaşılabilir."),
            ("Peroksit ilgisi", "productInterest", "contains", "peroksit", 10, "Uzmanlık gerektiren, yüksek marjlı ürün grubu."),
            ("Mevcut müşteriye bağlı", "companyId", "isSet", null, 10, "Firma kaydı zaten var."),
            ("En az bir temas gerçekleşti", "contacts", "atLeast", "1", 10, "Arama ya da toplantıyla ulaşıldı."),
            ("30 gündür hareketsiz", "inactiveDays", "atLeast", "30", -15, "Uzun süredir temas yok."),
            ("Düşük öncelik", "priority", "equals", "Low", -10, "Temsilcinin düşük önceliklendirdiği adaylar."),
        ];
        foreach ((string name, string field, string op, string? value, int points, string description) in rules)
        {
            await CreateAsync(admin, "crm.lead-score-rule", new JsonObject
            {
                ["name"] = name, ["description"] = description, ["field"] = field, ["operator"] = op, ["value"] = value, ["points"] = points,
            });
        }

        foreach (LeadRow row in BoyssLeadRows)
        {
            DemoApi api = await As(row.Owner);
            Guid id = await CreateAsync(api, "crm.lead", new JsonObject
            {
                ["subject"] = row.Subject, ["firstName"] = row.FirstName, ["lastName"] = row.LastName, ["companyName"] = row.CompanyName,
                ["email"] = row.Email, ["phone"] = row.Phone, ["jobTitle"] = row.JobTitle, ["city"] = row.City, ["country"] = "TR",
                ["industry"] = row.Industry, ["source"] = row.Source, ["sourceDetail"] = row.SourceDetail, ["priority"] = row.Priority,
                ["productInterest"] = row.ProductInterest, ["needDescription"] = row.Need, ["estimatedBudget"] = row.Budget,
                ["currency"] = row.Budget is null ? null : "USD",
                ["targetPurchaseDate"] = Day(Today.AddDays(row.TargetDays)),
                ["website"] = row.CompanyName is null ? null : $"https://{row.Email[(row.Email.IndexOf('@') + 1)..].Replace(".demo", ".example")}",
                ["companyId"] = row.ExistingCompany is null ? null : Company(row.ExistingCompany).ToString(),
                ["contactId"] = row.ExistingContact is null ? null : Contact(row.ExistingContact).ToString(),
                ["utmSource"] = row.UtmSource, ["utmMedium"] = row.UtmMedium, ["utmCampaign"] = row.UtmCampaign,
            });
            leads[row.Key] = id;
            await ApplyLeadOutcomeAsync(api, id, row.Outcome, row.Note);
        }

        // Web formu başvuruları tarayıcıdan gelir gibi (Origin başlığıyla) herkese açık uçtan gönderilir; varsayılan sorumlu müşteri hizmetleridir.
        DemoApi service = await As("irem");
        foreach ((string key, JsonObject fields, string outcome) in BoyssWebFormLeads)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, $"/api/public/lead-forms/{context.Tenant.Slug}/{formKey}")
            {
                Content = JsonContent.Create(fields),
            };
            request.Headers.Add("Origin", BoyssLeadFormOrigin);
            using HttpResponseMessage response = await admin.Http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new DemoSeedException($"Örnek veri: web formu gönderimi reddedildi ({(int)response.StatusCode}): {await response.Content.ReadAsStringAsync(ct)}");
            }

            Guid id = await service.RequireRecordAsync("crm.lead", fields["email"]!.GetValue<string>(), ct);
            leads[key] = id;
            await ApplyLeadOutcomeAsync(service, id, outcome, outcome.EndsWith("Spam", StringComparison.Ordinal) ? "İstenmeyen satış iletisi." : null);
        }
    }

    public async Task SeedBoyssOpportunitiesAsync()
    {
        // Nitelikli üç müşteri adayı fırsata dönüşür: biri yeni firma ve kişi açar, ikisi mevcut firmaya bağlanır.
        await ConvertLeadAsync("poliform", "ozge", "poliform-stab", new JsonObject
        {
            ["createCompany"] = true, ["companyName"] = "Poliform Yapı Profilleri A.Ş.", ["companyKind"] = "Organization",
            ["createContact"] = true, ["contactFirstName"] = "Sinem", ["contactLastName"] = "Karaca",
            ["opportunityTitle"] = "Poliform Yapı Profilleri – kurşunsuz stabilizatöre geçiş", ["amount"] = 330_000m, ["currency"] = "USD",
            ["expectedCloseDate"] = Day(MonthEnd(1)),
        });
        await ConvertLeadAsync("baskent", "ozge", "baskent-silan", new JsonObject
        {
            ["companyId"] = Company(BaskentYapiKimya).ToString(), ["contactId"] = Contact("tuncay.ozturk@baskentyapikimya.demo").ToString(),
            ["opportunityTitle"] = "Başkent Yapı Kimyasalları – mastik için silan ve katalizör", ["amount"] = 160_000m, ["currency"] = "USD",
            ["expectedCloseDate"] = Day(MonthEnd(1)),
        });
        await ConvertLeadAsync("hortum", "baris", "hortum-dotp", new JsonObject
        {
            ["companyId"] = Company(IcAnadoluHortum).ToString(), ["contactId"] = Contact("yasin.demirel@icanadoluhortum.demo").ToString(),
            ["opportunityTitle"] = "İç Anadolu Hortum – DOTP tanker alımı", ["amount"] = 760_000m, ["currency"] = "USD",
            ["expectedCloseDate"] = Day(MonthEnd(0)),
        });
        opportunityCompany["baskent-silan"] = BaskentYapiKimya;
        opportunityCompany["hortum-dotp"] = IcAnadoluHortum;
        await AdvanceAsync(await As("ozge"), opportunities["baskent-silan"], "Qualified");
        await AdvanceAsync(await As("baris"), opportunities["hortum-dotp"], "Proposal");

        await CreateOpportunitiesAsync(BoyssOpportunityRows);

        DemoApi sales = await As("baris");
        foreach ((string opportunity, string product, decimal quantity, decimal unitPrice) in BoyssOpportunityLines)
        {
            await CreateAsync(sales, "crm.opportunity-line", new JsonObject
            {
                ["opportunityId"] = opportunities[opportunity].ToString(), ["productId"] = Product(product).ToString(),
                ["name"] = BoyssProducts.First(p => p.Code == product).Name, ["unitId"] = units["KG"].ToString(),
                ["quantity"] = quantity, ["unitPrice"] = unitPrice,
            });
        }

        // Rakip kartları ve fırsatlardaki rakipler.
        DemoApi admin = await As("kerem");
        (string Key, string Name, string City, string Strengths, string Weaknesses)[] rivals =
        [
            ("polikem", "Polikem Dış Ticaret A.Ş.", "İstanbul", "Geniş poliolefin stoğu; spot piyasada agresif fiyat.", "Katkı ve özel kimyasallarda teknik destek zayıf."),
            ("asya", "Asya Kimya İthalat Ltd. Şti.", "İzmir", "PVC katkılarında düşük fiyatlı Uzak Doğu kaynakları.", "Lot bazında kalite tutarsızlığı; teslim süreleri uzun."),
            ("dogrudan", "Doğrudan üretici ithalatı", "—", "Aracısız alımda birim fiyat avantajı.", "Yüksek asgari sipariş, akreditif ve stok yükü müşteride."),
            ("kimyatrade", "KimyaTrade Hammadde Pazarlama A.Ş.", "Kocaeli", "Geniş solvent ve plastifiyan stoku; hızlı teslim.", "Polimerde sınırlı ürün gamı; teknik destek yok."),
            ("anadolupolimer", "Anadolu Polimer Tedarik Ltd. Şti.", "Konya", "İç Anadolu'da yerel depo; esnek vade.", "Peroksit ve katkıda ürün çeşidi az."),
            ("ortadogu", "Ortadoğu Petrokimya Ticaret Ltd. Şti.", "Mersin", "Körfez kaynaklı polietilende düşük fiyat.", "Teslim süreleri belirsiz; lot tutarsızlığı."),
            ("baltik", "Baltık Kimya İthalat A.Ş.", "İstanbul", "Avrupa menşeli katkı ve stabilizatör; belgeli kalite.", "Yüksek fiyat; minimum 5 ton sipariş."),
            ("egepigment", "Ege Pigment ve Boya Hammaddeleri A.Ş.", "İzmir", "Pigmentte yerel stok ve renk eşleştirme desteği.", "Polimer ve kauçuk portföyü yok."),
            ("marmarakimya", "Marmara Kimya Dağıtım Ltd. Şti.", "İstanbul", "Küçük parti ve bidon satışında esneklik.", "Büyük tonajda kapasite yetersiz."),
            ("trakyaplastik", "Trakya Plastik Hammadde Ltd. Şti.", "Tekirdağ", "Geri dönüşüm kaynaklı ucuz PP ve PE.", "Kalite sertifikası zayıf; otomotiv onayı yok."),
        ];
        Dictionary<string, Guid> catalog = new(StringComparer.Ordinal);
        foreach ((string key, string name, string city, string strengths, string weaknesses) in rivals)
        {
            catalog[key] = await CreateAsync(admin, "crm.competitor", new JsonObject
            {
                ["name"] = name, ["city"] = city == "—" ? null : city, ["country"] = "TR", ["strengths"] = strengths, ["weaknesses"] = weaknesses,
            });
        }

        (string Opportunity, string Rival, decimal? Amount, string Notes)[] involved =
        [
            ("marmara-yillik", "polikem", 1_150_000m, "Satın alma, rakip fiyatı pazarlık kozu olarak kullanıyor."),
            ("marmara-yillik", "dogrudan", null, "Müşteri LLDPE için doğrudan ithalatı da değerlendiriyor."),
            ("ege-cpe", "asya", 137_000m, "CPE'de yaklaşık %6 daha düşük fiyat verdi."),
            ("bursa-pp", "polikem", 780_000m, "Konsinye stok sunmuyor; fiyatı biraz daha düşük."),
            ("akdeniz-sbs", "polikem", null, "Spot SBS partisi teklif etti."),
        ];
        foreach ((string opportunity, string rival, decimal? amount, string notes) in involved)
        {
            (string _, string name, string _, string strengths, string weaknesses) = rivals.First(r => r.Key == rival);
            competitors[$"{opportunity}:{rival}"] = await CreateAsync(admin, "crm.opportunity-competitor", new JsonObject
            {
                ["opportunityId"] = opportunities[opportunity].ToString(), ["competitorId"] = catalog[rival].ToString(), ["name"] = name,
                ["strengths"] = strengths, ["weaknesses"] = weaknesses, ["alternativeAmount"] = amount,
                ["alternativeCurrency"] = amount is null ? null : "USD", ["notes"] = notes,
            });
        }

        await CloseOpportunitiesAsync(BoyssOpportunityRows);
    }

    public Task SeedBoyssActivitiesAsync() => SeedActivitiesAsync(BoyssActivityRows);

    public async Task SeedBoyssQuotesAsync()
    {
        DemoApi admin = await As("kerem");
        JsonObject[] rules =
        [
            new()
            {
                ["name"] = "Yüksek indirim (%8 ve üzeri)", ["description"] = "Toplam indirimi %8'i bulan teklifleri Genel Müdür onaylar.",
                ["priority"] = 10, ["step"] = 1, ["minDiscountPercent"] = 8m, ["approverId"] = UserId("kerem").ToString(),
            },
            new()
            {
                ["name"] = "Yüksek tutar (500.000 USD ve üzeri)", ["description"] = "Genel toplamı 500 bin USD'yi bulan teklifleri Finans onaylar (vade ve kredi limiti).",
                ["priority"] = 20, ["step"] = 2, ["currency"] = "USD", ["minGrossTotal"] = 500_000m, ["approverId"] = UserId("nilay").ToString(),
            },
            new()
            {
                ["name"] = "Yüksek tutar (20.000.000 TL ve üzeri)", ["description"] = "TL tekliflerde aynı eşik.",
                ["priority"] = 30, ["step"] = 2, ["currency"] = "TRY", ["minGrossTotal"] = 20_000_000m, ["approverId"] = UserId("nilay").ToString(),
            },
        ];
        foreach (JsonObject rule in rules)
        {
            await CreateAsync(admin, "crm.quote-approval-rule", rule);
        }

        foreach (BoyssQuoteRow row in BoyssQuoteRows)
        {
            DemoApi api = await As(row.Owner);
            Guid id = await CreateBoyssQuoteAsync(api, row);
            quotes[row.Title] = id;
            await RunBoyssQuoteFlowAsync(api, id, row);
        }

        // Müşteride bekleyen tekliflere bağlı takip aktiviteleri.
        DemoApi sales = await As("baris");
        foreach (BoyssQuoteRow row in BoyssQuoteRows.Where(q => q.Flow == "Presented"))
        {
            Guid activityId = await CreateAsync(sales, "crm.activity", new JsonObject
            {
                ["type"] = "FollowUp", ["subject"] = $"{row.Company} – sunulan teklif hakkında geri dönüş araması", ["dueAt"] = Stamp(At(2, 10)), ["priority"] = "High",
                ["companyId"] = Company(row.Company).ToString(), ["contactId"] = Contact(row.Contact).ToString(),
                ["opportunityId"] = opportunities[row.Opportunity].ToString(),
                ["notes"] = "Müşteri paylaşım bağlantısından teklifi görüntüledi; soruları varsa yanıtlanacak.",
            });
            await CreateAsync(sales, "crm.activity-link", new JsonObject
            {
                ["activityId"] = activityId.ToString(), ["entityKey"] = "crm.quote", ["recordId"] = quotes[row.Title].ToString(),
            });
        }
    }

    private async Task<Guid> CreateBoyssQuoteAsync(DemoApi api, BoyssQuoteRow row)
    {
        bool dollar = row.Currency == "USD";
        Guid quoteId = await CreateAsync(api, "crm.quote", new JsonObject
        {
            ["title"] = row.Title,
            ["description"] = row.Description,
            ["companyId"] = Company(row.Company).ToString(),
            ["contactId"] = Contact(row.Contact).ToString(),
            ["opportunityId"] = opportunities[row.Opportunity].ToString(),
            ["priceListId"] = priceLists[dollar ? UsdListe : TlListe].ToString(),
            ["issueDate"] = Day(Today),
            ["validUntil"] = Stamp(At(row.ValidDays, 23, 59)),
            ["currency"] = row.Currency,
            ["reportingCurrency"] = dollar ? "TRY" : null,
            ["exchangeRate"] = dollar ? UsdRate : null,
            ["exchangeRateDate"] = dollar ? Day(Today) : null,
            ["documentDiscountKind"] = row.DocumentDiscountPercent > 0m ? "Percent" : null,
            ["documentDiscountValue"] = row.DocumentDiscountPercent > 0m ? row.DocumentDiscountPercent : null,
            ["paymentTerms"] = row.PaymentTerms,
            ["deliveryTerms"] = "Teslim Tuzla ya da Çayırova depo çıkışlıdır (FCA); sevkiyat ayrıca teklif edilir. Sipariş teyidinden sonra stoktan 3 iş günü içinde sevk.",
            ["commercialTerms"] = "Fiyatlara KDV dahil değildir. Her lot analiz sertifikası (CoA) ve güvenlik bilgi formu (SDS) ile teslim edilir. Palet depozitosu ayrıca faturalanır.",
            ["internalNotes"] = "Maliyetler son ithalat partisinin varış maliyetiyle hesaplandı.",
        });

        foreach (QuoteLineRow line in row.Lines)
        {
            BoyssProduct product = BoyssProducts.First(p => p.Code == line.Product);
            await CreateAsync(api, "crm.quote-line", new JsonObject
            {
                ["quoteId"] = quoteId.ToString(),
                ["productId"] = Product(line.Product).ToString(),
                ["kind"] = product.Kind,
                ["quantity"] = line.Quantity,
                ["unitId"] = units[product.Unit].ToString(),
                ["groupName"] = line.Group,
                ["discountKind"] = line.DiscountPercent > 0m ? "Percent" : null,
                ["discountValue"] = line.DiscountPercent > 0m ? line.DiscountPercent : null,
                ["role"] = line.Optional ? "Optional" : null,
            });
        }

        return quoteId;
    }

    private async Task RunBoyssQuoteFlowAsync(DemoApi api, Guid id, BoyssQuoteRow row)
    {
        Task<JsonNode?> Act(DemoApi actor, string action, string? reason = null) =>
            ActAsync(actor, "crm.quote", "quotes", id, action, new JsonObject { ["reason"] = reason });

        if (row.Flow == "Draft")
        {
            return;
        }

        // İç onay: gönderen teklifin sahibidir; onaylayanlar kurallardaki adlı kişilerdir.
        if (row.Flow == "Pending" || row.Approvers.Length > 0)
        {
            await Act(api, "submit-for-approval");
            if (row.Flow == "Pending")
            {
                return;
            }

            foreach (string approver in row.Approvers)
            {
                await Act(await As(approver), "approve", approver == row.Approvers[^1] ? row.FlowNote : null);
            }

            if (row.Flow == "Approved")
            {
                return;
            }
        }

        await Act(api, "present");
        Guid opportunityId = opportunities[row.Opportunity];
        switch (row.Flow)
        {
            case "Presented":
                DemoPerson person = Companies.SelectMany(c => c.People).First(p => p.Email == row.Contact);
                JsonNode? link = await ShareAsync(api, id, $"{person.FirstName} {person.LastName}", row.Contact);
                await api.PostAsync($"/api/public/quotes/{context.Tenant.Slug}/view", new JsonObject { ["token"] = link!["token"]!.GetValue<string>() }, ct);
                await api.PostAsync($"/api/crm/opportunities/{opportunityId}/primary-quote", new JsonObject
                {
                    ["version"] = await VersionAsync(api, "crm.opportunity", opportunityId), ["quoteId"] = id.ToString(),
                }, ct);
                break;

            case "Accepted":
                await Act(api, "record-accepted", row.FlowNote);
                JsonNode? quote = await api.GetAsync($"/api/records/crm.quote/{id}", ct);
                await WinAsync(api, row.Opportunity, Today, quote!["values"]!["netTotal"]!.GetValue<decimal>(), "Teklif müşteri tarafından kabul edildi.");
                break;

            case "Rejected":
                await Act(api, "record-rejected", row.FlowNote);
                await ActAsync(await As("kerem"), "crm.opportunity", "opportunities", opportunityId, "lose", new JsonObject
                {
                    ["reason"] = "Competitor", ["note"] = row.FlowNote, ["winningCompetitorId"] = competitors[$"{row.Opportunity}:asya"].ToString(),
                    ["recontactDate"] = Day(Today.AddMonths(6)),
                });
                break;
        }
    }

    public async Task SeedBoyssPlanningAsync()
    {
        DemoApi api = await As("kerem");
        DateOnly month = new(Today.Year, Today.Month, 1);
        DateOnly quarter = new(Today.Year, ((Today.Month - 1) / 3 * 3) + 1, 1);
        DateOnly quarterEnd = quarter.AddMonths(3).AddDays(-1);

        // Firma geneli aylık USD ciro hedefleri: geçen üç ay, bu ay ve gelecek ay.
        decimal[] monthly = [900_000m, 950_000m, 1_000_000m, 1_200_000m, 1_000_000m];
        Guid currentTarget = Guid.Empty;
        for (int i = 0; i < monthly.Length; i++)
        {
            DateOnly start = month.AddMonths(i - 3);
            Guid id = await TargetAsync(api, "WonAmount", null, "USD", start, start.AddMonths(1).AddDays(-1), monthly[i],
                i == 3 ? "Yıllık anlaşma yenilemeleri bu aya denk geliyor." : null);
            currentTarget = i == 3 ? id : currentTarget;
        }

        await TargetAsync(api, "WonAmount", "baris", "USD", quarter, quarterEnd, 1_900_000m, "Polimer ve kauçuk: kilit müşteri yenilemeleri.");
        await TargetAsync(api, "WonAmount", "ozge", "USD", quarter, quarterEnd, 1_100_000m, "Katkılar ve özel kimyasallar: yeni müşteri kazanımı ağırlıklı.");
        await TargetAsync(api, "WonAmount", null, "TRY", quarter, quarterEnd, 12_000_000m, "TL faturalanan solvent ve hizmet satışları.");
        await TargetAsync(api, "WonCount", null, null, quarter, quarterEnd, 9m, "Çeyrekte kazanılan fırsat adedi.");
        await TargetAsync(api, "WonCount", "ozge", null, month, month.AddMonths(1).AddDays(-1), 3m, null);

        // Dönem içi hedef değişimi sürümlenir: bu ayın hedefi gerekçeyle yükseltildi.
        await api.UpdateRecordAsync("crm.sales-target", currentTarget, new JsonObject
        {
            ["value"] = 1_350_000m, ["changeReason"] = "Anadolu Kauçuk ve Körfez Masterbatch siparişleri sonrası ay hedefi yukarı çekildi.",
        }, ct);
    }

    /// <summary>Arka plan işleri (zamanlayıcı seed sırasında kapalıdır): müşteri adayı puanları hesaplanır.</summary>
    public async Task RunBoyssJobsAsync()
    {
        ModuleJobRunner runner = context.Services.GetRequiredService<ModuleJobRunner>();
        await runner.RunTenantAsync("crm.lead-scoring", context.Tenant.Id, ct);
    }
}
