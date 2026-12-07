using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Çalışma alanı (core) örnek verisi: kayıt notları, kişisel liste görünümleri, rapor merkezi ve panolar, onay süreçleri, içe aktarma,
/// iletişim engelleri, alan kuralı uyarlaması ve tarihe bağlı otomasyon kuralı. Bütün modül bölümlerinden sonra çalışır ve onların
/// oluşturduğu kayıtlara (firma, fırsat, sevkiyat) bağlanır; yalnızca Lojistik açık olan firmada da çalışır.
/// </summary>
public sealed partial class WorkspaceDemoPart : IDemoSeedPart
{
    /// <summary>Bölümün "zaten dolu" işareti: bu adla bir onay süreci varsa bölüm çalışmıştır.</summary>
    private const string ExpenseApproval = "Masraf onayı";

    public string Name => "Çalışma alanı (notlar, görünümler, raporlar, onaylar, içe aktarma)";

    public string? ModuleKey => null;

    public int Order => 90;

    public async Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        await HasApprovalsAsync(context, cancellationToken) && !await LacksReportsAsync(context, cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        if (await HasApprovalsAsync(context, cancellationToken))
        {
            // Bölüm daha önce yazılmış ama o sırada raporlanabilir modül açık değilmiş; yalnızca raporlar, zamanlamalar ve panolar eklenir.
            await SeedReportsAsync(context, cancellationToken);
            return;
        }

        await SeedNotesAsync(context, cancellationToken);
        await SeedGridViewsAsync(context, cancellationToken);
        await SeedReportsAsync(context, cancellationToken);
        await SeedImportsAsync(context, cancellationToken);
        await SeedSuppressionsAsync(context, cancellationToken);
        await SeedFieldRulesAsync(context, cancellationToken);
        await SeedAutomationAsync(context, cancellationToken);

        // En sonda: bölümün "dolu" işareti onay sürecidir; yarıda kesilen çalıştırma yeniden denenebilsin.
        await SeedApprovalsAsync(context, cancellationToken);
        await MarkSomeNotificationsReadAsync(context, cancellationToken);
    }

    private static async Task<bool> HasApprovalsAsync(DemoSeedContext context, CancellationToken ct) =>
        (await context.Api.GetAsync("/api/approvals/definitions", ct))!.AsArray().Any(d => d!["name"]!.GetValue<string>() == ExpenseApproval);

    /// <summary>Kayıtlı rapor yok ama artık hazır raporu olan bir veri kümesi kullanılabilir mi?</summary>
    private static async Task<bool> LacksReportsAsync(DemoSeedContext context, CancellationToken ct)
    {
        JsonNode catalog = (await context.Api.GetAsync("/api/reports/catalog", ct))!;
        bool available = catalog["datasets"]!.AsArray().Any(d => d!["available"]!.GetValue<bool>() && d["readyReports"]!.AsArray().Count > 0);
        return available && (await context.Api.GetAsync("/api/reports?pageSize=1", ct))!["totalCount"]!.GetValue<int>() == 0;
    }

    // ---- Ortak yardımcılar

    /// <summary>Demo üyesinin oturumu; üye bu firmada yoksa yöneticinin oturumu.</summary>
    private static Task<DemoApi> ApiOfAsync(DemoSeedContext context, string userKey) => context.AsAsync(context.UserOrAdmin(userKey).Key);

    /// <summary>Firmanın sıradaki üyesi (kayıtlar farklı kişilere dağılsın diye).</summary>
    private static DemoUser Member(DemoSeedContext context, int index) => context.Users[index % context.Users.Count];

    /// <summary>Kayıt türünün ilk kayıtları (kimlik + değerler); tür bu firmada yoksa boş liste.</summary>
    private static async Task<List<JsonNode>> FirstRecordsAsync(DemoApi api, string entityKey, int count, CancellationToken ct)
    {
        JsonNode? page = await api.GetAsync($"/api/records/{entityKey}?pageSize={count}", ct);
        return [.. page!["items"]!.AsArray().Select(i => i!)];
    }

    // ---- Kayıt notları

    private sealed record DemoNote(string Company, string UserKey, string Body);

    private static readonly DemoNote[] AcmeNotes =
    [
        new(DemoMasterData.AnkaGida, "can", "Selin Hanım ile görüşüldü: soğuk zincir sevkiyatlarında haftalık sabit sefer istiyorlar. Salı ve cuma çıkışlı teklif hazırlanacak."),
        new(DemoMasterData.AnkaGida, "burak", "Tuzla deposunda rampa randevusu 08:00-10:00 arası veriliyor; frigorifik araçlar için ön soğutma şartı var (+4 °C)."),
        new(DemoMasterData.AnkaGida, "deniz", "Ödeme vadesi 45 gün olarak teyit edildi. Kasım faturası zamanında tahsil edildi."),
        new(DemoMasterData.DeltaYapi, "can", "Ostim şantiyesi için açık kasa araç ihtiyacı bahara ertelendi. Mart başında yeniden aranacak."),
        new(DemoMasterData.EgeTekstil, "can", "İhracat yüklerinde gümrük işlemleri için Şahin Gümrük ile çalışmayı kabul ettiler. İlk parti Hamburg, 2 TIR."),
        new(DemoMasterData.EgeTekstil, "elif", "Geçen haftaki hasar bildirimi kapatıldı; sigorta ekspertiz raporu müşteriye iletildi."),
        new(DemoMasterData.MarmaraOtomotiv, "ayse", "JIT teslimatlarda gecikme cezası maddesi yıllık sözleşmeye eklendi. Operasyon ekibi bilgilendirildi."),
        new(DemoMasterData.MarmaraOtomotiv, "burak", "Nilüfer fabrikasına girişte araç plakası bir gün önceden bildirilmeli; güvenlik listesi her gün 16:00'da kapanıyor."),
        new(DemoMasterData.BosforKimya, "burak", "ADR'li ürünler için SRC-5 belgeli sürücü şart. Antrepoda tehlikeli madde bölümü kapasitesi 120 palet."),
        new(DemoMasterData.BosforKimya, "deniz", "Antrepo ardiye bedeli aylık faturalanacak; kur farkı faturası ay sonunda kesilecek."),
        new(DemoMasterData.AnadoluElektronik, "can", "E-ticaret dağıtımı için pilot bölge İstanbul Anadolu yakası. Günlük 300 paket hedefiyle fiyat çalışması istendi."),
        new(DemoMasterData.ToroslarTarim, "can", "Narenciye sezonu aralıkta başlıyor; Mersin-İstanbul hattında haftada 4 frigorifik araç talep edebilirler."),
        new(DemoMasterData.SahinGumruk, "ayse", "Cemal Bey ile yıllık iş ortaklığı değerlendirmesi yapıldı. Beyanname süreleri ortalama 1,5 güne indi."),
        new(DemoMasterData.YildizNakliyat, "burak", "Adana çıkışlı seferlerde alt yüklenici olarak 6 araç sağlayabiliyorlar. K1 yetki belgesi güncel."),
        new(DemoMasterData.PetroYakit, "deniz", "Akaryakıt iskonto oranı %4,5 olarak yenilendi. Taşıt tanıma sistemi mutabakatı her ayın 5'inde."),
        new(DemoMasterData.GuvenSigorta, "deniz", "Filo kasko poliçeleri ocak sonunda yenilenecek; taşıyıcı sorumluluk sigortası teminatı 250.000 EUR'ya çıkarıldı."),
    ];

    /// <summary>Kapanmış sevkiyat ve sefer kilitlidir; not yalnızca bu durumlardaki kayda eklenir.</summary>
    private static readonly string?[] OpenStatuses = ["pending", "planned", "loading", "inTransit", "planning", "ready", "inProgress"];

    private static async Task SeedNotesAsync(DemoSeedContext context, CancellationToken ct)
    {
        // Firma notları CRM firma kaydına yazılır; CRM kapalı firmada ortak firma kaydı salt okunurdur (not eklenemez), notlar iş kayıtlarındadır.
        if (context.HasModule("crm"))
        {
            foreach (DemoNote note in AcmeNotes)
            {
                Guid companyId = await context.Api.RequireRecordAsync("crm.company", note.Company, ct);
                await AddNoteAsync(await ApiOfAsync(context, note.UserKey), "crm.company", companyId, note.Body, ct);
            }
        }

        // Modül kayıtlarına notlar (varsa): fırsat, açık sevkiyat ve sefer.
        (string EntityKey, string UserKey, string[] Bodies)[] moduleNotes =
        [
            ("crm.opportunity", "can",
            [
                "Karar verici ile toplantı yapıldı; fiyat yerine teslim süresi garantisi öne çıkıyor.",
                "Rakip teklif %6 daha düşük. Yakıt farkı maddesiyle revize teklif hazırlanacak.",
                "Müşteri deneme sevkiyatından memnun kaldı; yıllık sözleşme taslağı istendi.",
            ]),
            ("logistics.shipment", context.Users[^1].Key,
            [
                "Alıcı depo teslimatı 14:00'ten sonra kabul etmiyor; sürücü bilgilendirildi.",
                "Yükleme sırasında 2 palet streçsiz geldi, fotoğraflandı ve gönderici onayıyla yüklendi.",
                "Gönderici yükleme saatini 09:30'a çekti; araç bir gün önceden bölgede olacak.",
                "Müşteri teslimat öncesi SMS ile bilgilendirme istiyor; irtibat kişisi irsaliyede yazılı.",
                "Yük sigortası poliçesi teyit edildi; teminat tutarı beyan edilen mal bedelini karşılıyor.",
            ]),
            ("logistics.trip", context.Users[0].Key,
            [
                "Sürücü ile güzergâh üzerinden geçildi; yakıt alımı anlaşmalı istasyondan yapılacak.",
                "Dönüş yükü aranıyor; boş dönüş olursa maliyet müşteriye yansıtılmayacak.",
                "Araç muayenesi ve takograf kalibrasyonu sefer öncesi kontrol edildi.",
                "Köprü ve otoyol geçişleri HGS hesabından karşılanacak; fişler sefer kapanışında eklenecek.",
            ]),
        ];
        foreach ((string entityKey, string userKey, string[] bodies) in moduleNotes)
        {
            if (!context.HasModule(entityKey.Split('.')[0]))
            {
                continue;
            }

            DemoApi api = await ApiOfAsync(context, userKey);

            List<JsonNode> records =
            [
                .. (await FirstRecordsAsync(api, entityKey, 50, ct))
                    .Where(r => !entityKey.StartsWith("logistics.", StringComparison.Ordinal) || OpenStatuses.Contains(r["values"]?["status"]?.GetValue<string>()))
                    .Take(bodies.Length),
            ];
            for (int i = 0; i < records.Count; i++)
            {
                await AddNoteAsync(api, entityKey, records[i]["id"]!.GetValue<Guid>(), bodies[i], ct);
            }
        }
    }

    private static Task<Guid> AddNoteAsync(DemoApi api, string entityKey, Guid recordId, string body, CancellationToken ct) =>
        api.CreateRecordAsync("core.note", new JsonObject
        {
            ["parentEntityKey"] = entityKey,
            ["parentId"] = recordId.ToString(),
            ["body"] = body,
        }, ct);

    // ---- Kişisel liste görünümleri

    private sealed record DemoGridView(string? Module, string UserKey, string Screen, string Name, string[] Columns, string? Sort, string? Filters = null);

    private static readonly DemoGridView[] GridViews =
    [
        new("crm", "can", "crm.companies", "Aday firmalarım", ["name", "status", "city", "owner", "phone"], "name", "status=Prospect"),
        new("crm", "can", "crm.companies", "Şehre göre müşteriler", ["name", "city", "industry", "phone", "email"], "city", "status=Customer"),
        new("crm", "ayse", "crm.companies", "Vergi bilgileriyle", ["name", "taxNumber", "city", "industry", "tags"], "name"),
        new("crm", "can", "crm.opportunities", "Kapanışa göre fırsatlar", ["title", "company", "stage", "amount", "probability", "closeDate"], "closeDate"),
        new("crm", "ayse", "crm.opportunities", "Öncelikli fırsatlar", ["title", "company", "amount", "owner", "priority", "nextActionDate"], "-priority"),
        new("crm", "can", "crm.leads", "Puanı yüksek adaylar", ["number", "subject", "requester", "status", "score", "source"], "-score"),
        new("crm", "elif", "crm.contacts", "Telefon rehberi", ["name", "company", "title", "phone", "email"], "name"),
        new(null, "ayse", "core.approvals", "Tutara göre onaylar", ["title", "process", "amount", "requester", "submitted", "status"], "-amount"),
        new(null, "deniz", "core.approvals", "En yeni talepler", ["title", "amount", "requester", "progress", "submitted"], "-submitted"),
        new(null, "ayse", "admin.users", "Son girişe göre üyeler", ["name", "email", "roles", "status", "lastSignIn"], "-lastSignInAt"),
        new(null, "mehmet", "admin.users", "Üyeler ve roller", ["name", "email", "unit", "roles", "twoFactor"], "name"),
        new(null, "deniz", "admin.import-log", "Hatalı içe aktarmalar", ["date", "user", "entity", "file", "status", "total", "failed"], "-failedCount"),
        new(null, "hakan", "admin.import-log", "Dosyaya göre", ["date", "file", "status", "total", "created", "skipped"], "fileName"),
    ];

    private static async Task SeedGridViewsAsync(DemoSeedContext context, CancellationToken ct)
    {
        foreach (DemoGridView view in GridViews)
        {
            // Görünüm kişiseldir: yalnızca bu firmanın üyesi olan kişi için ve ekranın modülü açıksa oluşturulur.
            if ((view.Module is not null && !context.HasModule(view.Module)) || context.FindUser(view.UserKey) is null)
            {
                continue;
            }

            DemoApi api = await context.AsAsync(view.UserKey);
            await api.PostAsync("/api/grid-views", new { screenKey = view.Screen, name = view.Name, columns = view.Columns, sort = view.Sort, filters = view.Filters }, ct);
        }
    }

    // ---- İletişim engelleri

    private static async Task SeedSuppressionsAsync(DemoSeedContext context, CancellationToken ct)
    {
        string domain = $"{context.Tenant.Slug}-musteri.demo";
        (string Channel, string Address, string Reason, string Note, int? Days)[] rows =
        [
            ("Email", $"muhasebe@eski-{domain}", "HardBounce", "Posta kutusu kapatılmış; bülten gönderimi geri döndü.", null),
            ("Email", $"info@kapanan-{domain}", "InvalidAddress", "Alan adı artık yok.", null),
            ("Email", $"satin.alma@sikayet-{domain}", "Complaint", "Alıcı iletiyi istenmeyen olarak işaretledi.", null),
            ("Sms", "0532 555 90 01", "OptOut", "Telefonda SMS almak istemediğini bildirdi.", null),
            ("Email", $"lojistik@gecici-{domain}", "HardBounce", "Kota dolu; 30 gün sonra yeniden denenecek.", 30),
        ];
        DemoApi api = await ApiOfAsync(context, "elif");
        JsonNode? last = null;
        foreach ((string channel, string address, string reason, string note, int? days) in rows)
        {
            last = await api.PostAsync("/api/communication/suppressions", new
            {
                channel,
                address,
                reason,
                note,
                endsAt = days is { } d ? context.Now.AddDays(d) : (DateTimeOffset?)null,
            }, ct);
        }

        // Biri kaldırılmış olsun (adres düzeltildi).
        await api.PostAsync($"/api/communication/suppressions/{last!["id"]!.GetValue<Guid>()}/lift", new { reason = "Müşteri posta kutusunu boşalttığını bildirdi." }, ct);
    }

    // ---- Okunmuş bildirimler

    private static async Task MarkSomeNotificationsReadAsync(DemoSeedContext context, CancellationToken ct)
    {
        // Yöneticinin kutusundaki eski yarısı okunmuş görünsün; diğer üyelerinki okunmamış kalır.
        JsonNode? page = await context.Api.GetAsync("/api/notifications?take=50", ct);
        JsonArray items = page!["items"]!.AsArray();
        foreach (JsonNode? item in items.Skip(items.Count / 2))
        {
            await context.Api.PostAsync($"/api/notifications/{item!["id"]!.GetValue<Guid>()}/read", null, ct);
        }
    }
}
