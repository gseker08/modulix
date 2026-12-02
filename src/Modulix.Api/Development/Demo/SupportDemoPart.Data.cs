namespace Modulix.Api.Development.Demo;

// Destek örnek verisinin tabloları: kuyruklar, kategoriler, SLA, yönlendirme ve talepler (her talep bir adım dizisiyle yaşam döngüsünün
// farklı bir aşamasına getirilir). Konular Acme Lojistik müşterilerinden gelebilecek gerçekçi taleplerdir.
public sealed partial class SupportDemoPart
{
    // Kuyruklar
    private const string QueueGeneral = "Genel Destek";
    private const string QueueOperations = "Operasyon ve Teslimat";
    private const string QueueBonded = "Antrepo ve Gümrük";
    private const string QueueBilling = "Faturalama ve Finans";
    private const string QueueClaims = "Hasar ve Şikâyet";

    private static readonly (string Name, string Description, bool IsDefault)[] Queues =
    [
        (QueueGeneral, "Sınıflandırılmamış ve genel müşteri talepleri", true),
        (QueueOperations, "Sevkiyat, teslimat, takip ve randevu talepleri", false),
        (QueueBonded, "Antrepo stok, giriş-çıkış ve gümrük evrakı talepleri", false),
        (QueueBilling, "Fatura itirazı, ekstre ve mutabakat talepleri", false),
        (QueueClaims, "Hasar, kayıp ve hizmet şikâyetleri", false),
    ];

    // Kategoriler (üst kategori, varsayılan kuyruk, kategoriye bağlı zorunlu alanlar)
    private const string CatDelay = "Geciken teslimat";
    private const string CatTracking = "Takip ve durum bilgisi";
    private const string CatAppointment = "Teslimat adresi ve randevu";
    private const string CatDamaged = "Hasarlı koli";
    private const string CatMissing = "Eksik ya da kayıp ürün";
    private const string CatStock = "Antrepo stok sorgusu";
    private const string CatInOut = "Giriş-çıkış işlemleri";
    private const string CatCustoms = "Gümrük beyannamesi ve evrak";
    private const string CatInvoice = "Fatura itirazı";
    private const string CatStatement = "Ekstre ve mutabakat";
    private const string CatGeneral = "Genel bilgi";

    private static readonly (string Name, string? Parent, string? Queue, string? RequiredFields)[] Categories =
    [
        ("Taşıma ve Teslimat", null, QueueOperations, null),
        (CatDelay, "Taşıma ve Teslimat", null, null),
        (CatTracking, "Taşıma ve Teslimat", null, null),
        (CatAppointment, "Taşıma ve Teslimat", null, null),
        ("Hasar ve Kayıp", null, QueueClaims, "description,eventDate"),
        (CatDamaged, "Hasar ve Kayıp", null, "expectedOutcome"),
        (CatMissing, "Hasar ve Kayıp", null, null),
        ("Antrepo ve Depo", null, QueueBonded, null),
        (CatStock, "Antrepo ve Depo", null, null),
        (CatInOut, "Antrepo ve Depo", null, null),
        ("Gümrük ve Evrak", null, QueueBonded, null),
        (CatCustoms, "Gümrük ve Evrak", null, null),
        ("Fatura ve Ödeme", null, QueueBilling, null),
        (CatInvoice, "Fatura ve Ödeme", null, "description"),
        (CatStatement, "Fatura ve Ödeme", null, null),
        (CatGeneral, null, QueueGeneral, null),
    ];

    // SLA politikaları (dakika; hedefler takvimin çalışma süresiyle sayılır)
    private const string CalendarBusiness = "Mesai (hafta içi 08:30-18:00, cumartesi 09:00-13:00)";
    private const string CalendarAlways = "7/24 Operasyon";
    private const string PolicyCritical = "Kritik talepler (7/24)";

    // Öncelik matrisi (etki × aciliyet): yerleşik matristen farkı, düşük etkili ama acil talebin "Yüksek" sayılmasıdır.
    private static readonly (string Impact, string Urgency, string Priority)[] PriorityMatrix =
    [
        ("High", "High", "Critical"), ("High", "Medium", "High"), ("High", "Low", "Normal"),
        ("Medium", "High", "High"), ("Medium", "Medium", "Normal"), ("Medium", "Low", "Low"),
        ("Low", "High", "High"), ("Low", "Medium", "Low"), ("Low", "Low", "Low"),
    ];

    /// <summary>Talep tanımı. <see cref="Person"/> firmanın demo kişilerindeki sırasıdır; <see cref="EventDaysAgo"/> olay tarihidir.</summary>
    private sealed record TicketSpec(
        string Key, string Subject, string Description, string Type, string Channel, string Company, string? Category, string Impact, string Urgency,
        string Creator, Step[] Steps, int Person = 0, int? EventDaysAgo = null, string? ExpectedOutcome = null, string? ParentKey = null);

    /// <summary>Talep üzerinde bir adım: <see cref="Op"/> eylem ya da mesaj türü, <see cref="Actor"/> işi yapan demo üyesi.</summary>
    private sealed record Step(string Op, string Actor, string? Text = null, string? A = null, string? B = null, string? C = null, bool Flag = false);

    private static Step Own(string who) => new("own", who);

    private static Step Triage(string who) => new("triage", who);

    private static Step Start(string who) => new("start", who);

    private static Step Reply(string who, string text) => new("reply", who, text);

    private static Step Customer(string text) => new("customer-message", "elif", text);

    private static Step Confirm(string text) => new("customer-confirmation", "elif", text);

    private static Step Note(string who, string text) => new("note", who, text);

    private static Step WaitCustomer(string who, string reason) => new("wait-customer", who, reason);

    private static Step WaitInternal(string who, string reason) => new("wait-internal", who, reason);

    private static Step Resume(string who) => new("resume", who);

    private static Step Resolve(string who, string code, string note, string? rootCause = null, string? corrective = null) => new("resolve", who, note, code, rootCause, corrective);

    private static Step Close(string who) => new("close", who);

    private static Step Reopen(string who, string reason) => new("reopen", who, reason);

    private static Step Cancel(string who, string reason) => new("cancel", who, reason);

    private static Step Priority(string who, string priority, string reason) => new("set-priority", who, reason, priority);

    private static Step Transfer(string who, string queue, string toUser, string reason) => new("transfer", who, reason, queue, toUser);

    private static Step AddTask(string who, string title, string assignee, bool blocking = false) => new("task", who, title, assignee, Flag: blocking);

    private static Step TaskDone(string who, string title) => new("task-done", who, title);

    /// <summary>Son mesaja dosya ekler (<paramref name="fileName"/> uzantısı .pdf ya da .png).</summary>
    private static Step Attach(string who, string fileName) => new("attach", who, fileName);

    private static Step Corrective(string who, string title, string owner, int dueInDays) => new("corrective", who, title, owner, dueInDays.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static Step CorrectiveDone(string who, string title, string note) => new("corrective-done", who, title, note);

    // Kritik talepler: bölümün başında açılır; SLA hedefleri seed sürerken dolar (bkz. SeedAsync).
    private static readonly TicketSpec CriticalUnanswered = new(
        "kritik-jit", "JIT sevkiyatı yolda kaldı: üretim hattı durma riski",
        "34 ABC 742 plakalı araç Bolu Dağı geçişinde arıza yaptı. Araçtaki 18 palet fren diski yarın 06:00 vardiyasına yetişmezse montaj hattı duracak. Acil aktarma aracı talep ediyoruz.",
        "Support", "Phone", DemoMasterData.MarmaraOtomotiv, CatDelay, "High", "High", "elif",
        [Note("burak", "Bolu şubesinden yedek çekici istendi; sürücüye ulaşılamıyor, tekrar aranacak.")]);

    private static readonly TicketSpec CriticalLate = new(
        "kritik-adr", "ADR'li konteyner antrepo girişinde bekletiliyor",
        "Sınıf 8 aşındırıcı madde yüklü konteyner Dilovası antreposu kapısında 3 saattir bekliyor. Sürücünün ADR belgesi sistemde görünmüyormuş; bekleme ücreti işlemeye başladı.",
        "Support", "Phone", DemoMasterData.BosforKimya, CatInOut, "High", "High", "elif",
        [
            Start("burak"),
            Reply("burak", "Murat Bey, konuyu aldık. Sürücünün ADR belgesi güvenlik birimine iletildi; kapı girişi için vardiya amiriyle görüşüyoruz, 15 dakika içinde bilgi vereceğiz."),
            Note("burak", "Sürücü SRC-5 belgesinin yeni tarihli sureti e-postayla alındı, antrepo güvenliğine iletildi."),
        ]);

    private static readonly TicketSpec[] Tickets =
    [
        new("anka-gecikme", "Soğuk zincir sevkiyatı bir gün gecikti",
            "İzmir dağıtım merkezine giden +4 °C süt ürünleri sevkiyatı planlanan teslim saatinden 22 saat sonra teslim edildi. Raf ömrü kısa ürünlerde zarar oluştu; gecikmenin nedenini ve telafi önerinizi bekliyoruz.",
            "Complaint", "Email", DemoMasterData.AnkaGida, CatDelay, "Medium", "High", "elif",
            [
                Own("elif"), Start("elif"),
                Reply("elif", "Selin Hanım, yaşanan gecikme için özür dileriz. Aracın sıcaklık kayıtlarını ve güzergâh raporunu inceliyoruz; bugün mesai bitimine kadar ayrıntılı bilgi vereceğiz."),
                Note("burak", "Araç Manisa çıkışında frigorifik ünite arızası verdi; yükün başka araca aktarılması 9 saat sürdü. Sıcaklık kaydı +2/+6 °C aralığında, zincir kırılmamış."),
                AddTask("elif", "Sıcaklık kayıt raporunu müşteriye ilet", "burak", blocking: true),
                TaskDone("burak", "Sıcaklık kayıt raporunu müşteriye ilet"),
                Reply("elif", "Gecikme, frigorifik ünitedeki arıza nedeniyle yükün yedek araca aktarılmasından kaynaklandı. Sıcaklık kayıtları ektedir; ürün sıcaklığı sınırlar içinde kalmıştır. Bu sevkiyatın navlun bedelinde %15 indirim uygulanacaktır."),
                Attach("elif", "sicaklik-kayit-raporu.pdf"),
                Corrective("ayse", "Frigorifik araçlarda sefer öncesi ünite kontrol formunu zorunlu kıl", "burak", 14),
                Corrective("ayse", "Ege hattı için yedek frigorifik araç anlaşması yap", "ayse", 30),
                Resolve("elif", "Resolved", "Gecikmenin nedeni ve sıcaklık kayıtları müşteriyle paylaşıldı; navlun bedelinde %15 indirim tanımlandı.",
                    "Frigorifik ünitede sefer sırasında kompresör arızası; sefer öncesi bakım kontrolü yapılmamış.",
                    "Sefer öncesi ünite kontrol formu zorunlu hale getirilecek; Ege hattı için yedek araç anlaşması yapılacak."),
                CorrectiveDone("burak", "Frigorifik araçlarda sefer öncesi ünite kontrol formunu zorunlu kıl", "Kontrol formu filo prosedürüne eklendi, sürücülere duyuruldu."),
                Confirm("Bilgilendirme ve indirim için teşekkürler, konu bizim açımızdan kapanmıştır."),
            ]),
        new("ege-hasar", "İhracat kolilerinde ezilme ve ıslanma hasarı",
            "Hamburg'a gönderilen 240 kolilik hazır giyim partisinin 17 kolisi ezik ve ıslak teslim alındı. Alıcı firma tutanak tuttu; hasarın tespiti ve tazmin sürecinin başlatılmasını talep ediyoruz.",
            "Complaint", "Web", DemoMasterData.EgeTekstil, CatDamaged, "High", "Medium", "elif",
            [
                Own("elif"), Start("elif"),
                Reply("elif", "Derya Hanım, hasar bildiriminizi aldık. Tazmin dosyasını açabilmemiz için alıcının tuttuğu tutanağı ve hasarlı kolilerin fotoğraflarını bu talebe eklemenizi rica ederiz."),
                WaitCustomer("elif", "Hasar tutanağı ve fotoğraflar bekleniyor."),
                Customer("Tutanak ve fotoğraflar ektedir. 17 kolinin 9'u tamamen kullanılamaz durumda."),
                Attach("elif", "hasarli-koliler.png"),
                Attach("elif", "alici-hasar-tutanagi.pdf"),
                AddTask("elif", "Sigorta eksperine hasar dosyasını ilet", "deniz", blocking: true),
                AddTask("elif", "Yükleme anı kamera kayıtlarını incele", "burak"),
                Note("elif", "Sigorta poliçesi nakliyat emtia kapsamında; muafiyet 2.500 TRY. Eksper randevusu bekleniyor."),
                Corrective("ayse", "İhracat yüklemelerinde palet streçleme ve köşe koruyucu kontrolünü ekle", "burak", 21),
            ],
            Person: 0, EventDaysAgo: 4, ExpectedOutcome: "Hasarlı 17 kolinin bedelinin tazmini ve hasar raporu"),
        new("delta-fatura", "Kasım ayı navlun faturasında tutar farkı",
            "ACM2026000418 numaralı faturada Ankara-Mersin seferi için 48.600 TRY yazıyor; teklifte anlaşılan bedel 44.000 TRY + KDV idi. Farkın nedenini öğrenmek ve gerekiyorsa düzeltme faturası istiyoruz.",
            "Support", "Email", DemoMasterData.DeltaYapi, CatInvoice, "Medium", "Medium", "elif",
            [
                Own("deniz"), Start("deniz"),
                WaitInternal("deniz", "Operasyondan bekleme süresi ve ek hizmet kayıtları isteniyor."),
                Note("burak", "Şantiyede 6 saat bekleme yapıldı; sözleşmeye göre ilk 2 saat ücretsiz, kalan 4 saat x 1.150 TRY = 4.600 TRY bekleme ücreti doğdu."),
                Resume("deniz"),
                Reply("deniz", "Kerem Bey, aradaki 4.600 TRY'lik fark şantiyedeki 4 saatlik ücretli beklemeden kaynaklanıyor (sözleşme md. 7.2). Bekleme tutanağını ekte iletiyoruz; fatura doğrudur."),
                Attach("deniz", "bekleme-tutanagi.pdf"),
                Resolve("deniz", "InfoProvided", "Tutar farkının bekleme ücretinden kaynaklandığı tutanakla birlikte açıklandı; düzeltme faturası gerekmedi."),
            ]),
        new("bosfor-stok", "Antrepodaki IBC tank stok adedi sorgusu",
            "Dilovası antreposunda adımıza kayıtlı sodyum hipoklorit IBC tanklarının güncel adedini ve en eski giriş tarihli partiyi öğrenebilir miyiz?",
            "Info", "Phone", DemoMasterData.BosforKimya, CatStock, "Low", "Medium", "elif",
            [
                Own("elif"), Start("elif"),
                Reply("elif", "Murat Bey, güncel stokta 46 adet IBC tank görünüyor. En eski parti 38 gün önce giriş yapmış 12 tanklık partidir. Ayrıntılı stok dökümünü e-postanıza gönderdik."),
                Resolve("elif", "InfoProvided", "Güncel stok adedi ve parti bilgisi müşteriye iletildi."),
                Confirm("Teşekkürler, bilgi yeterli."),
            ]),
        new("sahin-evrak", "Antrepo beyannamesi için eksik evrak listesi",
            "Bosfor Kimya adına açılacak antrepo beyannamesi için sizden bekleyen evrakların listesini rica ederim; tescil için son gün cuma.",
            "Service", "Email", DemoMasterData.SahinGumruk, CatCustoms, "Medium", "Medium", "elif",
            [
                Own("elif"), Start("elif"),
                Reply("elif", "Cemal Bey, antrepo giriş tutanağı ve tartı fişi hazır. Beyanname için sizden konşimento aslı ile menşe şahadetnamesinin taranmış kopyasını bekliyoruz."),
                WaitCustomer("elif", "Konşimento ve menşe şahadetnamesi bekleniyor."),
            ]),
        new("anadolu-takip", "Takip numarası sistemde görünmüyor",
            "Dün teslim ettiğimiz 3 palet tablet sevkiyatı için verilen ACM-TR-884213 takip numarası müşteri portalında 'kayıt bulunamadı' diyor.",
            "Support", "Portal", DemoMasterData.AnadoluElektronik, CatTracking, "Low", "High", "elif", []),
        new("toroslar-randevu", "Narenciye sevkiyatı için teslimat randevusu değişikliği",
            "Perşembe günü İstanbul Hal'e yapılacak teslimatı alıcının talebiyle cuma sabah 05:00'e almak istiyoruz.",
            "Service", "Phone", DemoMasterData.ToroslarTarim, CatAppointment, "Low", "Low", "elif",
            [Triage("elif")]),
        new("marmara-eksik", "Teslim tutanağında eksik palet",
            "Gebze fabrikasına teslim edilen 26 paletlik sevkiyatta tutanağa 25 palet yazıldı; 1 palet (conta seti, 480 adet) eksik. Paletin akıbetini öğrenmek istiyoruz.",
            "Complaint", "User", DemoMasterData.MarmaraOtomotiv, CatMissing, "High", "Medium", "elif",
            [
                Own("elif"), Start("elif"),
                Reply("elif", "Tolga Bey, eksik paletle ilgili depo sayımı başlatıldı. Yükleme ve aktarma kayıtlarını kontrol edip size dönüş yapacağız."),
                Note("burak", "Palet Bursa aktarma deposunda yanlış rampaya alınmış; bulundu, yarınki sefere eklendi."),
                Resolve("elif", "Resolved", "Eksik palet aktarma deposunda bulundu ve bir sonraki seferle teslim edilmek üzere yüklendi.",
                    "Aktarma deposunda palet yanlış rampaya yönlendirilmiş; el terminali okutması atlanmış.",
                    "Aktarma depolarında rampa değişiminde el terminali okutması zorunlu tutulacak."),
                Customer("Palet bugün de gelmedi. Üretim planımız aksıyor, lütfen kesin teslim saati verin."),
                Note("elif", "Müşteri itiraz etti, talep yeniden açıldı. Sefer planı Burak ile teyit edilecek."),
            ],
            Person: 0, EventDaysAgo: 3),
        new("kuzey-ekstre", "2025 yılı cari hesap ekstresi talebi",
            "Mali müşavirimiz için 2025 yılına ait cari hesap ekstremizi ve mutabakat mektubunu rica ederiz.",
            "Info", "Email", DemoMasterData.KuzeyMobilya, CatStatement, "Low", "Low", "elif",
            [
                Own("deniz"), Start("deniz"),
                Reply("deniz", "Nihan Hanım, 2025 yılı cari hesap ekstreniz ve mutabakat mektubu ektedir. Bakiye 0,00 TRY olarak görünmektedir."),
                Attach("deniz", "cari-hesap-ekstresi-2025.pdf"),
                Resolve("deniz", "InfoProvided", "Ekstre ve mutabakat mektubu gönderildi."),
                Close("deniz"),
            ]),
        new("yildiz-odeme", "Alt yüklenici hakediş ödeme tarihi",
            "Kasım ayı Adana-Gaziantep seferlerine ait hakedişimizin hangi tarihte ödeneceğini öğrenmek istiyoruz.",
            "Info", "Phone", DemoMasterData.YildizNakliyat, CatStatement, "Low", "Medium", "elif",
            [
                Own("deniz"),
                Cancel("ayse", "Aynı konu muhasebe üzerinden telefonla yanıtlandı; talep mükerrer açılmış."),
            ]),
        new("anka-rapor", "Haftalık antrepo stok raporunun otomatik gönderimi",
            "Tuzla deposundaki stoklarımız için her pazartesi sabahı parti ve son kullanma tarihi kırılımlı stok raporu almak istiyoruz.",
            "Service", "Email", DemoMasterData.AnkaGida, CatStock, "Low", "Medium", "elif",
            [Own("elif")], Person: 1),
        new("ege-ordino", "Konteyner limanda bekliyor: ordino gecikmesi",
            "MSKU 728451-3 numaralı konteynerimiz Alsancak Limanı'nda 4 gündür bekliyor. Ordino alınamadığı için demuraj işlemeye başlayacak; durumu acil öğrenmek istiyoruz.",
            "Support", "Phone", DemoMasterData.EgeTekstil, CatCustoms, "Medium", "High", "elif",
            [
                Own("elif"), Start("elif"),
                Note("elif", "Acente navlun ödemesinin dekontunu bekliyor; konu antrepo/gümrük ekibinin takibinde olmalı."),
                Transfer("elif", QueueBonded, "burak", "Ordino ve liman işlemleri antrepo/gümrük ekibinin sorumluluğunda."),
                Reply("burak", "Emre Bey, navlun dekontu acenteye iletildi. Ordinonun bugün 16:00'ya kadar kesilmesini bekliyoruz; konteyner yarın sabah çekilecek."),
            ],
            Person: 1),
        new("petro-ekstre", "Yakıt kartı ekstresi ile fatura uyuşmuyor",
            "Ekim ayı kurumsal yakıt kartı ekstremizde 412.380 TRY görünürken tarafınıza kestiğimiz fatura mutabakatında 398.900 TRY onaylanmış. Aradaki 13.480 TRY'lik farkın kontrolünü rica ederiz.",
            "Support", "Email", DemoMasterData.PetroYakit, CatStatement, "Medium", "Medium", "elif",
            [
                Own("deniz"), Start("deniz"),
                Reply("deniz", "Aylin Hanım, farkın 3 araçta ay sonunda yapılan alımların bir sonraki döneme kaydedilmesinden kaynaklandığını düşünüyoruz. İlgili plakaların alım dökümünü paylaşabilir misiniz?"),
                WaitCustomer("deniz", "Plaka bazlı alım dökümü bekleniyor."),
                Customer("Plaka bazlı döküm ektedir; 31 Ekim tarihli üç alım sizde Kasım'a kaydedilmiş görünüyor."),
                Attach("deniz", "plaka-bazli-alim-dokumu.pdf"),
                Resolve("deniz", "Resolved", "Dönem kayması tespit edildi; 13.480 TRY Ekim mutabakatına eklendi ve düzeltilmiş mutabakat mektubu gönderildi."),
            ]),
        new("guven-belge", "Hasar dosyası için taşıma belgeleri talebi",
            "ACM-HSR-2026-031 numaralı hasar dosyası için CMR, teslim tutanağı ve sürücü ifadesinin birer kopyasına ihtiyacımız var.",
            "Service", "Email", DemoMasterData.GuvenSigorta, CatGeneral, "Medium", "Low", "elif",
            [
                Own("elif"), Start("elif"),
                Reply("elif", "Pınar Hanım, talep ettiğiniz CMR, teslim tutanağı ve sürücü ifadesi ektedir."),
                Attach("elif", "cmr-ve-teslim-tutanagi.pdf"),
                Resolve("elif", "Resolved", "İstenen taşıma belgeleri sigorta şirketine iletildi."),
                Close("elif"),
            ]),
        new("delta-santiye", "Şantiye teslimatında araç giriş izni sorunu",
            "Etimesgut şantiyesine gelen tır, giriş izni listesinde plakası olmadığı için kapıdan çevrildi. Beton pompası bekliyor; aracın bugün içeri alınması gerekiyor.",
            "Support", "Phone", DemoMasterData.DeltaYapi, CatAppointment, "Medium", "Medium", "elif",
            [
                Own("elif"), Start("elif"),
                Priority("ayse", "High", "Şantiyede ekip ve beton pompası bekliyor; gecikme cezası riski var."),
                Note("elif", "Plaka 06 DLT 318 şantiye güvenliğine e-postayla bildirildi, onay bekleniyor."),
                Reply("elif", "Kerem Bey, aracın plakasını şantiye güvenlik birimine ilettik. Giriş listesine eklenmesi için sizin de onay vermeniz gerekiyor."),
                WaitCustomer("elif", "Müşterinin şantiye giriş onayı bekleniyor."),
            ]),
        new("anadolu-sayim", "Depo sayım farkı: 12 koli eksik görünüyor",
            "Ay sonu stok mutabakatında Dudullu depomuzda 12 koli kulaklık (SKU AE-KLK-220) eksik çıktı. Sayım kayıtlarının kontrolünü talep ediyoruz.",
            "Complaint", "Web", DemoMasterData.AnadoluElektronik, CatInOut, "Medium", "High", "elif",
            [
                Own("elif"), Start("elif"),
                Reply("elif", "Buse Hanım, bildiriminiz için teşekkürler. İlgili SKU için tam sayım planlandı; sonuçları en geç iki iş günü içinde paylaşacağız."),
                AddTask("elif", "AE-KLK-220 için tam sayım yap", "burak"),
                WaitInternal("elif", "Depo tam sayım sonucu bekleniyor."),
            ]),
        new("marmara-otif", "Aylık teslimat performans raporu (OTIF) talebi",
            "Kasım ayına ait zamanında ve eksiksiz teslimat (OTIF) oranlarımızı sefer bazında içeren raporu paylaşır mısınız?",
            "Info", "Portal", DemoMasterData.MarmaraOtomotiv, CatTracking, "Low", "Low", "elif",
            [
                Own("elif"), Start("elif"),
                Reply("elif", "Gizem Hanım, Kasım ayı OTIF raporunuz ektedir: 142 seferde zamanında teslim oranı %96,5, eksiksiz teslim oranı %99,3."),
                Attach("elif", "otif-raporu-kasim.pdf"),
                Resolve("elif", "InfoProvided", "Kasım ayı OTIF raporu gönderildi."),
            ],
            Person: 1),
        new("toroslar-fiyat", "Soğuk hava deposu kiralama fiyat bilgisi",
            "Mersin'de hasat döneminde 3 ay süreyle 400 paletlik soğuk hava deposu ihtiyacımız olacak; fiyat teklifi alabilir miyiz?",
            "Info", "Web", DemoMasterData.ToroslarTarim, CatGeneral, "Low", "Low", "elif",
            [
                Own("elif"),
                Reply("elif", "Hasan Bey, talebiniz satış ekibimize iletildi. Satış temsilcimiz Can Bey bugün içinde sizi arayarak teklif hazırlayacak."),
                Resolve("elif", "OutOfScope", "Fiyat teklifi talebi destek kapsamı dışında; satış ekibine (Can) yönlendirildi."),
                Close("elif"),
            ]),
        new("bosfor-cikis", "Antrepo çıkış evrakı gecikti",
            "Dün çıkışı yapılan 8 IBC tank için antrepo çıkış tutanağı ve irsaliye hâlâ tarafımıza ulaşmadı.",
            "Support", "Phone", DemoMasterData.BosforKimya, CatInOut, "Medium", "Medium", "elif",
            [
                Own("elif"), Start("elif"),
                Reply("elif", "Murat Bey, çıkış tutanağı imza aşamasında; bugün 15:00'e kadar taranmış kopyasını ileteceğiz."),
            ]),
        new("bosfor-cikis-2", "Antrepo çıkış evrakı hâlâ gelmedi",
            "Dünkü çıkışa ait antrepo çıkış tutanağını sabahtan beri bekliyoruz, muhasebemiz irsaliyeyi kesemiyor.",
            "Support", "Email", DemoMasterData.BosforKimya, CatInOut, "Medium", "Medium", "elif", []),
        new("ege-eksper", "Hasarlı koliler için sigorta eksper randevusu",
            "Hamburg sevkiyatındaki hasarlı koliler için sigorta eksperinin incelemesi alıcı deposunda yapılacak; randevunun ayarlanmasını rica ediyoruz.",
            "Service", "User", DemoMasterData.EgeTekstil, CatGeneral, "Medium", "Medium", "elif",
            [
                Own("deniz"), Start("deniz"),
                Note("deniz", "Güven Sigorta eksperi için alıcı deposundan iki tarih önerisi istendi."),
            ],
            ParentKey: "ege-hasar"),
    ];

    /// <summary>Gelen kanal (e-posta adaptörü) mesajları: yeni talep açar ya da konu etiketindeki talebe eklenir.</summary>
    private static readonly (string MessageId, string From, string Name, string Subject, string Body, string? ReplyToKey)[] InboundEmails =
    [
        ("<20261201.0915.a1@ornekmagaza.demo>", "lojistik@ornekmagaza.demo", "Örnek Mağazacılık Lojistik",
            "Teslimat adresi değişikliği", "Merhaba, yarın Bursa mağazamıza yapılacak 6 paletlik teslimatın adresini Nilüfer depomuz olarak değiştirmek istiyoruz. Yeni adres: Üçevler Mah. Depo Sok. No: 4, Nilüfer.", null),
        ("<20261201.1102.b7@ankagida.demo>", "okan.tuncer@ankagida.demo", "Okan Tuncer",
            "Paletlerin sıcaklık kayıtları", "Merhaba, geçen hafta Tuzla deponuza teslim ettiğimiz 22 palet dondurulmuş ürünün depo sıcaklık kayıtlarını (-18 °C) denetim için talep ediyoruz.", null),
        ("<20261201.1340.c3@sahingumruk.demo>", "cemal.sahin@sahingumruk.demo", "Cemal Şahin",
            "Antrepo beyannamesi için eksik evrak listesi", "Konşimento aslı kuryeyle yola çıktı, menşe şahadetnamesi ektedir. Tescil için başka eksik var mı?", "sahin-evrak"),
    ];

    /// <summary>Yanıtlanan memnuniyet anketleri (talep, puan, yorum); diğer çözülmüş taleplerin anketi yanıtsız kalır.</summary>
    private static readonly (string TicketKey, int Rating, string? Comment)[] SurveyAnswers =
    [
        ("anka-gecikme", 4, "Gecikme can sıkıcıydı ama süreç şeffaf yönetildi."),
        ("delta-fatura", 5, "Hızlı ve belgeli yanıt için teşekkürler."),
        ("bosfor-stok", 5, null),
        ("petro-ekstre", 2, "Fark doğruydu ama çözüm çok uzun sürdü, iki kez döküm göndermek zorunda kaldık."),
        ("guven-belge", 5, "Belgeler eksiksiz geldi."),
        ("kuzey-ekstre", 3, null),
    ];
}
