using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static Modulix.Api.Development.Demo.DemoMasterData;

namespace Modulix.Api.Development.Demo;

// Firma rehberi ekleri (ilişkiler, lokasyonlar, mükerrer birleştirme) ve müşteri adayları (form, puan kuralları, adaylar).
internal sealed partial class CrmDemoRun
{
    private const string LeadFormOrigin = "https://www.acmelojistik.example";

    /// <summary>
    /// Müşteri adayı. <see cref="Outcome"/>: New, Contacting, Qualified, Nurturing, Disqualified:&lt;neden&gt; ya da Converted.
    /// <see cref="ExistingCompany"/> doluysa aday mevcut firmaya (ve <see cref="ExistingContact"/> kişisine) bağlıdır.
    /// </summary>
    private sealed record LeadRow(
        string Key, string Owner, string Subject, string FirstName, string LastName, string? CompanyName, string Email, string Phone,
        string JobTitle, string City, string Industry, string Source, string? SourceDetail, string Priority, string ProductInterest,
        string Need, decimal? Budget, int TargetDays, string Outcome, string? Note = null, string? ExistingCompany = null,
        string? ExistingContact = null, string? UtmSource = null, string? UtmMedium = null, string? UtmCampaign = null);

    private static readonly LeadRow[] LeadRows =
    [
        new("lezzet", "can", "Soğuk zincir dağıtım teklif talebi", "Zeynep", "Arıkan", "Lezzet Süt Ürünleri A.Ş.", "zeynep.arikan@lezzetsut.demo",
            "0532 555 31 01", "Lojistik Müdürü", "Bursa", "gida-icecek", "Referral", "Anka Gıda tavsiyesi", "High", "Frigorifik araç taşıma",
            "Marmara bölgesindeki 140 satış noktasına haftada üç gün +4 °C dağıtım; mevcut taşıyıcıda sıcaklık sapması yaşanıyor.",
            2_400_000m, 45, "Qualified", "İhtiyaç ve bütçe netleşti; karar verici lojistik müdürü."),
        new("baysal", "can", "Almanya ihracat parsiyel taşıma", "Onur", "Baysal", "Baysal Makina Sanayi Ltd. Şti.", "onur.baysal@baysalmakina.demo",
            "0533 555 31 02", "Genel Müdür Yardımcısı", "Konya", "metal-makine", "Event", "Logitrans İstanbul Fuarı", "High", "Uluslararası parsiyel taşıma",
            "Stuttgart ve Münih'teki iki alıcıya ayda 4-5 parsiyel sevkiyat; gümrükleme dahil tek elden hizmet isteniyor.",
            1_850_000m, 30, "Converted", "Fuar görüşmesinden sonra fiyat çalışması istendi."),
        new("delta", "ayse", "Antrepo depolama kapasite talebi", "Kerem", "Polat", null, "kerem.polat@deltayapi.demo",
            "0533 555 02 11", "Proje Müdürü", "Ankara", "insaat", "Event", "Yapı Fuarı Ankara", "Normal", "Antrepo palet depolama",
            "İthal seramik ve vitrifiye için 250 palet antrepo alanı; şantiye takvimine göre kısmi çekiş yapılacak.",
            950_000m, 20, "Converted", "Proje takvimi onaylandı.", DeltaYapi, "kerem.polat@deltayapi.demo"),
        new("toroslar", "can", "Narenciye sezonu frigo sevkiyatı", "Hasan", "Yıldırım", null, "hasan.yildirim@toroslartarim.demo",
            "0539 555 07 11", "Genel Müdür", "Mersin", "tarim-hayvancilik", "Referral", "Yıldız Nakliyat yönlendirmesi", "High", "Frigorifik araç taşıma",
            "Aralık–Mart döneminde Mersin'den İstanbul ve Ankara hallerine haftalık 8-10 frigo sefer.",
            1_600_000m, 15, "Converted", "Sezon başlamadan anlaşma isteniyor.", ToroslarTarim, "hasan.yildirim@toroslartarim.demo"),
        new("moda", "elif", "E-ticaret fulfillment hizmeti", "Ece", "Demirtaş", "Moda Kapında E-Ticaret A.Ş.", "ece.demirtas@modakapinda.demo",
            "0535 555 31 05", "Operasyon Direktörü", "İstanbul", "e-ticaret", "Advertising", "Google Ads – e-ticaret depolama", "Normal",
            "Sipariş toplama ve paketleme", "Günlük 800-1.200 sipariş; iade yönetimi ve aynı gün kargoya teslim bekleniyor.",
            1_200_000m, 60, "Contacting", null, null, null, "google", "cpc", "eticaret-depolama"),
        new("polikim", "can", "ADR'li kimyasal taşıma fiyatı", "Volkan", "Sezer", "Polikim Boya Kimya A.Ş.", "volkan.sezer@polikim.demo",
            "0536 555 31 09", "Satın Alma Uzmanı", "Kocaeli", "kimya-plastik-kaucuk", "Phone", "Gelen arama", "Normal", "ADR'li taşıma",
            "Gebze–Mersin hattında ayda 12 sefer sınıf 3 yanıcı sıvı; mevcut sözleşme Mart sonunda bitiyor.",
            900_000m, 110, "Nurturing", "Mevcut sözleşmesi bitmeden iki ay önce yeniden aranacak."),
        new("bozkir", "ayse", "Proje taşımacılığı (ağır yük)", "Tarık", "Bozkır", "Bozkır Rüzgar Enerji A.Ş.", "tarik.bozkir@bozkirruzgar.demo",
            "0537 555 31 10", "Proje Lojistik Sorumlusu", "İzmir", "enerji", "Email", "info@ adresine gelen e-posta", "Low", "Gabari dışı yük taşıma",
            "Rüzgar türbini kanatlarının limandan sahaya taşınması.", null, 90, "Disqualified:NotATarget",
            "Gabari dışı / ağır yük taşımacılığı hizmet kapsamımızda değil."),
        new("dekorhan", "can", "Bölgesel depo ve mobilya dağıtımı", "Sibel", "Aktaş", "Dekorhan Mobilya Ltd. Şti.", "sibel.aktas@dekorhan.demo",
            "0538 555 31 11", "Mağazalar Koordinatörü", "Kayseri", "mobilya-orman-urunleri", "Manual", null, "Normal", "Serbest depo ve dağıtım",
            "İç Anadolu mağazaları için bölgesel depo ve montajlı teslimat.", 300_000m, 40, "Disqualified:NoBudget",
            "Bu yıl için lojistik bütçesi ayrılmamış; 2028 planına alındı."),
        new("saglikpark", "elif", "İlaç deposu soğuk oda ihtiyacı", "Dr. Mert", "Uysal", "Sağlıkpark Ecza Deposu A.Ş.", "mert.uysal@saglikpark.demo",
            "0541 555 31 12", "Kalite Güvence Müdürü", "İstanbul", "ilac-saglik-urunleri", "Referral", "Güven Sigorta tavsiyesi", "Urgent", "Soğuk hava deposu",
            "GDP uyumlu +2/+8 °C odada 180 palet; sıcaklık haritalama raporu şart.", 1_400_000m, 25, "Qualified",
            "Teknik şartname alındı, depo ziyareti planlanıyor."),
        new("tekno", "can", "Yan sanayi milkrun toplama", "Levent", "Çelik", "Tekno Döküm Sanayi A.Ş.", "levent.celik@teknodokum.demo",
            "0542 555 31 13", "Sevkiyat Şefi", "Bursa", "otomotiv", "Event", "Otomotiv Tedarik Zirvesi", "Normal", "Yurt içi komple araç taşıma",
            "Bursa OSB'deki beş tedarikçiden günlük milkrun toplama ve ana sanayiye JIT teslim.", 2_000_000m, 75, "Contacting"),
        new("burcu", "ayse", "Fuar standı malzeme taşıma", "Burcu", "Ersoy", null, "burcu.ersoy@ersoyetkinlik.demo",
            "0543 555 31 14", "Etkinlik Yöneticisi", "İstanbul", "profesyonel-hizmetler", "Other", "LinkedIn mesajı", "Low", "Şehir içi dağıtım",
            "Mart ayındaki fuar için stant malzemelerinin taşınması ve iki gün depolanması.", 85_000m, 95, "New"),
        new("ucuzyol", "can", "Fiyat karşılaştırma talebi", "Kaan", "Öztürk", "Ucuzyol Dış Ticaret Ltd. Şti.", "kaan.ozturk@ucuzyol.demo",
            "0544 555 31 15", "Firma Sahibi", "İstanbul", "toptan-perakende-ticaret", "Advertising", "Sosyal medya reklamı", "Low", "Yurt içi parsiyel taşıma",
            "Haftalık 20 palet parsiyel; yalnızca en düşük fiyat aranıyor.", 150_000m, 10, "Disqualified:Competitor",
            "Mevcut taşıyıcısı fiyat indirdi, onunla devam ediyor.", null, null, "instagram", "paid-social", "parsiyel-kampanya"),
    ];

    /// <summary>Web formundan gelen başvurular (herkese açık uçtan). Sonuncusu istenmeyen iletidir ve elenir.</summary>
    private static readonly (string Key, JsonObject Fields, string Outcome)[] WebFormLeads =
    [
        ("trakyaun", new JsonObject
        {
            ["submissionId"] = "demo-web-0001", ["subject"] = "Tekirdağ – İzmir haftalık komple araç", ["firstName"] = "Aslı", ["lastName"] = "Güler",
            ["companyName"] = "Trakya Un Fabrikası A.Ş.", ["email"] = "asli.guler@trakyaun.demo", ["phone"] = "0282 555 32 01",
            ["jobTitle"] = "Sevkiyat Planlama Uzmanı", ["country"] = "TR", ["city"] = "Tekirdağ", ["productInterest"] = "Yurt içi komple araç taşıma",
            ["message"] = "Haftada 6 araç un sevkiyatımız var. Yıllık sözleşme için fiyat ve araç garantisi koşullarınızı öğrenmek istiyoruz.",
            ["referrer"] = "https://www.acmelojistik.example/hizmetler/karayolu", ["utmSource"] = "google", ["utmMedium"] = "organic",
        }, "New"),
        ("nova", new JsonObject
        {
            ["submissionId"] = "demo-web-0002", ["subject"] = "Gümrük müşavirliği ve antrepo hizmeti", ["firstName"] = "Cenk", ["lastName"] = "Atalay",
            ["companyName"] = "Nova Medikal Ürünler Ltd. Şti.", ["email"] = "cenk.atalay@novamedikal.demo", ["phone"] = "0216 555 32 02",
            ["jobTitle"] = "İthalat Müdürü", ["country"] = "TR", ["city"] = "İstanbul", ["productInterest"] = "Antrepo depolama",
            ["message"] = "Çin'den gelen tıbbi sarf malzemeleri için antrepo ve ithalat gümrükleme desteği arıyoruz. Ayda 3-4 konteyner.",
            ["referrer"] = "https://www.acmelojistik.example/hizmetler/antrepo", ["utmSource"] = "linkedin", ["utmMedium"] = "paid-social",
            ["utmCampaign"] = "antrepo-2026",
        }, "Contacting"),
        ("spam", new JsonObject
        {
            ["submissionId"] = "demo-web-0003", ["subject"] = "Web siteniz için SEO paketi", ["firstName"] = "Dijital", ["lastName"] = "Ajans",
            ["email"] = "satis@seo-firsat.demo", ["message"] = "Sitenizi ilk sayfaya taşıyalım. Bu aya özel %50 indirimli SEO paketimizi inceleyin.",
            ["country"] = "TR",
        }, "Disqualified:Spam"),
    ];

    public async Task SeedDirectoryAsync()
    {
        DemoApi api = await As("ayse");

        // Firma ilişkileri: iştirak ve çözüm ortaklıkları.
        (string Parent, string Child, string Type, int StartYearsAgo, string? End, string Notes)[] relations =
        [
            (AnkaGida, ToroslarTarim, "Affiliate", 3, null, "Anka Gıda'nın narenciye tedarik iştiraki; sevkiyat planları ortak yapılır."),
            (SahinGumruk, GuvenSigorta, "Other", 2, null, "Gümrükleme dosyalarında emtia sigortası için çözüm ortaklığı."),
            (YildizNakliyat, PetroYakit, "Other", 4, Day(Today.AddMonths(-5)), "Akaryakıt tedarik anlaşması; sözleşme yenilenmedi."),
        ];
        foreach ((string parent, string child, string type, int years, string? end, string notes) in relations)
        {
            await CreateAsync(api, "crm.company-relation", new JsonObject
            {
                ["parentCompanyId"] = Company(parent).ToString(), ["childCompanyId"] = Company(child).ToString(), ["type"] = type,
                ["startDate"] = Day(new DateOnly(Today.Year - years, 3, 1)), ["endDate"] = end, ["notes"] = notes,
            });
        }

        // Lokasyonlar: müşterilerin yükleme/teslim noktaları, her biri sevk adresiyle.
        (string Company, string Name, string Code, string Type, string? Contact, string Line1, string District, string City, string Postal, string Notes)[] locations =
        [
            (AnkaGida, "Tuzla Soğuk Hava Deposu", "ANK-TZL", "Warehouse", "okan.tuncer@ankagida.demo", "Aydınlı Mah. Sanayi Cad. No: 14", "Tuzla", "İstanbul", "34953",
                "Rampa 3 ve 4 frigorifik araçlara ayrılmıştır; mal kabul 06:00–14:00."),
            (AnkaGida, "Çorlu Üretim Tesisi", "ANK-CRL", "Plant", null, "Velimeşe OSB 7. Sok. No: 21", "Çorlu", "Tekirdağ", "59860",
                "Yükleme öncesi araç iç sıcaklık kaydı istenir."),
            (EgeTekstil, "Çiğli Fabrika", "EGE-CGL", "Plant", "emre.gunes@egetekstil.demo", "Atatürk OSB 10006 Sok. No: 22", "Çiğli", "İzmir", "35620",
                "İhracat yüklemeleri salı ve perşembe; askılı yükleme için bar gerekir."),
            (EgeTekstil, "Alsancak Liman Teslim Noktası", "EGE-ALS", "Delivery", null, "Liman Cad. Gümrük Sahası C Kapısı", "Konak", "İzmir", "35220",
                "Konteyner teslimlerinde liman giriş randevusu bir gün önce alınır."),
            (MarmaraOtomotiv, "Nilüfer Fabrika", "MRM-NLF", "Plant", "gizem.aksoy@marmaraotomotiv.demo", "Nilüfer OSB Mavi Cad. No: 5", "Nilüfer", "Bursa", "16140",
                "JIT pencere: 07:00, 13:00 ve 19:00; gecikme bildirimi 30 dakika önce yapılır."),
            (MarmaraOtomotiv, "Gebze Ara Depo", "MRM-GBZ", "Warehouse", null, "Güzeller OSB İnönü Mah. 1. Cad. No: 9", "Gebze", "Kocaeli", "41400",
                "Kasa değişimli çalışılır; boş kasa iadesi aynı araçla."),
            (BosforKimya, "Dilovası Tank Sahası", "BSF-DLV", "Warehouse", "murat.sen@bosforkimya.demo", "GEBKİM OSB Kimya Cad. No: 31", "Dilovası", "Kocaeli", "41455",
                "ADR ekipmanı ve sürücü SRC-5 belgesi girişte kontrol edilir."),
            (AnadoluElektronik, "Dudullu Dağıtım Merkezi", "ANE-DDL", "Warehouse", "buse.kara@anadoluelektronik.demo", "Dudullu OSB 2. Cad. No: 17", "Ümraniye", "İstanbul", "34776",
                "Kampanya dönemlerinde vardiya 24 saate çıkar."),
            (AnadoluElektronik, "Ankara Bölge Mağazası", "ANE-ANK", "Store", null, "Eskişehir Yolu 9. km No: 266", "Çankaya", "Ankara", "06800",
                "Mağaza teslimleri AVM yük asansörü saatlerine (08:00–10:00) göre yapılır."),
            (DeltaYapi, "Etimesgut Şantiyesi", "DLT-ETM", "Delivery", "kerem.polat@deltayapi.demo", "Bağlıca Mah. 1240. Cad. Şantiye Girişi", "Etimesgut", "Ankara", "06790",
                "Şantiye içinde forklift yok; indirme için vinçli araç gerekir."),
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

        await SeedMergeAsync();
    }

    /// <summary>Mükerrer firma: satış temsilcisi aynı müşteriyi ikinci kez açmış; yönetici ana kayıtla birleştirir.</summary>
    private async Task SeedMergeAsync()
    {
        DemoApi can = await As("can");
        Guid duplicate = await CreateAsync(can, "crm.company", new JsonObject
        {
            ["name"] = "Bosfor Kimya (Gebze Şube)", ["kind"] = "Organization", ["city"] = "Kocaeli", ["phone"] = "0262 555 05 06",
            ["industry"] = "kimya-plastik-kaucuk", ["status"] = "Prospect", ["source"] = "ColdCall",
            ["notes"] = "Fuarda alınan kartvizitten açıldı; ana firma kaydıyla aynı müşteri olduğu anlaşıldı.",
        });

        DemoApi ayse = await As("ayse");
        Guid target = Company(BosforKimya);
        JsonObject request = new()
        {
            ["sourceId"] = duplicate.ToString(),
            ["sourceVersion"] = await VersionAsync(ayse, "crm.company", duplicate),
            ["targetVersion"] = await VersionAsync(ayse, "crm.company", target),
        };
        JsonNode? preview = await ayse.PostAsync($"/api/crm/companies/{target}/merge/preview", request.DeepClone(), ct);
        if (preview!["blockers"]!.AsArray().Count == 0)
        {
            await ayse.PostAsync($"/api/crm/companies/{target}/merge", request, ct);
        }
    }

    public async Task SeedLeadsAsync()
    {
        DemoApi admin = await As("ayse");

        // Web formu: varsayılan sorumlu satış temsilcisi; yalnızca kurumsal siteden gönderim kabul edilir.
        Guid formId = await CreateAsync(admin, "crm.lead-form", new JsonObject
        {
            ["name"] = "Kurumsal site – Teklif iste formu", ["isActive"] = true, ["defaultOwnerId"] = UserId("can").ToString(),
            ["allowedOrigins"] = LeadFormOrigin,
        });
        await CreateAsync(admin, "crm.lead-form", new JsonObject
        {
            ["name"] = "Çağrı merkezi entegrasyonu", ["isActive"] = true, ["defaultOwnerId"] = UserId("elif").ToString(), ["serverOnly"] = true,
        });
        string formKey = (await admin.GetAsync($"/api/records/crm.lead-form/{formId}", ct))!["values"]!["formKey"]!.GetValue<string>();

        (string Name, string Field, string Operator, string? Value, int Points, string Description)[] rules =
        [
            ("Tavsiye ile gelen aday", "source", "equals", "Referral", 20, "Mevcut müşteri tavsiyesi dönüşüm oranını yükseltir."),
            ("Fuar / etkinlik görüşmesi", "source", "equals", "Event", 15, "Yüz yüze tanışılan adaylar."),
            ("Web formu başvurusu", "source", "equals", "WebForm", 10, "Kendi isteğiyle başvuran aday."),
            ("Karar verici unvan (müdür)", "jobTitle", "contains", "Müdür", 15, "Müdür ve üzeri unvanlar."),
            ("Kurumsal telefon var", "phone", "isSet", null, 5, "Telefonla ulaşılabilir."),
            ("Web sitesi belirtilmiş", "website", "isSet", null, 5, "Kurumsal kimliği doğrulanabilir."),
            ("Soğuk zincir ilgisi", "productInterest", "contains", "Frigorifik", 10, "Uzmanlık alanımız, yüksek marj."),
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

        foreach (LeadRow row in LeadRows)
        {
            DemoApi api = await As(row.Owner);
            Guid id = await CreateAsync(api, "crm.lead", new JsonObject
            {
                ["subject"] = row.Subject, ["firstName"] = row.FirstName, ["lastName"] = row.LastName, ["companyName"] = row.CompanyName,
                ["email"] = row.Email, ["phone"] = row.Phone, ["jobTitle"] = row.JobTitle, ["city"] = row.City, ["country"] = "TR",
                ["industry"] = row.Industry, ["source"] = row.Source, ["sourceDetail"] = row.SourceDetail, ["priority"] = row.Priority,
                ["productInterest"] = row.ProductInterest, ["needDescription"] = row.Need, ["estimatedBudget"] = row.Budget, ["currency"] = "TRY",
                ["targetPurchaseDate"] = Day(Today.AddDays(row.TargetDays)),
                ["website"] = row.CompanyName is null ? null : $"https://{row.Email[(row.Email.IndexOf('@') + 1)..].Replace(".demo", ".example")}",
                ["companyId"] = row.ExistingCompany is null ? null : Company(row.ExistingCompany).ToString(),
                ["contactId"] = row.ExistingContact is null ? null : Contact(row.ExistingContact).ToString(),
                ["utmSource"] = row.UtmSource, ["utmMedium"] = row.UtmMedium, ["utmCampaign"] = row.UtmCampaign,
            });
            leads[row.Key] = id;
            await ApplyLeadOutcomeAsync(api, id, row.Outcome, row.Note);
        }

        // Web formu başvuruları tarayıcıdan gelir gibi (Origin başlığıyla) herkese açık uçtan gönderilir.
        DemoApi can = await As("can");
        foreach ((string key, JsonObject fields, string outcome) in WebFormLeads)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, $"/api/public/lead-forms/{context.Tenant.Slug}/{formKey}")
            {
                Content = JsonContent.Create(fields),
            };
            request.Headers.Add("Origin", context.Localize(LeadFormOrigin));
            using HttpResponseMessage response = await admin.Http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new DemoSeedException($"Örnek veri: web formu gönderimi reddedildi ({(int)response.StatusCode}): {await response.Content.ReadAsStringAsync(ct)}");
            }

            Guid id = await can.RequireRecordAsync("crm.lead", fields["email"]!.GetValue<string>(), ct);
            leads[key] = id;
            await ApplyLeadOutcomeAsync(can, id, outcome, outcome.EndsWith("Spam", StringComparison.Ordinal) ? "İstenmeyen satış iletisi." : null);
        }
    }

    private async Task ApplyLeadOutcomeAsync(DemoApi api, Guid id, string outcome, string? note)
    {
        Task<JsonNode?> Act(string action, JsonObject? body = null) => ActAsync(api, "crm.lead", "leads", id, action, body);

        string[] parts = outcome.Split(':');
        switch (parts[0])
        {
            case "Contacting":
                await Act("start-contacting");
                break;
            case "Qualified":
            case "Converted":
                await Act("start-contacting");
                await Act("qualify", new JsonObject { ["note"] = note });
                break;
            case "Nurturing":
                await Act("start-contacting");
                await Act("nurture", new JsonObject { ["followUpAt"] = Stamp(At(50, 10)), ["note"] = note });
                break;
            case "Disqualified":
                await Act("disqualify", new JsonObject { ["reason"] = parts[1], ["note"] = note });
                break;
        }
    }

    /// <summary>Nitelikli müşteri adayını fırsata dönüştürür; oluşan fırsat <paramref name="opportunityKey"/> ile kaydedilir.</summary>
    private async Task ConvertLeadAsync(string leadKey, string owner, string opportunityKey, JsonObject request)
    {
        DemoApi api = await As(owner);
        JsonNode? result = await ActAsync(api, "crm.lead", "leads", leads[leadKey], "convert", request);
        opportunities[opportunityKey] = result!["opportunityId"]!.GetValue<Guid>();
    }
}
