namespace Modulix.Api.Development.Demo;

/// <summary>
/// Boyss Petrokimya demo firmasının ana verisi (<see cref="DemoProfiles.Petrochemical"/>): kimyasal hammadde ve katkı ithalatçısının
/// müşterileri (plastik, kauçuk, kablo, boya, yapı kimyasalları üreticileri), bayisi ve hizmet tedarikçileri. Firma adları, vergi
/// numaraları (sağlama basamağı geçerli), adresler ve kişiler uydurmadır; e-posta ve web adresleri ayrılmış <c>.demo</c>/<c>.example</c>
/// alanlarındadır, telefonlar 555 aralığındadır. Diğer bölümler firmalara bu adlarla ulaşır.
/// </summary>
public static class BoyssDemoData
{
    // Müşteriler ve adaylar.
    public const string MarmaraKablo = "Marmara Kablo Sanayi A.Ş.";
    public const string EgeProfil = "Ege Plastik Profil Sanayi A.Ş.";
    public const string AnadoluKaucuk = "Anadolu Kauçuk ve Conta Sanayi A.Ş.";
    public const string TrakyaBoya = "Trakya Boya ve Kaplama A.Ş.";
    public const string BursaOtomotivPlastik = "Bursa Otomotiv Plastikleri A.Ş.";
    public const string CukurovaAmbalaj = "Çukurova Ambalaj Film Sanayi A.Ş.";
    public const string KorfezMasterbatch = "Körfez Masterbatch ve Compound A.Ş.";
    public const string BaskentYapiKimya = "Başkent Yapı Kimyasalları Ltd. Şti.";
    public const string IcAnadoluHortum = "İç Anadolu Hortum ve Boru Ltd. Şti.";
    public const string AkdenizTaban = "Akdeniz Ayakkabı Taban Sanayi Ltd. Şti.";

    // Bayi.
    public const string GuneyKimya = "Güney Kimya Dağıtım Ltd. Şti.";

    // Hizmet ve mal tedarikçileri.
    public const string TuzlaAntrepo = "Tuzla Antrepo ve Depolama Hizmetleri A.Ş.";
    public const string KuzeyGumruk = "Kuzey Gümrük Müşavirliği Ltd. Şti.";
    public const string DorukAdr = "Doruk ADR Taşımacılık Ltd. Şti.";
    public const string LimanSolvent = "Liman Solvent ve Kimya Tedarik A.Ş.";

    /// <summary>Firmanın ilişki rolü kodları (platformun ilişki rolü kataloğundan).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Roles = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [MarmaraKablo] = ["musteri"],
        [EgeProfil] = ["musteri"],
        [AnadoluKaucuk] = ["musteri"],
        [TrakyaBoya] = ["musteri"],
        [BursaOtomotivPlastik] = ["musteri"],
        [CukurovaAmbalaj] = ["musteri"],
        [KorfezMasterbatch] = ["musteri"],
        [BaskentYapiKimya] = ["musteri"],
        [IcAnadoluHortum] = ["musteri"],
        [AkdenizTaban] = ["musteri"],
        [GuneyKimya] = ["musteri"],
        [TuzlaAntrepo] = ["tedarikci"],
        [KuzeyGumruk] = ["gumruk-musaviri"],
        [DorukAdr] = ["tasiyici"],
        [LimanSolvent] = ["tedarikci"],
    };

    public static string RelationshipNote(string roleCode) => roleCode switch
    {
        "musteri" => "Kimyasal hammadde ve katkı malzemesi alan müşteri.",
        "tasiyici" => "ADR'li ve paletli sevkiyatlarda çalışılan anlaşmalı taşıyıcı.",
        "gumruk-musaviri" => "İthalat ve antrepo beyannamelerini yürüten gümrük müşaviri.",
        "tedarikci" => "Depolama hizmeti ya da yerli hammadde tedarikçisi.",
        _ => "İş ortağı.",
    };

    public static readonly IReadOnlyList<DemoCompany> Companies =
    [
        new(MarmaraKablo, "Kocaeli", "Gebze", "2279040061", "0262 555 41 01", "satinalma@marmarakablo.demo", "https://marmarakablo.example",
            "Gebze OSB 1600. Sok. No: 12, Gebze", "elektrik-elektronik", "Customer", "Referral", "öncelikli, kablo, XLPE", "baris",
            [
                new("Serdar", "Akın", "Satın Alma Müdürü", "serdar.akin@marmarakablo.demo", "0532 555 41 11"),
                new("Pelin", "Yazıcı", "Ar-Ge ve Formülasyon Mühendisi", "pelin.yazici@marmarakablo.demo", "0532 555 41 12"),
            ]),
        new(EgeProfil, "İzmir", "Kemalpaşa", "4430438685", "0232 555 42 02", "info@egeprofil.demo", "https://egeprofil.example",
            "Kemalpaşa OSB 12. Cad. No: 7, Kemalpaşa", "kimya-plastik-kaucuk", "Customer", "Event", "PVC profil, öncelikli", "ozge",
            [
                new("Hakan", "Türkmen", "Fabrika Müdürü", "hakan.turkmen@egeprofil.demo", "0533 555 42 11"),
                new("Burcu", "Sezgin", "Satın Alma Uzmanı", "burcu.sezgin@egeprofil.demo", "0533 555 42 12"),
            ]),
        new(AnadoluKaucuk, "Konya", "Selçuk", "6395721820", "0332 555 43 03", "bilgi@anadolukaucuk.demo", "https://anadolukaucuk.example",
            "Konya OSB Evrenköy Cad. No: 34, Selçuklu", "otomotiv", "Customer", "Referral", "kauçuk, conta", "baris",
            [
                new("Mustafa", "Karataş", "Genel Müdür", "mustafa.karatas@anadolukaucuk.demo", "0535 555 43 11"),
                new("Ayça", "Durmaz", "Hamur Hazırlama ve Laboratuvar Şefi", "ayca.durmaz@anadolukaucuk.demo", "0535 555 43 12"),
            ]),
        new(TrakyaBoya, "Tekirdağ", "Çerkezköy", "6495654546", "0282 555 44 04", "satinalma@trakyaboya.demo", "https://trakyaboya.example",
            "Çerkezköy OSB Fatih Bulvarı No: 19, Çerkezköy", "kimya-plastik-kaucuk", "Customer", "Event", "boya, solvent", "ozge",
            [
                new("Nurcan", "Aslan", "Satın Alma Müdürü", "nurcan.aslan@trakyaboya.demo", "0536 555 44 11"),
            ]),
        new(BursaOtomotivPlastik, "Bursa", "Nilüfer", "7949237491", "0224 555 45 05", "tedarik@bursaotoplastik.demo", "https://bursaotoplastik.example",
            "Nilüfer OSB Sarı Cad. No: 22, Nilüfer", "otomotiv", "Customer", "Referral", "öncelikli, compound, enjeksiyon", "baris",
            [
                new("Engin", "Bozkurt", "Tedarik Zinciri Müdürü", "engin.bozkurt@bursaotoplastik.demo", "0537 555 45 11"),
                new("Seda", "Kurt", "Kalite Güvence Mühendisi", "seda.kurt@bursaotoplastik.demo", "0537 555 45 12"),
            ]),
        new(CukurovaAmbalaj, "Adana", "Seyhan", "2102054735", "0322 555 46 06", "info@cukurovaambalaj.demo", "https://cukurovaambalaj.example",
            "Adana Hacı Sabancı OSB Turgut Özal Bulvarı No: 41, Sarıçam", "kimya-plastik-kaucuk", "Customer", "Event", "film, ambalaj", "baris",
            [
                new("Okan", "Çetin", "Üretim Planlama Müdürü", "okan.cetin@cukurovaambalaj.demo", "0538 555 46 11"),
            ]),
        new(KorfezMasterbatch, "Kocaeli", "Dilovası", "3397499607", "0262 555 47 07", "satinalma@korfezmasterbatch.demo", "https://korfezmasterbatch.example",
            "Dilovası OSB 3. Kısım Tuna Cad. No: 9, Dilovası", "kimya-plastik-kaucuk", "Customer", "Referral", "masterbatch, pigment", "ozge",
            [
                new("Gökhan", "Ersoy", "Satın Alma Müdürü", "gokhan.ersoy@korfezmasterbatch.demo", "0539 555 47 11"),
                new("Melis", "Tan", "Ürün Geliştirme Uzmanı", "melis.tan@korfezmasterbatch.demo", "0539 555 47 12"),
            ]),
        new(BaskentYapiKimya, "Ankara", "Sincan", "7453517513", "0312 555 48 08", "info@baskentyapikimya.demo", "https://baskentyapikimya.example",
            "Başkent OSB 21. Cad. No: 5, Malıköy", "insaat", "Prospect", "Event", "mastik, silan", "ozge",
            [
                new("Tuncay", "Öztürk", "Teknik Müdür", "tuncay.ozturk@baskentyapikimya.demo", "0541 555 48 11"),
            ]),
        new(IcAnadoluHortum, "Kayseri", "Melikgazi", "7673134737", "0352 555 49 09", "satinalma@icanadoluhortum.demo", "https://icanadoluhortum.example",
            "Kayseri OSB 23. Cad. No: 14, Melikgazi", "kimya-plastik-kaucuk", "Prospect", "Referral", "PVC hortum, plastifiyan", "baris",
            [
                new("Yasin", "Demirel", "Firma Sahibi", "yasin.demirel@icanadoluhortum.demo", "0542 555 49 11"),
            ]),
        new(AkdenizTaban, "Gaziantep", "Şehitkamil", "6976006985", "0342 555 50 10", "bilgi@akdeniztaban.demo", "https://akdeniztaban.example",
            "Gaziantep 4. OSB 83412 Nolu Cad. No: 6, Şehitkamil", "tekstil-hazir-giyim", "Inactive", null, null, "baris",
            [
                new("Ferhat", "Kılınç", "Satın Alma Sorumlusu", "ferhat.kilinc@akdeniztaban.demo", "0543 555 50 11"),
            ]),
        new(GuneyKimya, "Mersin", "Akdeniz", "5516318647", "0324 555 51 11", "siparis@guneykimya.demo", "https://guneykimya.example",
            "Mersin Tarsus OSB 5. Cad. No: 3, Akdeniz", "toptan-perakende-ticaret", "Customer", "Referral", "bayi, Akdeniz bölgesi", "kerem",
            [
                new("Levent", "Aydemir", "Genel Müdür", "levent.aydemir@guneykimya.demo", "0544 555 51 11"),
                new("Cansu", "Yıldırım", "Sipariş ve Lojistik Sorumlusu", "cansu.yildirim@guneykimya.demo", "0544 555 51 12"),
            ]),
        new(TuzlaAntrepo, "İstanbul", "Tuzla", "9411407659", "0216 555 52 12", "operasyon@tuzlaantrepo.demo", "https://tuzlaantrepo.example",
            "Tepeören Mah. Eski Ankara Asfaltı Cad. No: 210, Tuzla", "lojistik-tasimacilik", "Customer", null, "depo, antrepo", "volkan",
            [
                new("Erdal", "Koçak", "Antrepo Müdürü", "erdal.kocak@tuzlaantrepo.demo", "0545 555 52 11"),
            ]),
        new(KuzeyGumruk, "İstanbul", "Kadıköy", "7147910755", "0216 555 53 13", "ofis@kuzeygumruk.demo", "https://kuzeygumruk.example",
            "Kozyatağı Mah. Değirmen Sok. No: 18 Kat: 4, Kadıköy", "profesyonel-hizmetler", "Customer", null, "gümrük müşaviri", "volkan",
            [
                new("Sevgi", "Altun", "Gümrük Müşaviri", "sevgi.altun@kuzeygumruk.demo", "0546 555 53 11"),
            ]),
        new(DorukAdr, "Kocaeli", "Çayırova", "6882080698", "0262 555 54 14", "sevkiyat@dorukadr.demo", "https://dorukadr.example",
            "Şekerpınar Mah. Otomotiv Cad. No: 27, Çayırova", "lojistik-tasimacilik", "Customer", null, "taşıyıcı, ADR", "volkan",
            [
                new("Rıza", "Şimşek", "Operasyon Sorumlusu", "riza.simsek@dorukadr.demo", "0547 555 54 11"),
            ]),
        new(LimanSolvent, "Kocaeli", "Körfez", "8844102701", "0262 555 55 15", "satis@limansolvent.demo", "https://limansolvent.example",
            "Körfez Petrokimya Sanayi Bölgesi Liman Yolu No: 8, Körfez", "kimya-plastik-kaucuk", "Customer", null, "tedarikçi, solvent", "nilay",
            [
                new("Deniz", "Acar", "Kurumsal Satış Temsilcisi", "deniz.acar@limansolvent.demo", "0548 555 55 11"),
            ]),
    ];
}
