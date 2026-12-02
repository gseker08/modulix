using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>İK örnek verisi: kurum içi iletişim (duyurular, anketler, blog, fotoğraf albümleri) ve üyelerin etkileşimleri.</summary>
public sealed partial class HrDemoPart
{
    private const string Announcement = "hr.announcement";
    private const string Survey = "hr.survey";
    private const string SurveyQuestion = "hr.survey-question";
    private const string BlogPost = "hr.blog-post";
    private const string PhotoAlbum = "hr.photo-album";

    private static readonly string[] Everyone = ["ayse", "deniz", "can", "elif", "burak", "zeynep"];

    /// <summary>Yorum: yazan üye ve metin; <see cref="Hidden"/> ise İK yorumu gizler (moderasyon örneği).</summary>
    private sealed record DemoComment(string User, string Body, bool Hidden = false);

    // ---- Duyurular ----

    /// <summary>
    /// Duyuru. Hedef boşsa herkese; <see cref="Units"/> departman, <see cref="People"/> kişi hedefidir. <see cref="Readers"/>,
    /// <see cref="Likes"/> ve <see cref="Comments"/> yalnızca yayındaki duyurular içindir.
    /// </summary>
    private sealed record DemoAnnouncement(
        string Author, string Title, string Body, int PublishOffset, bool Published = true, bool Pinned = false, int? ExpiresOffset = null,
        string[]? Units = null, string[]? People = null, string[]? Readers = null, string[]? Likes = null, DemoComment[]? Comments = null);

    private static DemoAnnouncement[] AnnouncementRows(DateOnly today) =>
    [
        new("zeynep", $"{today.Year + 1} yılı resmî tatil ve idari izin takvimi",
            $"{today.Year + 1} yılı resmî tatil günleri izin takvimine işlendi. Dinî bayramların arife günleri yarım gün, bayram günleri tam gün tatildir.\n\n" +
            "Köprü günlerinde yıllık izin kullanmak isteyenlerin taleplerini en geç iki hafta önce açmaları rica olunur. Depo ve filo ekiplerinde vardiya planı ayrıca duyurulacaktır.",
            -10, Pinned: true, Readers: Everyone, Likes: ["can", "elif", "deniz"],
            Comments: [new("can", "Teşekkürler, takvime işledim."), new("elif", "Müşteri Hizmetleri nöbet listesi ne zaman belli olur?"), new("zeynep", "Nöbet listesini ay ortasında paylaşacağız.")]),
        new("ayse", "Yıl sonu buluşması",
            $"Bu yılı birlikte uğurluyoruz. {Long(new DateOnly(today.Year, 12, 30))} günü saat 18.30'da merkez ofis yemekhanesinde bir araya geliyoruz; Gebze ve Tuzla'dan servis kalkacaktır.\n\n" +
            "Katılım durumunuzu ve yemek tercihinizi anket üzerinden bildirmenizi rica ederiz.",
            -6, Readers: ["deniz", "can", "elif", "burak", "zeynep"], Likes: ["deniz", "can", "elif", "burak", "zeynep"],
            Comments: [new("burak", "Depo ekibi tam kadro orada."), new("deniz", "Servis saatleri de paylaşılabilir mi?")]),
        new("burak", "Gebze depoda vardiya düzeni değişiyor",
            $"{Long(NextMonday(today))} tarihinden itibaren Gebze depoda iki vardiya düzenine geçiyoruz: 07.00–15.00 ve 15.00–23.00.\n\n" +
            "Vardiya listeleri mal kabul panosuna asıldı. Servis güzergâhlarında değişiklik yoktur; ikinci vardiya için 23.15 servisi eklenmiştir.",
            -4, Units: [Depot, Operations], Readers: ["burak", "ayse", "zeynep"], Likes: ["ayse"]),
        new("burak", "Kış lastiği ve zincir kontrolü",
            "Zorunlu kış lastiği uygulaması başladı. Bütün çekici ve kamyonlarda lastik değişimi tamamlandı; şoför arkadaşlarımızın sefere çıkmadan önce zincir, takoz ve çekme halatını kontrol etmeleri gerekir.\n\n" +
            "Eksik ekipman için Filo Sorumlusu Murat Kılıç'a başvurabilirsiniz.",
            -18, Units: [FleetUnit, Operations], Readers: ["burak", "ayse"], Likes: ["ayse", "zeynep"],
            Comments: [new("ayse", "Emeği geçenlere teşekkürler; yola çıkan herkese kazasız seferler.")]),
        new("deniz", "Masraf beyanlarında yıl sonu kapanışı",
            $"Bu yıla ait masraf beyanlarının en geç {Long(new DateOnly(today.Year, 12, 20))} tarihine kadar onaya gönderilmesi gerekir. Bu tarihten sonra gelen beyanlar yeni yıl bütçesinden ödenecektir.\n\n" +
            "Fiş ve faturaların okunaklı fotoğraflarını beyana eklemeyi unutmayın; eksik belgeli beyanlar düzeltmeye iade edilir.",
            -3, ExpiresOffset: 25, Readers: ["can", "elif", "burak", "ayse"], Likes: ["burak"],
            Comments: [new("can", "Kasım ziyaretlerinin beyanını gönderdim."), new("elif", "sonunda biri hatırlattı, geçen yıl param üç ay sonra yatmıştı", Hidden: true)]),
        new("zeynep", "Yıl sonu performans değerlendirme görüşmeleri",
            "Yıl sonu değerlendirme görüşmeleriniz için takviminize davet gönderildi. Görüşmeden önce öz değerlendirme formunu doldurmanızı rica ederiz.",
            -2, People: ["can", "elif", "burak", "deniz"], Readers: ["can", "burak"]),
        new("zeynep", "Aramıza yeni katılanlar",
            "Depo ekibimize Onur Tekin, İnsan Kaynakları ekibimize stajyer olarak Ece Tuna katıldı. Kendilerine hoş geldiniz diyor, başarılar diliyoruz.",
            -12, Readers: Everyone, Likes: ["ayse", "burak", "can", "elif"],
            Comments: [new("burak", "Hoş geldin Onur!"), new("ayse", "Aramıza hoş geldiniz.")]),
        new("zeynep", "Temel iş sağlığı ve güvenliği eğitimi",
            "Yıllık İSG yenileme eğitimi merkez ofis toplantı salonunda yapılacaktır. Katılım zorunludur; depo ekibi için ayrı oturum düzenlenecektir.",
            -45, ExpiresOffset: -30),
        new("burak", "Yıl sonu envanter sayımı",
            $"Gebze depoda yıl sonu sayımı {Long(new DateOnly(today.Year, 12, 31))} günü yapılacaktır. Sayım günü mal kabul ve sevkiyat saat 12.00'de durdurulacaktır.",
            5, Units: [Depot, Operations]),
        new("zeynep", "Yeni servis güzergâhları", "Taslak: güzergâhlar servis firmasıyla netleşince yayınlanacak.", 0, Published: false),
    ];

    private static DateOnly NextMonday(DateOnly day) => day.AddDays((((int)DayOfWeek.Monday - (int)day.DayOfWeek + 6) % 7) + 1);

    private static async Task SeedAnnouncementsAsync(Run run)
    {
        foreach (DemoAnnouncement row in AnnouncementRows(run.Today))
        {
            DemoApi author = await run.AsAsync(row.Author);
            JsonObject values = new()
            {
                ["title"] = row.Title,
                ["body"] = row.Body,
                ["isPublished"] = row.Published,
                ["isPinned"] = row.Pinned,
                ["publishOn"] = Iso(run.Day(row.PublishOffset)),
            };
            if (row.ExpiresOffset is { } expires)
            {
                values["expiresOn"] = Iso(run.Day(expires));
            }

            if (row.Units is not null)
            {
                values["audienceBusinessUnitIds"] = new JsonArray([.. row.Units.Select(u => (JsonNode)run.Units[u].ToString())]);
            }

            if (row.People is not null)
            {
                values["audienceUserIds"] = new JsonArray([.. row.People.Select(p => (JsonNode)run.Context.User(p).UserId.ToString())]);
            }

            Guid id = await author.CreateRecordAsync(Announcement, values, run.Ct);
            foreach (string reader in row.Readers ?? [])
            {
                await (await run.AsAsync(reader)).PostAsync($"/api/hr/announcements/{id}/read", new { }, run.Ct);
            }

            await InteractAsync(run, "announcements", "announcement-comments", "hr.announcement-comment", id, row.Likes, row.Comments);
        }
    }

    /// <summary>Beğeniler ve yorumlar üyelerin kendi oturumuyla yazılır; işaretli yorum İK tarafından gizlenir.</summary>
    private static async Task InteractAsync(
        Run run, string route, string commentRoute, string commentEntity, Guid contentId, string[]? likes, DemoComment[]? comments)
    {
        foreach (string user in likes ?? [])
        {
            await (await run.AsAsync(user)).PostAsync($"/api/hr/{route}/{contentId}/like", new { }, run.Ct);
        }

        foreach (DemoComment comment in comments ?? [])
        {
            JsonNode created = (await (await run.AsAsync(comment.User)).PostAsync($"/api/hr/{route}/{contentId}/comments", new { body = comment.Body }, run.Ct))!;
            if (comment.Hidden)
            {
                await ActAsync(await run.AsAsync(HrUser), commentRoute, commentEntity, created["id"]!.GetValue<Guid>(), "hide", null, run.Ct);
            }
        }
    }

    // ---- Anketler ----

    /// <summary>Soru: rating (1-5), choice, multiChoice ya da text; seçenekler satır satır.</summary>
    private sealed record DemoQuestion(string Text, string Type, string[]? Options = null, bool Required = true);

    /// <summary>Yanıt: sorularla aynı sırada; puan için sayı, tek seçim ve metin için string, çoklu seçim için string dizisi, boş için null.</summary>
    private sealed record DemoResponse(string User, object?[] Answers);

    /// <summary><see cref="State"/>: draft, open ya da closed (yanıtlar toplandıktan sonra kapatılır).</summary>
    private sealed record DemoSurvey(
        string Author, string Title, string Description, bool Anonymous, string State, int? ClosesOffset, string[]? Units, DemoQuestion[] Questions,
        DemoResponse[] Responses);

    private static readonly string[] MealOptions = ["Et menü", "Balık menü", "Vejetaryen menü"];
    private static readonly string[] ActivityOptions = ["Canlı müzik", "Çekiliş", "Tombala", "Yılın enleri ödülleri"];
    private static readonly string[] BenefitOptions = ["Yemek kartı", "Özel sağlık sigortası", "Servis", "Eğitim desteği", "Esnek çalışma saatleri"];

    private static readonly DemoSurvey[] SurveyRows =
    [
        new("zeynep", "Çalışan memnuniyeti anketi", "Yılda bir kez yapılan memnuniyet anketi. Yanıtlar kimliksiz toplanır; sonuçlar yalnızca özet olarak paylaşılır.",
            true, "open", 21, null,
        [
            new("Genel olarak işinizden ne kadar memnunsunuz?", "rating"),
            new("Yöneticinizle iletişiminizi nasıl değerlendirirsiniz?", "rating"),
            new("İş yükünüz ne kadar dengeli?", "rating"),
            new("Şirketi bir yakınınıza iş yeri olarak önerir misiniz?", "choice", ["Kesinlikle öneririm", "Öneririm", "Kararsızım", "Önermem"]),
            new("En çok değer verdiğiniz yan haklar hangileri?", "multiChoice", BenefitOptions),
            new("Neyi daha iyi yapabiliriz?", "text", Required: false),
        ],
        [
            new("ayse", [5, 4, 3, "Kesinlikle öneririm", new[] { "Özel sağlık sigortası", "Eğitim desteği" }, null]),
            new("deniz", [4, 4, 2, "Öneririm", new[] { "Özel sağlık sigortası", "Esnek çalışma saatleri" }, "Ay sonu kapanış dönemlerinde iş yükü çok artıyor; geçici destek planlanabilir."]),
            new("can", [4, 5, 4, "Kesinlikle öneririm", new[] { "Yemek kartı", "Eğitim desteği" }, "Saha ziyaretleri için araç havuzu genişletilebilir."]),
            new("elif", [3, 4, 3, "Kararsızım", new[] { "Esnek çalışma saatleri", "Yemek kartı", "Servis" }, "Çağrı yoğunluğunun arttığı saatlerde ekip yetersiz kalıyor."]),
            new("burak", [4, 4, 2, "Öneririm", new[] { "Servis", "Özel sağlık sigortası" }, "Depoda ikinci vardiya için dinlenme alanı iyileştirilmeli."]),
            new("zeynep", [5, 5, 4, "Kesinlikle öneririm", new[] { "Eğitim desteği", "Esnek çalışma saatleri" }, null]),
        ]),
        new("zeynep", "Yıl sonu buluşması: katılım ve tercihler", "Organizasyonu planlayabilmemiz için katılım durumunuzu ve tercihlerinizi bildirin.",
            false, "closed", null, null,
        [
            new("Yıl sonu buluşmasına katılacak mısınız?", "choice", ["Katılacağım", "Katılamayacağım", "Henüz belli değil"]),
            new("Yemek tercihiniz nedir?", "choice", MealOptions, Required: false),
            new("Hangi etkinlikler olsun?", "multiChoice", ActivityOptions, Required: false),
            new("Eklemek istediğiniz bir not var mı?", "text", Required: false),
        ],
        [
            new("ayse", ["Katılacağım", "Balık menü", new[] { "Yılın enleri ödülleri", "Canlı müzik" }, null]),
            new("deniz", ["Katılacağım", "Et menü", new[] { "Çekiliş" }, "Servis dönüş saati 23.00'ü geçmezse sevinirim."]),
            new("can", ["Katılacağım", "Et menü", new[] { "Canlı müzik", "Çekiliş", "Tombala" }, null]),
            new("elif", ["Henüz belli değil", null, null, "Nöbet listesine göre netleşecek."]),
            new("burak", ["Katılacağım", "Et menü", new[] { "Çekiliş", "Yılın enleri ödülleri" }, "Depo ekibinden 12 kişi katılacak."]),
        ]),
        new("burak", "Yeni vardiya düzeni geri bildirimi", "İki vardiya düzenine geçiş öncesinde depo ve operasyon ekiplerinin görüşü.",
            false, "open", 10, [Depot, Operations],
        [
            new("Yeni vardiya saatleri size uygun mu?", "choice", ["Uygun", "Kısmen uygun", "Uygun değil"]),
            new("Servis saatlerinden memnuniyetiniz", "rating"),
            new("Öneriniz", "text", Required: false),
        ],
        [
            new("burak", ["Uygun", 4, "İkinci vardiya çıkışı için Darıca yönüne ek servis gerekebilir."]),
        ]),
        new("zeynep", "Yemek hizmeti değerlendirmesi", "Yemek firması sözleşme yenilemesi öncesi kısa değerlendirme. Sorular gözden geçiriliyor.",
            true, "draft", null, null,
        [
            new("Yemeklerin lezzetini nasıl değerlendirirsiniz?", "rating"),
            new("Porsiyonlar yeterli mi?", "choice", ["Yeterli", "Az", "Fazla"]),
            new("Menüde görmek istediğiniz yemekler", "text", Required: false),
        ], []),
    ];

    private static async Task SeedSurveysAsync(Run run)
    {
        foreach (DemoSurvey row in SurveyRows)
        {
            DemoApi author = await run.AsAsync(row.Author);
            JsonObject values = new() { ["title"] = row.Title, ["description"] = row.Description, ["isAnonymous"] = row.Anonymous };
            if (row.ClosesOffset is { } closes)
            {
                values["closesOn"] = Iso(run.Day(closes));
            }

            if (row.Units is not null)
            {
                values["audienceBusinessUnitIds"] = new JsonArray([.. row.Units.Select(u => (JsonNode)run.Units[u].ToString())]);
            }

            Guid surveyId = await author.CreateRecordAsync(Survey, values, run.Ct);
            List<Guid> questionIds = [];
            foreach (DemoQuestion question in row.Questions)
            {
                questionIds.Add(await author.CreateRecordAsync(SurveyQuestion, new JsonObject
                {
                    ["surveyId"] = surveyId.ToString(),
                    ["text"] = question.Text,
                    ["questionType"] = question.Type,
                    ["options"] = question.Options is null ? null : string.Join('\n', question.Options),
                    ["isRequired"] = question.Required,
                }, run.Ct));
            }

            if (row.State == "draft")
            {
                continue;
            }

            await ActAsync(author, "surveys", Survey, surveyId, "open", null, run.Ct);
            foreach (DemoResponse response in row.Responses)
            {
                JsonArray answers = [];
                for (int i = 0; i < response.Answers.Length; i++)
                {
                    JsonObject answer = new() { ["questionId"] = questionIds[i].ToString() };
                    switch (response.Answers[i])
                    {
                        case int rating:
                            answer["rating"] = rating;
                            break;
                        case string text when row.Questions[i].Type == "text":
                            answer["text"] = text;
                            break;
                        case string choice:
                            answer["choice"] = choice;
                            break;
                        case string[] choices:
                            answer["choices"] = new JsonArray([.. choices.Select(c => (JsonNode)c)]);
                            break;
                        default:
                            continue;
                    }

                    answers.Add(answer);
                }

                await (await run.AsAsync(response.User)).PostAsync($"/api/hr/surveys/{surveyId}/responses", new JsonObject { ["answers"] = answers }, run.Ct);
            }

            if (row.State == "closed")
            {
                await ActAsync(author, "surveys", Survey, surveyId, "close", null, run.Ct);
            }
        }
    }

    // ---- Blog ----

    /// <summary>
    /// Blog yazısı. <see cref="State"/>: published (yöneten doğrudan yayınlar), reviewed (yazar onaya gönderir, İK yayınlar), returned
    /// (İK gerekçeyle geri çevirir), submitted (onay bekliyor), draft.
    /// </summary>
    private sealed record DemoPost(
        string Author, string Title, string Summary, string Body, string State, string? ReviewNote = null, string[]? Likes = null,
        DemoComment[]? Comments = null);

    private static readonly DemoPost[] PostRows =
    [
        new("ayse", "Yılı kapatırken: birlikte neler başardık?", "Genel Müdürümüzden yıl sonu değerlendirmesi.",
            "Değerli çalışma arkadaşlarım,\n\nBu yıl taşıdığımız yük hacmini geçen yıla göre belirgin biçimde artırdık, Gebze depomuzda antrepo alanını devreye aldık ve filomuzu yeni çekicilerle güçlendirdik. " +
            "Bunların hiçbiri sahadaki, depodaki ve ofisteki arkadaşlarımızın emeği olmadan mümkün olmazdı.\n\n" +
            "Önümüzdeki yılın önceliği zamanında teslimat oranını yükseltmek ve müşterilerimize sevkiyatlarını anlık izleme imkânı sunmak olacak. Hepinize teşekkür ediyorum.",
            "published", Likes: ["deniz", "can", "elif", "burak", "zeynep"],
            Comments: [new("burak", "Depo ekibi adına teşekkürler; yeni yıla hazırız."), new("can", "Müşterilerden gelen geri bildirimler de bunu doğruluyor.")]),
        new("zeynep", "Yeni depo yönetim sistemine geçtik", "El terminalleriyle adresli depolama dönemi başladı.",
            "Gebze depomuzda adresli depolama düzenine geçtik. Mal kabul, yerleştirme, toplama ve sevkiyat adımlarının tamamı artık el terminalleriyle yürüyor.\n\n" +
            "Geçiş haftasında fazla mesai yapan depo ekibimize ve eğitimleri veren Operasyon ekibine teşekkür ederiz. Sorularınız için Burak Çelik'e ulaşabilirsiniz.",
            "published", Likes: ["burak", "ayse", "elif"],
            Comments: [new("elif", "Müşterilere stok durumunu artık çok daha hızlı bildirebiliyoruz.")]),
        new("burak", "Kış koşullarında güvenli sürüş için sekiz öneri", "Şoför arkadaşlarımız için kış hazırlığı notları.",
            "1. Sefere çıkmadan önce lastik basıncını ve diş derinliğini kontrol edin.\n2. Zincir, takoz ve çekme halatı araçta hazır olsun.\n3. Takip mesafesini en az iki katına çıkarın.\n" +
            "4. Köprü ve viyadüklerde gizli buzlanmaya dikkat edin.\n5. Yakıt deposunu yarının altına düşürmeyin.\n6. Farlarınızı ve silecekleri her mola yerinde temizleyin.\n" +
            "7. Mola sürelerine ve takograf kurallarına uyun.\n8. Yol kapalıysa beklemekten çekinmeyin; operasyonu arayın, planı birlikte güncelleriz.",
            "reviewed", Likes: ["ayse", "zeynep", "can"], Comments: [new("ayse", "Çok yerinde bir hatırlatma; sefer öncesi kontrol listesine de ekleyelim.")]),
        new("can", "Müşteri ziyaretlerinden notlar", "Sahadan izlenimler ve müşterilerin beklentileri.",
            "Son iki ayda on iki müşterimizi yerinde ziyaret ettik. En sık duyduğumuz beklenti teslimat saatinin önceden bildirilmesi ve hasar tutanaklarının hızlı kapanması oldu.",
            "returned", ReviewNote: "Müşteri adları ve fiyat bilgileri yazıdan çıkarılmalı; ardından yeniden gönderebilirsiniz."),
        new("elif", "Şikâyetten memnuniyete: üç kısa hikâye", "Müşteri Hizmetleri ekibinden örnek vakalar.",
            "Geçen çeyrekte kapattığımız destek taleplerinden üçünü, neyi iyi yaptığımızı ve neyi değiştirdiğimizi anlatmak için derledik.", "submitted"),
        new("deniz", "Masraf beyanı nasıl hazırlanır?", "Adım adım kısa rehber.",
            "Taslak: beyan açma, satır ekleme, fiş fotoğrafı yükleme ve onaya gönderme adımları ekran görüntüleriyle anlatılacak.", "draft"),
    ];

    private static async Task SeedBlogAsync(Run run)
    {
        foreach (DemoPost row in PostRows)
        {
            DemoApi author = await run.AsAsync(row.Author);
            Guid id = await author.CreateRecordAsync(BlogPost, new JsonObject
            {
                ["title"] = row.Title, ["summary"] = row.Summary, ["body"] = row.Body, ["isPublished"] = row.State == "published",
            }, run.Ct);

            if (row.State is "reviewed" or "returned" or "submitted")
            {
                await ActAsync(author, "blog-posts", BlogPost, id, "submit", null, run.Ct);
            }

            if (row.State is "reviewed" or "returned")
            {
                await ActAsync(await run.AsAsync(HrUser), "blog-posts", BlogPost, id, row.State == "reviewed" ? "publish" : "return", row.ReviewNote, run.Ct);
            }

            await InteractAsync(run, "blog-posts", "blog-comments", "hr.blog-comment", id, row.Likes, row.Comments);
        }
    }

    // ---- Fotoğraf albümleri ----

    /// <summary>Albüm; fotoğraflar kodda üretilen küçük PNG dosyalarıdır (ad ve renk).</summary>
    private sealed record DemoAlbum(string Title, string Description, DateOnly EventDate, bool Published, (string File, byte R, byte G, byte B)[] Photos);

    private static DemoAlbum[] AlbumRows(DateOnly today) =>
    [
        new("Yıl sonu buluşması", "Geçen yılın yıl sonu yemeğinden kareler.", new DateOnly(today.Year - 1, 12, 29), true,
            [("yemek-salonu.png", 178, 34, 52), ("odul-toreni.png", 212, 160, 60), ("ekip-fotografi.png", 40, 70, 120)]),
        new("Gebze depo açılışı", "Yeni antrepo alanının açılış töreni.", today.AddDays(-240), true,
            [("acilis-kurdelesi.png", 20, 130, 150), ("raf-sistemi.png", 90, 100, 110), ("forklift-ekibi.png", 230, 140, 30), ("yukleme-rampasi.png", 60, 90, 70)]),
        new("Yaz pikniği", "Aileler ile birlikte Polonezköy pikniği.", today.AddDays(-165), true,
            [("piknik-alani.png", 60, 150, 80), ("halat-cekme.png", 200, 120, 60), ("cocuk-oyunlari.png", 90, 170, 220)]),
        new("Kurumsal futbol turnuvası", "Fotoğraflar seçiliyor; yayınlanmadı.", today.AddDays(-20), false,
            [("takim-fotografi.png", 30, 110, 60)]),
    ];

    private static async Task SeedAlbumsAsync(Run run)
    {
        DemoApi hr = await run.AsAsync(HrUser);
        foreach (DemoAlbum row in AlbumRows(run.Today))
        {
            Guid id = await hr.CreateRecordAsync(PhotoAlbum, new JsonObject
            {
                ["title"] = row.Title, ["description"] = row.Description, ["eventDate"] = Iso(row.EventDate),
            }, run.Ct);
            foreach ((string file, byte r, byte g, byte b) in row.Photos)
            {
                await hr.UploadAsync("/api/files", file, "image/png", DemoFiles.Png(320, 200, r, g, b),
                    new Dictionary<string, string> { ["entityKey"] = PhotoAlbum, ["recordId"] = id.ToString() }, ct: run.Ct);
            }

            if (row.Published)
            {
                await hr.UpdateRecordAsync(PhotoAlbum, id, new JsonObject { ["isPublished"] = true }, run.Ct);
            }
        }
    }
}
