using System.Globalization;
using System.Text.Json.Nodes;
using static Modulix.Api.Development.Demo.DemoMasterData;

namespace Modulix.Api.Development.Demo;

// Fırsatlar (aşama geçmişi gerçek aşama değişimleriyle), ilgili kişiler, rakipler ve aktiviteler.
internal sealed partial class CrmDemoRun
{
    private static readonly string[] Stages = ["Lead", "Qualified", "Proposal", "Negotiation"];

    private static readonly string[] StageNotes =
    [
        string.Empty,
        "İhtiyaç, hacim ve bütçe müşteriyle doğrulandı.",
        "Maliyet çalışması tamamlandı; teklif hazırlanıyor.",
        "Teklif sunuldu; fiyat ve ödeme koşulları görüşülüyor.",
    ];

    /// <summary>
    /// Fırsat. <see cref="Close"/>: "M0" bu ayın son günü, "M1" gelecek ayın son günü, sayı ise bugüne göre gün farkı.
    /// <see cref="End"/>: Open (aşamada kalır), Quote (teklif bölümü kapatır), Won:&lt;gün&gt;, Lost:&lt;neden&gt;, Hold.
    /// </summary>
    private sealed record OpportunityRow(
        string Key, string Owner, string Title, string Company, string Contact, string Type, string Source, decimal Amount, string Currency,
        string Close, string Stage, string End, string Priority, string BudgetStatus, string Need, string? NextAction = null,
        int? NextActionDays = null, string? EndNote = null);

    private static readonly OpportunityRow[] OpportunityRows =
    [
        new("anka-sozlesme", "ayse", "Anka Gıda – 2027 soğuk zincir dağıtım sözleşmesi", AnkaGida, "selin.aydin@ankagida.demo", "Renewal", "Referral",
            9_600_000m, "TRY", "M0", "Negotiation", "Open", "High", "Confirmed",
            "2027 yılı için Marmara ve Ege bölgesine haftalık 5 frigorifik sefer ve Tuzla'da 300 palet soğuk depolama.",
            "Revize fiyat tablosunun satın alma müdürüyle görüşülmesi", 3),
        new("ege-ihracat", "can", "Ege Tekstil – Almanya/Hollanda ihracat taşımaları", EgeTekstil, "derya.koc@egetekstil.demo", "Upsell", "Referral",
            360_000m, "EUR", "M1", "Proposal", "Open", "High", "Unconfirmed",
            "2027 sezonu için haftada iki komple tır ihracat; askılı taşıma ve ihracat gümrüklemesi dahil.",
            "Teklifin dış ticaret müdürüyle birlikte gözden geçirilmesi", 5),
        new("marmara-jit", "ayse", "Marmara Otomotiv – JIT milkrun ve ara depo", MarmaraOtomotiv, "tolga.erdem@marmaraotomotiv.demo", "Upsell", "Event",
            5_500_000m, "TRY", "M1", "Proposal", "Open", "High", "Confirmed",
            "Bursa–Gebze hattında günlük milkrun ve Gebze'de 1.200 m² ara depo; kasa değişimli çalışma.",
            "Onaylanan teklifin müşteriye sunulması", 2),
        new("bosfor-adr", "can", "Bosfor Kimya – ADR taşıma ve antrepo paketi", BosforKimya, "murat.sen@bosforkimya.demo", "Upsell", "Referral",
            2_750_000m, "TRY", "-12", "Negotiation", "Quote", "High", "Confirmed",
            "Yıllık 60 ADR'li sefer ve antrepoda 400 palet tehlikeli madde depolama."),
        new("anadolu-eticaret", "can", "Anadolu Elektronik – e-ticaret fulfillment", AnadoluElektronik, "buse.kara@anadoluelektronik.demo", "NewCustomer",
            "Advertising", 2_740_000m, "TRY", "M1", "Proposal", "Open", "Normal", "Unconfirmed",
            "Aylık 6.000 sipariş için toplama, paketleme ve şehir içi teslimat; 350 palet stok alanı.",
            "İç onay sonucunun takibi", 1),
        new("kuzey-dagitim", "ayse", "Kuzey Mobilya – bölgesel dağıtım", KuzeyMobilya, "nihan.ozer@kuzeymobilya.demo", "NewCustomer", "Phone",
            1_300_000m, "TRY", "-3", "Negotiation", "Quote", "Normal", "Confirmed",
            "İç Anadolu bayilerine parsiyel sevkiyat ve mağaza teslimleri."),
        new("anka-depo", "ayse", "Anka Gıda – Tuzla soğuk hava deposu kiralama", AnkaGida, "okan.tuncer@ankagida.demo", "Upsell", "Referral",
            2_880_000m, "TRY", "-75", "Negotiation", "Won:-75", "Normal", "Confirmed",
            "Tuzla'da 375 paletlik +4 °C oda, 12 ay.", EndNote: "Mevcut hizmet kalitesi ve depoya yakınlık belirleyici oldu."),
        new("ege-antrepo", "can", "Ege Tekstil – İzmir antrepo depolama", EgeTekstil, "emre.gunes@egetekstil.demo", "Renewal", "Referral",
            1_920_000m, "TRY", "-140", "Negotiation", "Won:-140", "Normal", "Confirmed",
            "İthal kumaş için 400 palet antrepo alanı ve giriş beyannameleri.", EndNote: "Sözleşme bir yıl daha yenilendi."),
        new("marmara-ftl", "ayse", "Marmara Otomotiv – Bursa–Gebze düzenli FTL hattı", MarmaraOtomotiv, "gizem.aksoy@marmaraotomotiv.demo", "NewCustomer", "Event",
            5_400_000m, "TRY", "-200", "Negotiation", "Won:-200", "High", "Confirmed",
            "Günde iki komple araç, yılda 190 sefer.", EndNote: "Zamanında teslim taahhüdü ve yedek araç garantisi ile kazanıldı."),
        new("bosfor-gumruk", "can", "Bosfor Kimya – ithalat gümrükleme hizmeti", BosforKimya, "murat.sen@bosforkimya.demo", "Upsell", "Referral",
            780_000m, "TRY", "-1", "Proposal", "Quote", "Normal", "Unconfirmed",
            "Yıllık 120 ithalat beyannamesi için gümrük müşavirliği hizmeti."),
        new("anadolu-kampanya", "can", "Anadolu Elektronik – kampanya dönemi ek depo", AnadoluElektronik, "buse.kara@anadoluelektronik.demo", "NewCustomer",
            "Advertising", 640_000m, "TRY", "20", "Proposal", "Quote", "Low", "Unknown",
            "Kasım–Aralık kampanyaları için üç aylık 500 palet ek alan."),
        new("sahin-cerceve", "ayse", "Şahin Gümrük – ortak müşteri taşımaları çerçeve anlaşması", SahinGumruk, "cemal.sahin@sahingumruk.demo", "Other", "Referral",
            2_100_000m, "TRY", "70", "Qualified", "Hold", "Normal", "Unknown",
            "Müşavirliğin müşterilerine antrepo ve iç taşıma hizmetinin ortak sunulması.",
            EndNote: "Müşavirlik ortaklık yapısını yeniden düzenliyor; karar yeni yıla kaldı."),
        new("toroslar-liman", "can", "Toroslar Tarım – Mersin limanı konteyner elleçleme", ToroslarTarim, "hasan.yildirim@toroslartarim.demo", "NewCustomer", "Referral",
            890_000m, "TRY", "75", "Lead", "Open", "Normal", "Unknown",
            "İhracat sezonunda frigorifik konteyner dolumu ve liman teslimi.", "Hacim bilgisinin alınması için arama", 6),
        new("delta-dagitim", "can", "Delta Yapı – Ankara şehir içi şantiye dağıtımı", DeltaYapi, "kerem.polat@deltayapi.demo", "NewCustomer", "Event",
            1_150_000m, "TRY", "-5", "Qualified", "Lost:NoDecision", "Low", "None",
            "Üç şantiyeye günlük malzeme dağıtımı.", EndNote: "Müşteri dağıtımı kendi araçlarıyla yapmaya karar verdi."),
        new("marmara-konteyner", "can", "Marmara Otomotiv – ihracat konteyner dolum hizmeti", MarmaraOtomotiv, "tolga.erdem@marmaraotomotiv.demo", "Upsell", "Referral",
            1_180_000m, "TRY", "-45", "Negotiation", "Quote", "Normal", "Confirmed",
            "Yıllık 240 konteyner dolum ve lashing; Gebze ara deposunda."),
        new("ege-numune", "can", "Ege Tekstil – numune ekspres gönderileri", EgeTekstil, "derya.koc@egetekstil.demo", "Upsell", "Email",
            305_000m, "TRY", "-8", "Negotiation", "Quote", "Normal", "Confirmed",
            "İstanbul showroom ve alıcı ofislerine günlük numune teslimatı."),
    ];

    /// <summary>Fırsatın firması (aktivite ve tekliflerde firma bağını kurmak için).</summary>
    private readonly Dictionary<string, string> opportunityCompany = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Guid> competitors = new(StringComparer.Ordinal);

    public async Task SeedOpportunitiesAsync()
    {
        // Nitelikli üç müşteri adayı fırsata dönüşür: biri yeni firma ve kişi açar, ikisi mevcut firmaya bağlanır.
        await ConvertLeadAsync("baysal", "can", "baysal-ihracat", new JsonObject
        {
            ["createCompany"] = true, ["companyName"] = "Baysal Makina Sanayi Ltd. Şti.", ["companyKind"] = "Organization",
            ["createContact"] = true, ["contactFirstName"] = "Onur", ["contactLastName"] = "Baysal",
            ["opportunityTitle"] = "Baysal Makina – Almanya parsiyel ihracat", ["amount"] = 1_850_000m, ["currency"] = "TRY",
            ["expectedCloseDate"] = Day(MonthEnd(1)),
        });
        await ConvertLeadAsync("delta", "ayse", "delta-antrepo", new JsonObject
        {
            ["companyId"] = Company(DeltaYapi).ToString(), ["contactId"] = Contact("kerem.polat@deltayapi.demo").ToString(),
            ["opportunityTitle"] = "Delta Yapı – şantiye malzemesi antrepo depolama", ["amount"] = 950_000m, ["currency"] = "TRY",
            ["expectedCloseDate"] = Day(MonthEnd(0)),
        });
        await ConvertLeadAsync("toroslar", "can", "toroslar-frigo", new JsonObject
        {
            ["companyId"] = Company(ToroslarTarim).ToString(), ["contactId"] = Contact("hasan.yildirim@toroslartarim.demo").ToString(),
            ["opportunityTitle"] = "Toroslar Tarım – narenciye sezonu frigo sevkiyat", ["amount"] = 1_600_000m, ["currency"] = "TRY",
            ["expectedCloseDate"] = Day(MonthEnd(0)),
        });
        opportunityCompany["delta-antrepo"] = DeltaYapi;
        opportunityCompany["toroslar-frigo"] = ToroslarTarim;
        await AdvanceAsync(await As("ayse"), opportunities["delta-antrepo"], "Proposal");
        await AdvanceAsync(await As("can"), opportunities["toroslar-frigo"], "Negotiation");

        await CreateOpportunitiesAsync(OpportunityRows);
        await SeedOpportunityPeopleAsync();
        await CloseOpportunitiesAsync(OpportunityRows);
    }

    /// <summary>Fırsatları açar ve her birini aradaki aşamalardan geçirerek hedef aşamasına taşır.</summary>
    private async Task CreateOpportunitiesAsync(OpportunityRow[] rows)
    {
        foreach (OpportunityRow row in rows)
        {
            DemoApi api = await As(row.Owner);
            Guid id = await CreateAsync(api, "crm.opportunity", new JsonObject
            {
                ["title"] = row.Title,
                ["companyId"] = Company(row.Company).ToString(),
                ["contactId"] = Contact(row.Contact).ToString(),
                ["type"] = row.Type,
                ["source"] = row.Source,
                ["amount"] = row.Amount,
                ["currency"] = row.Currency,
                ["customerBudget"] = row.BudgetStatus == "Confirmed" ? decimal.Round(row.Amount * 1.05m, 0) : null,
                ["budgetStatus"] = row.BudgetStatus,
                ["expectedCloseDate"] = Day(CloseDate(row.Close)),
                ["priority"] = row.Priority,
                ["needDescription"] = row.Need,
                ["nextAction"] = row.NextAction,
                ["nextActionDate"] = row.NextActionDays is { } days ? Day(Today.AddDays(days)) : null,
            });
            opportunities[row.Key] = id;
            opportunityCompany[row.Key] = row.Company;
            await AdvanceAsync(api, id, row.Stage);
        }
    }

    /// <summary>Teklife bağlı olmayan kapanışlar (kazanıldı, kaybedildi, beklemede); teklifli fırsatları teklif bölümü kapatır.</summary>
    private async Task CloseOpportunitiesAsync(OpportunityRow[] rows)
    {
        foreach (OpportunityRow row in rows)
        {
            DemoApi api = await As(row.Owner);
            string[] end = row.End.Split(':');
            switch (end[0])
            {
                case "Won":
                    await WinAsync(api, row.Key, Today.AddDays(int.Parse(end[1], CultureInfo.InvariantCulture)), null, row.EndNote!);
                    break;
                case "Lost":
                    await ActAsync(api, "crm.opportunity", "opportunities", opportunities[row.Key], "lose", new JsonObject
                    {
                        ["reason"] = end[1], ["note"] = row.EndNote, ["recontactDate"] = Day(Today.AddMonths(6)), ["createFollowUp"] = true,
                    });
                    break;
                case "Hold":
                    await ActAsync(api, "crm.opportunity", "opportunities", opportunities[row.Key], "hold", new JsonObject
                    {
                        ["reason"] = row.EndNote, ["reviewDate"] = Day(Today.AddDays(35)),
                    });
                    break;
            }
        }
    }

    private DateOnly CloseDate(string spec) =>
        spec[0] == 'M' ? MonthEnd(int.Parse(spec[1..], CultureInfo.InvariantCulture)) : Today.AddDays(int.Parse(spec, CultureInfo.InvariantCulture));

    /// <summary>Fırsatı ilk aşamadan hedef aşamaya, aradaki her aşamadan geçirerek taşır (aşama tarihçesi oluşur).</summary>
    private async Task AdvanceAsync(DemoApi api, Guid id, string targetStage)
    {
        for (int i = 1; i <= Array.IndexOf(Stages, targetStage); i++)
        {
            await ActAsync(api, "crm.opportunity", "opportunities", id, "stage", new JsonObject { ["stage"] = Stages[i], ["note"] = StageNotes[i] });
        }
    }

    private Task WinAsync(DemoApi api, string key, DateOnly closeDate, decimal? wonAmount, string reason) =>
        ActAsync(api, "crm.opportunity", "opportunities", opportunities[key], "win", new JsonObject
        {
            ["actualCloseDate"] = Day(closeDate),
            ["wonAmount"] = wonAmount,
            ["reason"] = reason,
            ["handoverNote"] = "Operasyon ekibine devredildi; başlangıç toplantısı müşteri temsilcisiyle planlanacak.",
        });

    private async Task SeedOpportunityPeopleAsync()
    {
        DemoApi api = await As("ayse");

        (string Opportunity, string Contact, string[] Roles, bool Primary, string? Note)[] people =
        [
            ("anka-sozlesme", "selin.aydin@ankagida.demo", ["DecisionMaker", "Purchaser"], true, "Sözleşmeyi imzalayacak; fiyat hassasiyeti yüksek."),
            ("anka-sozlesme", "okan.tuncer@ankagida.demo", ["TechnicalEvaluator", "EndUser"], false, "Sıcaklık kayıtları ve teslim pencerelerini değerlendiriyor."),
            ("ege-ihracat", "derya.koc@egetekstil.demo", ["DecisionMaker", "BudgetOwner"], true, null),
            ("ege-ihracat", "emre.gunes@egetekstil.demo", ["EndUser"], false, "Yükleme planını o yapacak."),
            ("marmara-jit", "tolga.erdem@marmaraotomotiv.demo", ["DecisionMaker", "BudgetOwner"], true, null),
            ("marmara-jit", "gizem.aksoy@marmaraotomotiv.demo", ["TechnicalEvaluator", "Champion"], false, "Mevcut hat performansından memnun; içeride bizi destekliyor."),
            ("bosfor-adr", "murat.sen@bosforkimya.demo", ["DecisionMaker"], true, null),
            ("anadolu-eticaret", "buse.kara@anadoluelektronik.demo", ["Champion", "EndUser"], true, "Genel müdür onayı için iç sunum hazırlıyor."),
            ("toroslar-frigo", "hasan.yildirim@toroslartarim.demo", ["DecisionMaker", "BudgetOwner"], true, null),
            ("kuzey-dagitim", "nihan.ozer@kuzeymobilya.demo", ["Purchaser"], true, "Üç firmadan teklif topluyor."),
            ("marmara-konteyner", "gizem.aksoy@marmaraotomotiv.demo", ["EndUser"], false, "Dolum planlarını haftalık paylaşacak."),
            ("ege-numune", "emre.gunes@egetekstil.demo", ["EndUser"], false, null),
        ];
        foreach ((string opportunity, string contact, string[] roles, bool primary, string? note) in people)
        {
            Guid opportunityId = opportunities[opportunity];
            JsonArray existing = await ListAsync(api, "crm.opportunity-contact", $"opportunityId={opportunityId}");
            JsonObject values = new()
            {
                ["roles"] = new JsonArray([.. roles.Select(r => (JsonNode?)JsonValue.Create(r))]),
                ["isPrimary"] = primary && existing.All(e => e!["values"]!["isPrimary"]?.GetValue<bool>() != true || IsContact(e, contact)),
                ["note"] = note,
            };

            // Fırsatın birincil kişisi bağlantı olarak zaten varsa rolleri onun üzerine yazılır.
            if (existing.FirstOrDefault(e => IsContact(e!, contact)) is { } link)
            {
                await api.UpdateRecordAsync("crm.opportunity-contact", link["id"]!.GetValue<Guid>(), Clean(values), ct);
                continue;
            }

            values["opportunityId"] = opportunityId.ToString();
            values["contactId"] = Contact(contact).ToString();
            await CreateAsync(api, "crm.opportunity-contact", values);
        }

        (string Opportunity, string Key, string Name, string Strengths, string Weaknesses, decimal? Amount, string Currency, string? Notes)[] rivals =
        [
            ("anka-sozlesme", "anka:kervan", "Kervan Global Taşımacılık", "Geniş frigorifik filo, agresif fiyat.", "Sıcaklık kaydı raporlaması zayıf; Tuzla'da deposu yok.",
                9_150_000m, "TRY", "Satın alma, fiyatı pazarlık kozu olarak kullanıyor."),
            ("anka-sozlesme", "anka:poyraz", "Poyraz Soğuk Zincir Lojistik", "Ege bölgesinde güçlü dağıtım ağı.", "Marmara'da alt taşeronla çalışıyor.", null, "TRY", null),
            ("ege-ihracat", "ege:kervan", "Kervan Global Taşımacılık", "Almanya'da kendi aktarma deposu var.", "Askılı taşıma ekipmanı sınırlı.", 345_000m, "EUR", null),
            ("marmara-jit", "marmara:hizir", "Hızır Lojistik", "Bursa'da yerleşik, kısa tepki süresi.", "Ara depo hizmeti vermiyor.", 5_200_000m, "TRY", null),
            ("anadolu-eticaret", "anadolu:bereket", "Bereket Depoculuk ve Fulfillment", "E-ticaret entegrasyonları hazır.", "Şehir içi dağıtımı kargo firmasına bırakıyor.",
                2_600_000m, "TRY", "Müşteri entegrasyon süresini karşılaştırıyor."),
            ("kuzey-dagitim", "kuzey:hizir", "Hızır Lojistik", "Kayseri'de aktarma merkezi, düşük birim fiyat.", "Montajlı teslimat yapmıyor.", 1_190_000m, "TRY",
                "Fiyatı yaklaşık %8 daha düşük."),
            ("bosfor-adr", "bosfor:poyraz", "Poyraz Nakliyat", "ADR filosu yeni.", "Antrepo hizmeti yok; iki ayrı tedarikçi gerekir.", 2_900_000m, "TRY", null),
            ("toroslar-frigo", "toroslar:yerel", "Mersin Hal Nakliyeciler Kooperatifi", "Sezonluk esnek araç temini.", "Sıcaklık takibi ve sigorta güvencesi yok.", null, "TRY", null),
        ];
        foreach ((string opportunity, string key, string name, string strengths, string weaknesses, decimal? amount, string currency, string? notes) in rivals)
        {
            competitors[key] = await CreateAsync(api, "crm.opportunity-competitor", new JsonObject
            {
                ["opportunityId"] = opportunities[opportunity].ToString(), ["name"] = name, ["strengths"] = strengths, ["weaknesses"] = weaknesses,
                ["alternativeAmount"] = amount, ["alternativeCurrency"] = amount is null ? null : currency, ["notes"] = notes,
            });
        }
    }

    private bool IsContact(JsonNode link, string email) =>
        Guid.TryParse(link["values"]!["contactId"]?.GetValue<string>(), out Guid id) && id == Contact(email);

    /// <summary>
    /// Aktivite. <see cref="Mode"/>: Done (geçmişte tamamlandı), Planned (ileri tarihli), Overdue (vadesi geçti, açık), Cancelled, InProgress,
    /// Blocked. <see cref="Day"/> bugüne göre gün farkı, <see cref="Hour"/> İstanbul saati; toplantı/ziyaret <see cref="Minutes"/> sürer.
    /// <see cref="People"/>: katılımcılar; "@" içeren müşteri kişisinin e-postası, içermeyen demo üyesidir.
    /// </summary>
    private sealed record ActivityRow(
        string Owner, string Type, string Subject, string Mode, int Day, int Hour, int Minutes, string? Company, string? Contact,
        string? Opportunity, string? Lead, string Notes, string? Outcome = null, string Priority = "Normal", string? Location = null,
        string[]? People = null, string? Reason = null);

    private static readonly ActivityRow[] ActivityRows =
    [
        // Tamamlananlar
        new("ayse", "Meeting", "Anka Gıda 2027 sözleşme yenileme toplantısı", "Done", -9, 10, 90, AnkaGida, "selin.aydin@ankagida.demo", "anka-sozlesme", null,
            "Yeni dönem hacimleri ve sıcaklık raporlama beklentileri konuşuldu. Fiyat tablosunda %12 indirim talep edildi.",
            Location: "Anka Gıda Tuzla tesisi, toplantı salonu", People: ["can", "okan.tuncer@ankagida.demo"]),
        new("ayse", "Call", "Anka Gıda – revize fiyat hakkında telefon görüşmesi", "Done", -4, 15, 20, AnkaGida, "selin.aydin@ankagida.demo", "anka-sozlesme", null,
            "Hacim taahhüdü karşılığı indirim önerildi; müşteri yönetimle görüşüp dönecek.", "Reached"),
        new("can", "Visit", "Ege Tekstil Çiğli fabrika yükleme sahası ziyareti", "Done", -15, 11, 120, EgeTekstil, "emre.gunes@egetekstil.demo", "ege-ihracat", null,
            "Askılı yükleme düzeni ve rampa yükseklikleri incelendi; fotoğraflar operasyona iletildi.", Location: "Ege Tekstil Çiğli Fabrika", People: ["burak"]),
        new("can", "Email", "Ege Tekstil – ihracat teklifinin gönderilmesi", "Done", -6, 16, 10, EgeTekstil, "derya.koc@egetekstil.demo", "ege-ihracat", null,
            "Teklif ve transit süre tablosu e-postayla iletildi.", "Sent"),
        new("ayse", "Meeting", "Marmara Otomotiv milkrun süreç çalıştayı", "Done", -12, 14, 120, MarmaraOtomotiv, "tolga.erdem@marmaraotomotiv.demo", "marmara-jit", null,
            "Tedarikçi toplama rotaları ve JIT pencereleri üzerinden geçildi; ara depo yerleşimi için plan istendi.",
            Location: "Marmara Otomotiv Nilüfer Fabrika", People: ["burak", "gizem.aksoy@marmaraotomotiv.demo"]),
        new("can", "Call", "Bosfor Kimya – teklif koşullarının teyidi", "Done", -14, 11, 15, BosforKimya, "murat.sen@bosforkimya.demo", "bosfor-adr", null,
            "Ödeme vadesi 45 gün olarak teyit edildi; sözleşme taslağı istenecek.", "Reached"),
        new("can", "Meeting", "Anadolu Elektronik fulfillment tanıtım toplantısı", "Done", -10, 13, 60, AnadoluElektronik, "buse.kara@anadoluelektronik.demo", "anadolu-eticaret", null,
            "Depo yönetim sistemi entegrasyonu ve iade süreci anlatıldı. Müşteri pilot dönem istiyor.",
            Location: "Çevrim içi", People: ["elif", "buse.kara@anadoluelektronik.demo"]),
        new("can", "Call", "Lezzet Süt – ilk görüşme", "Done", -7, 10, 25, null, null, null, "lezzet",
            "Dağıtım noktaları ve mevcut taşıyıcı sorunları dinlendi; frigorifik araç ihtiyacı net.", "Reached"),
        new("can", "Call", "Baysal Makina – fuar sonrası arama", "Done", -20, 14, 15, null, null, null, "baysal",
            "Almanya sevkiyat sıklığı ve teslim şekli (DAP) öğrenildi.", "Reached"),
        new("elif", "Call", "Moda Kapında – ihtiyaç analizi araması", "Done", -3, 11, 30, null, null, null, "moda",
            "Günlük sipariş adedi ve iade oranı alındı; depo ziyareti önerildi.", "Reached"),
        new("elif", "Meeting", "Sağlıkpark Ecza Deposu teknik şartname görüşmesi", "Done", -5, 15, 60, null, null, null, "saglikpark",
            "GDP gereklilikleri ve sıcaklık haritalama raporu üzerinden geçildi.", Location: "Çevrim içi", People: ["burak"]),
        new("can", "Call", "Polikim – sözleşme bitiş tarihi sorgusu", "Done", -18, 16, 10, null, null, null, "polikim",
            "Mevcut sözleşme Mart sonunda bitiyor; Ocak ayında yeniden görüşülecek.", "Reached"),
        new("can", "Call", "Tekno Döküm – sevkiyat şefine ulaşma denemesi", "Done", -2, 9, 5, null, null, null, "tekno",
            "Telefon açılmadı; sesli mesaj bırakıldı.", "NoAnswer"),
        new("ayse", "Meeting", "Kuzey Mobilya fiyat pazarlığı", "Done", -8, 11, 45, KuzeyMobilya, "nihan.ozer@kuzeymobilya.demo", "kuzey-dagitim", null,
            "Rakip teklifin %8 düşük olduğu belirtildi; montajlı teslimat farkı anlatıldı.", Location: "Çevrim içi"),
        new("can", "Task", "Marmara Otomotiv konteyner dolum maliyet çalışması", "Done", -50, 17, 0, MarmaraOtomotiv, null, "marmara-konteyner", null,
            "İşçilik, lashing malzemesi ve forklift saatleri hesaplandı; kârlılık %19."),
        new("can", "Note", "Ege Tekstil numune gönderileri – teslimat notları", "Done", -11, 12, 0, EgeTekstil, "derya.koc@egetekstil.demo", "ege-numune", null,
            "Showroom teslimleri 10:00'dan önce istenir; alıcı ofislerinde imza zorunlu."),
        new("ayse", "Visit", "Toroslar Tarım paketleme tesisi ziyareti", "Done", -13, 10, 150, ToroslarTarim, "hasan.yildirim@toroslartarim.demo", "toroslar-frigo", null,
            "Yükleme rampası ve ön soğutma odası görüldü; günlük 10 araca kadar yükleme yapılabiliyor.", Location: "Toroslar Tarım, Mersin", People: ["can"]),
        new("can", "Call", "Delta Yapı – şantiye takvimi teyidi", "Done", -16, 10, 15, DeltaYapi, "kerem.polat@deltayapi.demo", "delta-antrepo", null,
            "İlk konteynerin Ocak ortasında gelmesi bekleniyor.", "Reached"),

        // Planlananlar
        new("ayse", "Meeting", "Anka Gıda – revize teklif sunumu", "Planned", 3, 11, 60, AnkaGida, "selin.aydin@ankagida.demo", "anka-sozlesme", null,
            "Hacim taahhütlü fiyat tablosu ve sıcaklık raporlama portalı sunulacak.", Priority: "High",
            Location: "Anka Gıda Tuzla tesisi", People: ["can", "okan.tuncer@ankagida.demo"]),
        new("can", "Call", "Ege Tekstil – teklif geri bildirimi", "Planned", 2, 14, 0, EgeTekstil, "derya.koc@egetekstil.demo", "ege-ihracat", null,
            "Transit süreleri ve gümrükleme kalemi hakkında geri bildirim alınacak."),
        new("ayse", "Meeting", "Marmara Otomotiv – teklif sunum toplantısı", "Planned", 6, 10, 90, MarmaraOtomotiv, "tolga.erdem@marmaraotomotiv.demo", "marmara-jit", null,
            "Onaylanan teklif ve ara depo yerleşim planı sunulacak.", Location: "Marmara Otomotiv Nilüfer Fabrika",
            People: ["burak", "tolga.erdem@marmaraotomotiv.demo", "gizem.aksoy@marmaraotomotiv.demo"]),
        new("elif", "Visit", "Sağlıkpark – soğuk oda ziyareti (müşteri depoya geliyor)", "Planned", 8, 14, 90, null, null, null, "saglikpark",
            "Soğuk oda, jeneratör ve sıcaklık izleme sistemi gösterilecek.", Location: "Acme Lojistik Çayırova Deposu", People: ["burak"]),
        new("can", "Task", "Toroslar Tarım teklifinin tamamlanıp onaya gönderilmesi", "Planned", 1, 17, 0, ToroslarTarim, null, "toroslar-frigo", null,
            "Sigorta kalemi isteğe bağlı olarak eklenecek.", Priority: "High"),
        new("can", "Call", "Toroslar Tarım – liman elleçleme hacim bilgisi", "Planned", 6, 11, 0, ToroslarTarim, "hasan.yildirim@toroslartarim.demo", "toroslar-liman", null,
            "Haftalık konteyner adedi ve liman tercihi sorulacak."),
        new("can", "FollowUp", "Baysal Makina – fiyat çalışması takibi", "Planned", 4, 10, 0, null, null, "baysal-ihracat", null,
            "Parsiyel hacim teyidi alınıp teklif hazırlanacak."),
        new("ayse", "Task", "Yeni yıl fiyat listesi taslağının gözden geçirilmesi", "Planned", 10, 16, 0, null, null, null, null,
            "Mali İşler'in hazırladığı taslak satış ekibiyle birlikte değerlendirilecek.", People: ["deniz", "can"]),

        // Gecikenler, sürenler, engellenenler ve iptaller
        new("can", "Call", "Anadolu Elektronik – pilot dönem koşulları", "Overdue", -2, 15, 0, AnadoluElektronik, "buse.kara@anadoluelektronik.demo", "anadolu-eticaret", null,
            "Pilot dönem süresi ve asgari sipariş adedi netleştirilecek.", Priority: "High"),
        new("can", "FollowUp", "Tekno Döküm – tekrar arama", "Overdue", -1, 10, 0, null, null, null, "tekno",
            "Sevkiyat şefine yeniden ulaşılacak."),
        new("elif", "Task", "Moda Kapında için örnek fulfillment raporu hazırlama", "InProgress", 1, 12, 0, null, null, null, "moda",
            "Benzer hacimli müşterinin anonimleştirilmiş performans raporu hazırlanıyor."),
        new("ayse", "Task", "Şahin Gümrük çerçeve anlaşma taslağı", "Blocked", 12, 17, 0, SahinGumruk, null, "sahin-cerceve", null,
            "Taslak hukuk danışmanına gönderilecek.", Reason: "Müşavirliğin yeni ortaklık yapısı netleşmeden taslak hazırlanamıyor."),
        new("can", "Meeting", "Anadolu Elektronik kampanya deposu planlama toplantısı", "Cancelled", -6, 10, 60, AnadoluElektronik, "buse.kara@anadoluelektronik.demo",
            "anadolu-kampanya", null, "Ek depo alanının yerleşimi konuşulacaktı.", Location: "Çevrim içi", Reason: "Müşteri kampanyayı erteledi."),
        new("can", "Meeting", "Delta Yapı şantiye dağıtım keşfi", "Done", -9, 15, 60, DeltaYapi, "kerem.polat@deltayapi.demo", "delta-dagitim", null,
            "Müşteri toplantıya katılmadı; yeniden planlanmadı.", "NoAnswer", Location: "Delta Yapı Etimesgut Şantiyesi"),
    ];

    public Task SeedActivitiesAsync() => SeedActivitiesAsync(ActivityRows);

    private async Task SeedActivitiesAsync(ActivityRow[] rows)
    {
        foreach (ActivityRow row in rows)
        {
            DemoApi api = await As(row.Owner);
            bool timed = row.Type is "Meeting" or "Visit";
            bool done = row.Mode == "Done";
            DateTimeOffset start = At(row.Day, row.Hour);
            DateTimeOffset end = start.AddMinutes(row.Minutes);
            string? company = row.Opportunity is not null ? opportunityCompany.GetValueOrDefault(row.Opportunity) : row.Company;

            Guid id = await CreateAsync(api, "crm.activity", new JsonObject
            {
                ["type"] = row.Type,
                ["subject"] = row.Subject,
                ["notes"] = row.Notes,
                ["priority"] = row.Priority,
                ["dueAt"] = timed ? null : Stamp(start),
                ["startAt"] = timed ? Stamp(start) : null,
                ["endAt"] = timed ? Stamp(end) : null,
                ["timeZone"] = timed ? Zone : null,
                ["location"] = row.Location,
                ["onlineMeetingUrl"] = row.Location == "Çevrim içi" ? "https://toplanti.acmelojistik.example/oda/satis" : null,
                ["estimatedMinutes"] = row.Minutes > 0 ? row.Minutes : null,
                ["actualMinutes"] = done && row.Minutes > 0 ? row.Minutes : null,
                ["completedAt"] = done ? Stamp(end) : null,
                ["outcome"] = done ? row.Outcome : null,
                ["companyId"] = company is null ? null : Company(company).ToString(),
                ["contactId"] = row.Contact is null ? null : Contact(row.Contact).ToString(),
                ["opportunityId"] = row.Opportunity is null ? null : opportunities[row.Opportunity].ToString(),
                ["leadId"] = row.Lead is null ? null : leads[row.Lead].ToString(),
            });

            foreach (string person in row.People ?? [])
            {
                bool customer = person.Contains('@');
                await CreateAsync(api, "crm.activity-participant", new JsonObject
                {
                    ["activityId"] = id.ToString(),
                    ["userId"] = customer ? null : UserId(person).ToString(),
                    ["contactId"] = customer ? Contact(person).ToString() : null,
                    ["role"] = customer ? "Required" : "Optional",
                });
            }

            switch (row.Mode)
            {
                case "InProgress":
                    await ActAsync(api, "crm.activity", "activities", id, "start");
                    break;
                case "Blocked":
                    await ActAsync(api, "crm.activity", "activities", id, "block", new JsonObject { ["reason"] = row.Reason });
                    break;
                case "Cancelled":
                    await ActAsync(api, "crm.activity", "activities", id, "cancel", new JsonObject { ["reason"] = row.Reason });
                    break;
            }
        }
    }
}
