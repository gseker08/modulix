using System.Text.Json.Nodes;
using static Modulix.Api.Development.Demo.CrmDemoData;
using static Modulix.Api.Development.Demo.DemoMasterData;

namespace Modulix.Api.Development.Demo;

// Teklifler: iç onay kuralları ve vekâlet, kalemli teklifler ve yaşam döngüsünün her durumu (taslak, onayda, onaylı, değişiklik istendi,
// sunuldu, kabul, ret, iptal, revizyon, süresi doldu); müşteri belgesi, paylaşım bağlantısı ve müşteri sayfasından kabul gerçek akışla.
internal sealed partial class CrmDemoRun
{
    private const decimal EuroRate = 48.75m;

    private sealed record QuoteLineRow(string Product, decimal Quantity, string Group, decimal DiscountPercent = 0m, bool Optional = false);

    /// <summary>
    /// Teklif. <see cref="Flow"/>: Draft, Pending (onay bekliyor), ChangesRequested, Approved, Presented, Accepted, PortalAccepted, Rejected,
    /// Cancelled, Revised, Expiring (geçerliliği seed sonunda dolar). <see cref="Approvers"/> iç onayı sırayla veren üyelerdir (kurallara göre).
    /// </summary>
    private sealed record QuoteRow(
        string Owner, string Title, string Company, string Contact, string? Opportunity, string Flow, string[] Approvers, QuoteLineRow[] Lines,
        string Description, string Currency = "TRY", decimal DocumentDiscountPercent = 0m, int ValidDays = 30, string? FlowNote = null,
        string PaymentTerms = "Fatura tarihinden itibaren 30 gün vadeli, banka havalesi ile.");

    private static readonly QuoteRow[] QuoteRows =
    [
        new("can", KabulBosforAdrAntrepo, BosforKimya, "murat.sen@bosforkimya.demo", "bosfor-adr", "Accepted", ["deniz"],
            [
                new(AdrTasima, 60m, "Taşıma"), new(AntrepoPaletDepolama, 400m, "Depolama"), new(AntrepoGirisBeyannamesi, 24m, "Gümrük"),
                new(PaletElleclemeGirisCikis, 800m, "Depolama"),
            ],
            "Yıllık 60 ADR'li sefer, antrepoda 400 palet depolama ve antrepo beyannameleri.", DocumentDiscountPercent: 3m,
            FlowNote: "Müşteri teklifi e-postayla onayladı; sözleşme imzaya gönderildi.", PaymentTerms: "Fatura tarihinden itibaren 45 gün vadeli."),
        new("can", KabulEgeTekstilNumune, EgeTekstil, "derya.koc@egetekstil.demo", "ege-numune", "PortalAccepted", [],
            [new(SehirIciDagitim, 600m, "Taşıma"), new(SiparisToplamaPaketleme, 3_000m, "Paketleme")],
            "İstanbul içi günlük numune teslimatı ve paketleme; yıllık 600 teslimat noktası."),
        new("can", KabulMarmaraKonteyner, MarmaraOtomotiv, "tolga.erdem@marmaraotomotiv.demo", "marmara-konteyner", "Accepted", [],
            [new(KonteynerBosaltmaDolum, 240m, "Elleçleme", 5m), new(ForkliftOperator, 120m, "Elleçleme")],
            "Gebze ara deposunda yıllık 240 ihracat konteyneri dolumu, lashing ve forklift desteği.",
            FlowNote: "Satın alma siparişi alındı (PO 4500128734)."),
        new("can", SunulmusAnkaSogukZincir, AnkaGida, "selin.aydin@ankagida.demo", "anka-sozlesme", "Presented", ["ayse", "deniz"],
            [
                new(FrigorifikTasima, 260m, "Taşıma", 12m), new(SogukHavaPaletDepolama, 300m, "Depolama"),
                new(PaletElleclemeGirisCikis, 2_400m, "Depolama"),
            ],
            "2027 yılı frigorifik dağıtım (haftalık 5 sefer), Tuzla'da 300 palet soğuk depolama ve elleçleme.",
            FlowNote: "Hacim taahhüdü karşılığı %12 sefer indirimi uygundur."),
        new("can", "Anadolu Elektronik – e-ticaret fulfillment teklifi", AnadoluElektronik, "buse.kara@anadoluelektronik.demo", "anadolu-eticaret", "Pending", [],
            [new(ETicaretFulfillmentPaketi, 6_000m, "Fulfillment"), new(SerbestDepoPaletDepolama, 350m, "Depolama")],
            "Aylık 6.000 sipariş için fulfillment paketi ve 350 palet stok alanı."),
        new("ayse", "Marmara Otomotiv – JIT milkrun ve ara depo teklifi", MarmaraOtomotiv, "tolga.erdem@marmaraotomotiv.demo", "marmara-jit", "Approved", ["deniz"],
            [new(YurtIciKompleArac, 180m, "Taşıma"), new(KapaliAlanTahsisi, 1_200m, "Depolama")],
            "Bursa–Gebze günlük milkrun (yıllık 180 sefer) ve Gebze'de 1.200 m² ara depo.", FlowNote: "Kârlılık hedefin üzerinde; onaylandı."),
        new("can", "Toroslar Tarım – narenciye sezonu frigo sevkiyat teklifi", ToroslarTarim, "hasan.yildirim@toroslartarim.demo", "toroslar-frigo", "Draft", [],
            [new(FrigorifikTasima, 40m, "Taşıma"), new(TasimaSigortasi, 40m, "Sigorta", Optional: true)],
            "Aralık–Mart sezonunda Mersin çıkışlı 40 frigorifik sefer; emtia sigortası isteğe bağlı."),
        new("can", "Kuzey Mobilya – bölgesel dağıtım teklifi", KuzeyMobilya, "nihan.ozer@kuzeymobilya.demo", "kuzey-dagitim", "Rejected", [],
            [new(YurtIciParsiyel, 900m, "Taşıma"), new(SehirIciDagitim, 800m, "Taşıma")],
            "İç Anadolu bayilerine yıllık 900 palet parsiyel sevkiyat ve 800 mağaza teslimatı.",
            FlowNote: "Müşteri fiyatı %8 daha düşük olan rakip teklifi seçti."),
        new("can", SunulmusEgeTekstilIhracat, EgeTekstil, "derya.koc@egetekstil.demo", "ege-ihracat", "Presented", ["ayse"],
            [new(UluslararasiKompleTir, 96m, "Taşıma"), new(IhracatBeyannamesi, 96m, "Gümrük"), new(TasimaSigortasi, 96m, "Sigorta")],
            "2027 sezonu Almanya/Hollanda hattında 96 komple tır, ihracat beyannamesi ve CMR sigortası.", Currency: "EUR", ValidDays: 4,
            FlowNote: "Kur riski müşteride; EUR fiyat uygundur.", PaymentTerms: "Boşaltma tarihinden itibaren 30 gün, EUR havale."),
        new("can", "Delta Yapı – şantiye malzemesi antrepo depolama teklifi", DeltaYapi, "kerem.polat@deltayapi.demo", "delta-antrepo", "Revised", [],
            [new(AntrepoPaletDepolama, 250m, "Depolama"), new(AntrepoGirisBeyannamesi, 6m, "Gümrük"), new(PaletElleclemeGirisCikis, 500m, "Depolama")],
            "İthal seramik için 250 palet antrepo alanı, giriş beyannameleri ve elleçleme.",
            FlowNote: "Müşteri palet adedini 250'den 400'e çıkardı."),
        new("can", "Anadolu Elektronik – kampanya dönemi ek depo teklifi", AnadoluElektronik, "buse.kara@anadoluelektronik.demo", "anadolu-kampanya", "Cancelled", [],
            [new(SerbestDepoPaletDepolama, 1_500m, "Depolama"), new(PaletElleclemeGirisCikis, 1_000m, "Depolama")],
            "Üç ay süreyle 500 palet ek alan (1.500 palet/ay) ve giriş-çıkış elleçleme.",
            FlowNote: "Müşteri kampanyayı erteledi; ihtiyaç ortadan kalktı."),
        new("can", "Anka Gıda – Tuzla deposu forklift ve elleçleme ek hizmet teklifi", AnkaGida, "okan.tuncer@ankagida.demo", null, "ChangesRequested", ["ayse"],
            [new(ForkliftOperator, 400m, "Elleçleme", 15m), new(PaletElleclemeGirisCikis, 3_000m, "Elleçleme", 15m)],
            "Tuzla soğuk hava deposunda ek vardiya için operatörlü forklift ve palet elleçleme.",
            FlowNote: "İndirim %10'u geçmesin; forklift saat ücreti liste fiyatında kalsın."),
        new("can", "Bosfor Kimya – ithalat gümrükleme hizmet teklifi", BosforKimya, "murat.sen@bosforkimya.demo", "bosfor-gumruk", "Expiring", [],
            [new(IthalatBeyannamesi, 120m, "Gümrük"), new(GumrukDanismanligi, 20m, "Gümrük")],
            "Yıllık 120 ithalat beyannamesi ve 20 saat mevzuat danışmanlığı."),
    ];

    /// <summary>Geçerliliği seed sonunda dolacak teklifin bitiş anı; süre dolumu işi bundan sonra çalıştırılır.</summary>
    private DateTimeOffset expiringQuoteValidUntil = DateTimeOffset.MinValue;

    private readonly Dictionary<string, Guid> quotes = new(StringComparer.Ordinal);

    public async Task SeedQuotesAsync()
    {
        await SeedApprovalRulesAsync();

        foreach (QuoteRow row in QuoteRows)
        {
            DemoApi api = await As(row.Owner);
            Guid id = await CreateQuoteAsync(api, row);
            quotes[row.Title] = id;
            await RunQuoteFlowAsync(api, id, row);
        }

        await SeedQuoteFollowUpsAsync();
    }

    private async Task SeedApprovalRulesAsync()
    {
        DemoApi api = await As("ayse");
        JsonObject[] rules =
        [
            new()
            {
                ["name"] = "Yüksek indirim (%10 ve üzeri)", ["description"] = "Toplam indirimi %10'u bulan teklifleri Genel Müdür onaylar.",
                ["priority"] = 10, ["step"] = 1, ["minDiscountPercent"] = 10m, ["approverId"] = UserId("ayse").ToString(),
            },
            new()
            {
                ["name"] = "Yüksek tutar (2.000.000 TRY ve üzeri)", ["description"] = "Genel toplamı 2 milyon TL'yi bulan teklifleri Mali İşler onaylar.",
                ["priority"] = 20, ["step"] = 2, ["currency"] = "TRY", ["minGrossTotal"] = 2_000_000m, ["approverId"] = UserId("deniz").ToString(),
            },
            new()
            {
                ["name"] = "Dövizli teklif (100.000 EUR ve üzeri)", ["description"] = "Yüksek tutarlı EUR tekliflerini Genel Müdür onaylar.",
                ["priority"] = 30, ["step"] = 1, ["currency"] = "EUR", ["minGrossTotal"] = 100_000m, ["approverId"] = UserId("ayse").ToString(),
            },
            new()
            {
                ["name"] = "USD teklifleri (pasif)", ["description"] = "USD ile teklif verilmeye başlandığında etkinleştirilecek.",
                ["priority"] = 40, ["step"] = 1, ["currency"] = "USD", ["minGrossTotal"] = 100_000m, ["approverId"] = UserId("ayse").ToString(),
                ["isActive"] = false,
            },
        ];
        foreach (JsonObject rule in rules)
        {
            await CreateAsync(api, "crm.quote-approval-rule", rule);
        }

        // Vekâlet: Genel Müdür yıllık izindeyken onaylarını Mali İşler verir; geçmişte bir vekâlet de tamamlanmıştır.
        await CreateAsync(api, "crm.quote-approval-delegation", new JsonObject
        {
            ["fromUserId"] = UserId("ayse").ToString(), ["toUserId"] = UserId("deniz").ToString(),
            ["startsAt"] = Stamp(At(12, 0)), ["endsAt"] = Stamp(At(19, 23, 59)), ["note"] = "Yıllık izin süresince teklif onayları Mali İşler'de.",
        });
        await CreateAsync(await As("deniz"), "crm.quote-approval-delegation", new JsonObject
        {
            ["fromUserId"] = UserId("deniz").ToString(), ["toUserId"] = UserId("ayse").ToString(),
            ["startsAt"] = Stamp(At(-40, 0)), ["endsAt"] = Stamp(At(-33, 23, 59)), ["note"] = "Bağımsız denetim haftası; onaylar Genel Müdür'de.",
        });
    }

    private async Task<Guid> CreateQuoteAsync(DemoApi api, QuoteRow row)
    {
        bool euro = row.Currency == "EUR";
        Guid id = await CreateAsync(api, "crm.quote", new JsonObject
        {
            ["title"] = row.Title,
            ["description"] = row.Description,
            ["companyId"] = Company(row.Company).ToString(),
            ["contactId"] = Contact(row.Contact).ToString(),
            ["opportunityId"] = row.Opportunity is null ? null : opportunities[row.Opportunity].ToString(),
            ["priceListId"] = euro ? priceLists[AvrupaTasimaTarifesi].ToString() : null,
            ["issueDate"] = Day(Today),
            ["validUntil"] = Stamp(At(row.ValidDays, 23, 59)),
            ["currency"] = row.Currency,
            ["reportingCurrency"] = euro ? "TRY" : null,
            ["exchangeRate"] = euro ? EuroRate : null,
            ["exchangeRateDate"] = euro ? Day(Today) : null,
            ["documentDiscountKind"] = row.DocumentDiscountPercent > 0m ? "Percent" : null,
            ["documentDiscountValue"] = row.DocumentDiscountPercent > 0m ? row.DocumentDiscountPercent : null,
            ["paymentTerms"] = row.PaymentTerms,
            ["deliveryTerms"] = "Hizmet, sözleşme imzasını izleyen 10 iş günü içinde başlar. Yükleme ve boşaltma süreleri 4'er saattir.",
            ["commercialTerms"] = "Fiyatlara KDV dahil değildir. Akaryakıt fiyat farkı aylık olarak yansıtılır. Bekleme ücretleri ayrıca faturalanır.",
            ["internalNotes"] = "Maliyetler güncel tedarikçi fiyatlarıyla hesaplandı.",
        });

        foreach (QuoteLineRow line in row.Lines)
        {
            ProductRow product = ProductRows.First(p => p.Code == line.Product);
            await CreateAsync(api, "crm.quote-line", new JsonObject
            {
                ["quoteId"] = id.ToString(),
                ["productId"] = Product(line.Product).ToString(),
                ["kind"] = product.Kind,
                ["quantity"] = line.Quantity,
                ["unitId"] = units[product.Unit].ToString(),
                ["groupName"] = line.Group,
                ["discountKind"] = line.DiscountPercent > 0m ? "Percent" : null,
                ["discountValue"] = line.DiscountPercent > 0m ? line.DiscountPercent : null,
                ["role"] = line.Optional ? "Optional" : null,
                ["unitCost"] = euro || product.Cost is null ? null : product.Cost,
            });
        }

        return id;
    }

    private async Task RunQuoteFlowAsync(DemoApi api, Guid id, QuoteRow row)
    {
        Task<JsonNode?> Act(DemoApi actor, string action, string? reason = null) =>
            ActAsync(actor, "crm.quote", "quotes", id, action, new JsonObject { ["reason"] = reason });

        if (row.Flow == "Draft")
        {
            return;
        }

        // İç onay: gönderen teklifin sahibidir; onaylayanlar kurallardaki adlı kişilerdir (kimse kendi teklifini onaylamaz).
        if (row.Flow == "Pending" || row.Approvers.Length > 0)
        {
            await Act(api, "submit-for-approval");
            if (row.Flow == "Pending")
            {
                return;
            }

            if (row.Flow == "ChangesRequested")
            {
                await Act(await As(row.Approvers[0]), "request-changes", row.FlowNote);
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

        if (row.Flow == "Expiring")
        {
            // Geçerlilik birkaç saniye sonrasına çekilir: teklif sunulur, seed sonunda süre dolumu işi onu "süresi doldu" yapar.
            expiringQuoteValidUntil = DateTimeOffset.UtcNow.AddSeconds(8);
            await api.UpdateRecordAsync("crm.quote", id, new JsonObject { ["validUntil"] = Stamp(expiringQuoteValidUntil) }, ct);
        }

        await Act(api, "present");
        string contactName = ContactName(row.Contact);

        switch (row.Flow)
        {
            case "Presented":
                JsonNode? link = await ShareAsync(api, id, contactName, row.Contact);
                await api.PostAsync($"/api/public/quotes/{context.Tenant.Slug}/view", new JsonObject { ["token"] = link!["token"]!.GetValue<string>() }, ct);
                if (row.Opportunity == "anka-sozlesme")
                {
                    // İlk bağlantı yanlış kişiye gitmişti: iptal edilip yenisi açıldı; teklif fırsatın esas teklifi yapıldı.
                    JsonNode? wrong = await ShareAsync(api, id, "Okan Tuncer", "okan.tuncer@ankagida.demo");
                    await api.PostAsync($"/api/crm/quotes/{id}/share-links/{wrong!["link"]!["id"]!.GetValue<Guid>()}/revoke",
                        new JsonObject { ["reason"] = "Bağlantı yanlış kişiye gönderildi; satın alma müdürüne yenisi iletildi." }, ct);
                    Guid opportunityId = opportunities[row.Opportunity];
                    await api.PostAsync($"/api/crm/opportunities/{opportunityId}/primary-quote", new JsonObject
                    {
                        ["version"] = await VersionAsync(api, "crm.opportunity", opportunityId), ["quoteId"] = id.ToString(),
                    }, ct);
                }

                break;

            case "Accepted":
                await Act(api, "record-accepted", row.FlowNote);
                await WinFromQuoteAsync(api, row, id);
                break;

            case "PortalAccepted":
                // Müşteri paylaşım bağlantısındaki sayfadan belgeyi görür ve kabul eder.
                JsonNode? shared = await ShareAsync(api, id, contactName, row.Contact);
                string token = shared!["token"]!.GetValue<string>();
                JsonNode? view = await api.PostAsync($"/api/public/quotes/{context.Tenant.Slug}/view", new JsonObject { ["token"] = token }, ct);
                await api.PostAsync($"/api/public/quotes/{context.Tenant.Slug}/decision", new JsonObject
                {
                    ["token"] = token, ["decision"] = "accept", ["signerName"] = contactName, ["signerEmail"] = row.Contact,
                    ["signerTitle"] = "Dış Ticaret Müdürü", ["confirmTerms"] = true,
                    ["documentSha256"] = view!["documentSha256"]!.GetValue<string>(),
                }, ct);
                await WinFromQuoteAsync(api, row, id);
                break;

            case "Rejected":
                await Act(api, "record-rejected", row.FlowNote);
                await ActAsync(await As("ayse"), "crm.opportunity", "opportunities", opportunities[row.Opportunity!], "lose", new JsonObject
                {
                    ["reason"] = "Competitor", ["note"] = row.FlowNote, ["winningCompetitorId"] = competitors["kuzey:hizir"].ToString(),
                    ["recontactDate"] = Day(Today.AddMonths(9)),
                });
                break;

            case "Cancelled":
                await Act(api, "cancel", row.FlowNote);
                await ActAsync(api, "crm.opportunity", "opportunities", opportunities[row.Opportunity!], "cancel", new JsonObject { ["reason"] = row.FlowNote });
                break;

            case "Revised":
                // Sunulan sürümün yerine yeni revizyon açılır; taslak revizyonda palet adedi güncellenir.
                JsonNode? revision = await api.PostAsync($"/api/crm/quotes/{id}/revise", new JsonObject { ["reason"] = row.FlowNote }, ct);
                Guid revisionId = revision!["id"]!.GetValue<Guid>();
                foreach (JsonNode? line in await ListAsync(api, "crm.quote-line", $"quoteId={revisionId}"))
                {
                    if (line!["values"]!["productCode"]?.GetValue<string>() == AntrepoPaletDepolama)
                    {
                        await api.UpdateRecordAsync("crm.quote-line", line["id"]!.GetValue<Guid>(), new JsonObject { ["quantity"] = 400m }, ct);
                    }
                }

                break;
        }
    }

    private Task<JsonNode?> ShareAsync(DemoApi api, Guid quoteId, string recipientName, string recipientEmail) =>
        api.PostAsync($"/api/crm/quotes/{quoteId}/share-links", new JsonObject
        {
            ["validDays"] = 14, ["recipientName"] = recipientName, ["recipientEmail"] = recipientEmail, ["sendEmail"] = false,
        }, ct);

    /// <summary>Kabul edilen teklifin fırsatı, teklifin net toplamıyla kazanıldı olarak kapatılır.</summary>
    private async Task WinFromQuoteAsync(DemoApi api, QuoteRow row, Guid quoteId)
    {
        JsonNode? quote = await api.GetAsync($"/api/records/crm.quote/{quoteId}", ct);
        decimal net = quote!["values"]!["netTotal"]!.GetValue<decimal>();
        await WinAsync(api, row.Opportunity!, Today, net, "Teklif müşteri tarafından kabul edildi.");
    }

    private static string ContactName(string email)
    {
        DemoPerson person = Acme.SelectMany(c => c.People).First(p => p.Email == email);
        return $"{person.FirstName} {person.LastName}";
    }

    /// <summary>Müşteride bekleyen tekliflere bağlı takip aktiviteleri (aktivite–teklif bağlantısıyla).</summary>
    private async Task SeedQuoteFollowUpsAsync()
    {
        (string Quote, string Company, string Contact, string Opportunity, string Subject, int Day)[] followUps =
        [
            (SunulmusAnkaSogukZincir, AnkaGida, "selin.aydin@ankagida.demo", "anka-sozlesme", "Anka Gıda – sunulan teklif hakkında geri dönüş araması", 2),
            (SunulmusEgeTekstilIhracat, EgeTekstil, "derya.koc@egetekstil.demo", "ege-ihracat", "Ege Tekstil – teklif geçerliliği dolmadan karar takibi", 1),
        ];
        DemoApi api = await As("can");
        foreach ((string quote, string company, string contact, string opportunity, string subject, int day) in followUps)
        {
            Guid activityId = await CreateAsync(api, "crm.activity", new JsonObject
            {
                ["type"] = "FollowUp", ["subject"] = subject, ["dueAt"] = Stamp(At(day, 10)), ["priority"] = "High",
                ["companyId"] = Company(company).ToString(), ["contactId"] = Contact(contact).ToString(),
                ["opportunityId"] = opportunities[opportunity].ToString(),
                ["notes"] = "Müşteri paylaşım bağlantısından teklifi görüntüledi; soruları varsa yanıtlanacak.",
            });
            await CreateAsync(api, "crm.activity-link", new JsonObject
            {
                ["activityId"] = activityId.ToString(), ["entityKey"] = "crm.quote", ["recordId"] = quotes[quote].ToString(),
            });
        }
    }

    /// <summary>Teklifi süresi dolan fırsat, süre dolumundan sonra bütçe gerekçesiyle kaybedildi olarak kapatılır.</summary>
    private async Task CloseExpiredQuoteOpportunityAsync() =>
        await ActAsync(await As("can"), "crm.opportunity", "opportunities", opportunities["bosfor-gumruk"], "lose", new JsonObject
        {
            ["reason"] = "Budget", ["note"] = "Müşteri bu yıl için bütçe ayıramadı; teklif yanıtsız kaldı ve süresi doldu.",
            ["recontactDate"] = Day(Today.AddMonths(4)), ["createFollowUp"] = true,
        });
}
