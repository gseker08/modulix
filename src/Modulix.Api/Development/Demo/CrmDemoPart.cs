using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modulix.Api.Jobs;
using Modulix.Shared.Crm;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// CRM demo verisinin diğer bölümlerin (sipariş, sözleşme, pazarlama, destek) adıyla başvurduğu sabitleri: ürün kodları, fiyat listesi
/// adları ve kabul edilmiş tekliflerin başlıkları. Kayıtlara <c>context.Api.RequireRecordAsync("crm.product", kod)</c> gibi ulaşılır.
/// </summary>
public static class CrmDemoData
{
    // Ürün/hizmet kodları (crm.product; aramada kod kullanılır).
    public const string YurtIciKompleArac = "TS-YI-FTL";
    public const string YurtIciParsiyel = "TS-YI-LTL";
    public const string FrigorifikTasima = "TS-YI-FRG";
    public const string AdrTasima = "TS-YI-ADR";
    public const string SehirIciDagitim = "TS-YI-DGT";
    public const string UluslararasiKompleTir = "TS-UA-FTL";
    public const string UluslararasiParsiyel = "TS-UA-LTL";
    public const string AntrepoPaletDepolama = "DP-ANT-PLT";
    public const string SerbestDepoPaletDepolama = "DP-SRB-PLT";
    public const string SogukHavaPaletDepolama = "DP-SGK-PLT";
    public const string KapaliAlanTahsisi = "DP-M2-KIRA";
    public const string PaletElleclemeGirisCikis = "EL-PLT-GC";
    public const string KonteynerBosaltmaDolum = "EL-KNT-BSL";
    public const string Etiketleme = "EL-ETK";
    public const string SiparisToplamaPaketleme = "EL-PKT";
    public const string IthalatBeyannamesi = "GM-ITH-BYN";
    public const string IhracatBeyannamesi = "GM-IHR-BYN";
    public const string AntrepoGirisBeyannamesi = "GM-ANT-BYN";
    public const string GumrukDanismanligi = "GM-DNS";
    public const string TasimaSigortasi = "KD-SGR";
    public const string ForkliftOperator = "KD-FOR";
    public const string T1Kapama = "MS-T1";
    public const string ArdiyeMasrafi = "MS-ARDY";
    public const string DamgaVergisiHarclar = "MS-DMG";
    public const string EuroPalet = "AM-PLT";
    public const string StrecFilm = "AM-STR";
    public const string AntrepoTamHizmetPaketi = "PK-ANT-TAM";
    public const string ETicaretFulfillmentPaketi = "PK-ETC";

    // Fiyat listesi adları (crm.price-list).
    public const string StandartFiyatListesi = "Standart Fiyat Listesi (TRY)";
    public const string AvrupaTasimaTarifesi = "Avrupa Taşıma Tarifesi (EUR)";
    public const string AnkaGidaOzelFiyatListesi = "Anka Gıda Özel Fiyat Listesi";
    public const string ETicaretSegmentFiyatlari = "E-Ticaret Segment Fiyatları";
    public const string GelecekYilFiyatListesi = "Gelecek Yıl Standart Fiyat Listesi (Taslak)";
    public const string OncekiYilFiyatListesi = "Önceki Yıl Standart Fiyat Listesi (Arşiv)";

    // Kabul edilmiş tekliflerin başlıkları (crm.quote; numara serisi TK-yıl-sıra olduğundan aramada başlık kullanılır).
    public const string KabulBosforAdrAntrepo = "Bosfor Kimya – ADR taşıma ve antrepo hizmet teklifi";
    public const string KabulEgeTekstilNumune = "Ege Tekstil – numune ekspres gönderileri teklifi";
    public const string KabulMarmaraKonteyner = "Marmara Otomotiv – ihracat konteyner dolum hizmeti teklifi";

    // Müşteride bekleyen (sunulmuş) teklifler.
    public const string SunulmusAnkaSogukZincir = "Anka Gıda – 2027 soğuk zincir dağıtım teklifi";
    public const string SunulmusEgeTekstilIhracat = "Ege Tekstil – Almanya/Hollanda ihracat taşıma teklifi";
}

/// <summary>
/// CRM örnek verisi (Acme Lojistik): hizmet ağırlıklı katalog ve fiyatlandırma, müşteri adayları, fırsatlar, aktiviteler, teklifler
/// (onay, sunum, paylaşım, kabul/ret, süre dolumu) ve satış planlama. Her şey gerçek uçlardan, işi yapan üyenin oturumuyla yazılır.
/// Petrokimya profilinde (Boyss Petrokimya) aynı akış o firmanın verisiyle çalışır: ambalaj birimli birim grupları, kimyasal hammadde
/// kataloğu, formülasyon paketleri, ilişkili ürünler, indirim listeli fiyat listeleri ve USD ağırlıklı satış kayıtları
/// (<c>CrmDemoPart.Boyss.*.cs</c>).
/// </summary>
public sealed class CrmDemoPart : IDemoSeedPart
{
    public string Name => "CRM (katalog, müşteri adayları, fırsatlar, teklifler, satış planlama)";

    public string? ModuleKey => "crm";

    public int Order => 20;

    public bool AppliesTo(DemoSeedContext context) => true;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync("crm.product", cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        CrmDemoRun run = new(context, cancellationToken);
        await run.LoadMasterDataAsync();
        if (context.Profile == DemoProfiles.Petrochemical)
        {
            await run.SeedBoyssSettingsAsync();
            await run.SeedBoyssCatalogAsync();
            await run.SeedBoyssPricingAsync();
            await run.SeedBoyssDirectoryAsync();
            await run.SeedBoyssSegmentationAsync();
            await run.SeedBoyssLeadsAsync();
            await run.SeedBoyssOpportunitiesAsync();
            await run.SeedBoyssActivitiesAsync();
            await run.SeedBoyssQuotesAsync();
            await run.SeedBoyssPlanningAsync();
            await run.RunBoyssJobsAsync();
            return;
        }

        await run.SeedSettingsAsync();
        await run.SeedCatalogAsync();
        await run.SeedPricingAsync();
        await run.SeedDirectoryAsync();
        await run.SeedSegmentationAsync();
        await run.SeedLeadsAsync();
        await run.SeedOpportunitiesAsync();
        await run.SeedActivitiesAsync();
        await run.SeedQuotesAsync();
        await run.SeedPlanningAsync();
        await run.RunJobsAsync();
    }
}

/// <summary>Tek bir seed çalıştırmasının durumu (kimlik sözlükleri) ve ortak yardımcıları; bölümler aynı sınıfın parçalarıdır.</summary>
internal sealed partial class CrmDemoRun(DemoSeedContext context, CancellationToken ct)
{
    private const string Zone = "Europe/Istanbul";

    private readonly Dictionary<string, Guid> companies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> contacts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Guid> units = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> products = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> priceLists = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> leads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> opportunities = new(StringComparer.Ordinal);

    private DateOnly Today => context.Today;

    /// <summary>Ana veri bölümünün oluşturduğu firma ve kişilerin kimlikleri (firma adına, kişi e-postasına göre).</summary>
    public async Task LoadMasterDataAsync()
    {
        // Acme listesi Beta'da da yazılıdır (Beta kendi müşterilerine ek olarak onu alır); petrokimya profilinin listesi kendisinindir.
        foreach (DemoCompany company in context.Profile == DemoProfiles.Petrochemical ? DemoMasterData.For(context.Tenant.Slug) : DemoMasterData.Acme)
        {
            companies[company.Name] = await context.Api.RequireRecordAsync("crm.company", company.Name, ct);
        }

        JsonNode? page = await context.Api.GetAsync("/api/records/crm.contact?pageSize=200", ct);
        foreach (JsonNode? item in page!["items"]!.AsArray())
        {
            if (item!["values"]!["email"]?.GetValue<string>() is { Length: > 0 } email)
            {
                contacts[email] = item["id"]!.GetValue<Guid>();
            }
        }
    }

    /// <summary>Teklif belgesi ve hatırlatma ayarları: belgede satıcı bilgisi görünsün, süresi dolan teklif için hatırlatma açılsın.</summary>
    public async Task SeedSettingsAsync()
    {
        (string Key, string Value)[] settings =
        [
            ("crm.quote.seller-details", "Acme Lojistik A.Ş. · Şekerpınar Mah. Lojistik Cad. No: 12, Çayırova / Kocaeli · 0262 555 00 00 · Çayırova V.D."),
            ("crm.quote.footer-note", "Fiyatlara KDV dahil değildir. Akaryakıt fiyat farkı sözleşme koşullarına göre yansıtılır."),
            ("crm.quote.expiry-reminder-days", "5"),
            ("crm.quote.follow-up-days", "3"),
        ];
        JsonObject values = [];
        foreach ((string key, string value) in settings)
        {
            values[key] = new JsonObject { ["value"] = value, ["version"] = 0 };
        }

        await context.Api.PutAsync("/api/settings", new JsonObject { ["values"] = values }, ct);
    }

    /// <summary>Arka plan işleri (zamanlayıcı seed sırasında kapalıdır): süresi dolan teklifi kapatır ve hatırlatma açar, müşteri adayı puanlarını hesaplar.</summary>
    public async Task RunJobsAsync()
    {
        // Süresi dolacak teklifin geçerliliği birkaç saniye sonrasına ayarlandı; işten önce o anın geçmesi beklenir.
        TimeSpan wait = expiringQuoteValidUntil - DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1);
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, ct);
        }

        ModuleJobRunner runner = context.Services.GetRequiredService<ModuleJobRunner>();
        await runner.RunTenantAsync("crm.quote-expiry", context.Tenant.Id, ct);
        await runner.RunTenantAsync("crm.lead-scoring", context.Tenant.Id, ct);
        await CloseExpiredQuoteOpportunityAsync();
    }

    // ---- teklif iç onayı

    /// <summary>
    /// Teklifi gerekiyorsa iç onaya gönderir ve <paramref name="flow"/> sonucuna götürür. Onay gereği ve adımlar sunucudan okunur: hacim
    /// indirimi satıra yansıdığı için satırda onaylayan yazmayan bir teklif de kural eşiğini aşabilir. Onaya gönderilmediyse false döner.
    /// </summary>
    private async Task<bool> RunQuoteApprovalAsync(DemoApi owner, Guid id, string ownerKey, string flow, string[] approvers, string? note)
    {
        QuoteApprovalRequirementDto requirement = await ApprovalRequirementAsync(owner, id);
        if (flow != "Pending" && approvers.Length == 0 && !requirement.Required)
        {
            return false;
        }

        await ActAsync(owner, "crm.quote", "quotes", id, "submit-for-approval", new JsonObject());
        if (flow == "Pending")
        {
            return true;
        }

        // Onay gerekmiyor ama satırda onaylayan yazıyorsa onaylar sırayla verilir.
        if (!requirement.Required)
        {
            foreach (string approver in approvers)
            {
                await DecideAsync(approver, flow == "ChangesRequested" ? "request-changes" : "approve",
                    flow == "ChangesRequested" || approver == approvers[^1] ? note : null);
                if (flow == "ChangesRequested")
                {
                    break;
                }
            }

            return true;
        }

        // Adımlar sırasıyla, her biri adlı onaylayanıyla geçilir; not son onaya (ya da değişiklik talebine) yazılır.
        requirement = await ApprovalRequirementAsync(owner, id);
        QuoteApprovalStepDto[] open = [.. requirement.Steps.Where(s => !s.Completed).OrderBy(s => s.Step)];
        if (flow == "ChangesRequested")
        {
            await DecideAsync(StepApprover(open.FirstOrDefault(), ownerKey, approvers), "request-changes", note);
            return true;
        }

        if (open.Length == 0)
        {
            await DecideAsync(StepApprover(null, ownerKey, approvers), "approve", note);
        }

        for (int i = 0; i < open.Length; i++)
        {
            await DecideAsync(StepApprover(open[i], ownerKey, approvers), "approve", i == open.Length - 1 ? note : null);
        }

        return true;

        async Task DecideAsync(string userKey, string action, string? reason) =>
            await ActAsync(await As(userKey), "crm.quote", "quotes", id, action, new JsonObject { ["reason"] = reason });
    }

    private async Task<QuoteApprovalRequirementDto> ApprovalRequirementAsync(DemoApi api, Guid id)
    {
        JsonNode? response = await api.GetAsync($"/api/crm/quotes/{id}/approval-requirements", ct);
        return response.Deserialize<QuoteApprovalRequirementDto>(JsonSerializerOptions.Web)!;
    }

    /// <summary>
    /// Adımı verecek demo üyesi: adımın adlı onaylayanı (satırda yazanlar önce). Adsız adımda satırdaki onaylayan, o da yoksa teklifin
    /// sahibi olmayan ilk yönetici.
    /// </summary>
    private string StepApprover(QuoteApprovalStepDto? step, string ownerKey, string[] approvers)
    {
        if (step is { Approvers.Count: > 0 })
        {
            DemoUser[] named = [.. context.Users.Where(u => step.Approvers.Contains(u.UserId) && !u.Is(ownerKey))];
            DemoUser? preferred = named.FirstOrDefault(u => approvers.Any(u.Is)) ?? named.FirstOrDefault();
            return preferred?.Key
                ?? throw new DemoSeedException($"Örnek veri: teklifin {step.Step}. onay adımını verebilecek demo üyesi yok.");
        }

        return approvers.FirstOrDefault(a => !context.User(a).Is(ownerKey)) ?? context.Users.First(u => !u.Is(ownerKey)).Key;
    }

    // ---- ortak yardımcılar

    private Task<DemoApi> As(string userKey) => context.AsAsync(userKey);

    private Guid UserId(string userKey) => context.User(userKey).UserId;

    private Guid Company(string name) => companies[name];

    private Guid Contact(string email) => contacts[email];

    private Guid Product(string code) => products[code];

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Stamp(DateTimeOffset time) => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>Bugüne göre gün farkıyla, İstanbul saatiyle verilen an.</summary>
    private DateTimeOffset At(int dayOffset, int hour, int minute = 0) =>
        new(Today.AddDays(dayOffset).ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(3));

    /// <summary>Bugünden <paramref name="monthOffset"/> ay sonraki ayın son günü (dönem tahminine girecek kapanış tarihleri için).</summary>
    private DateOnly MonthEnd(int monthOffset)
    {
        DateOnly first = new DateOnly(Today.Year, Today.Month, 1).AddMonths(monthOffset);
        return first.AddMonths(1).AddDays(-1);
    }

    /// <summary>Null değerli alanları atar (boş alan hiç gönderilmez).</summary>
    private static JsonObject Clean(JsonObject values)
    {
        foreach (string key in values.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList())
        {
            values.Remove(key);
        }

        return values;
    }

    private Task<Guid> CreateAsync(DemoApi api, string entityKey, JsonObject values) => api.CreateRecordAsync(entityKey, Clean(values), ct);

    private async Task<long> VersionAsync(DemoApi api, string entityKey, Guid id)
    {
        JsonNode? record = await api.GetAsync($"/api/records/{entityKey}/{id}", ct);
        return record!["version"]!.GetValue<long>();
    }

    /// <summary>Yaşam döngüsü ucu: kaydın güncel sürümünü okur ve <c>POST /api/crm/{resource}/{id}/{action}</c> çağırır.</summary>
    private async Task<JsonNode?> ActAsync(DemoApi api, string entityKey, string resource, Guid id, string action, JsonObject? body = null)
    {
        JsonObject payload = Clean(body ?? []);
        payload["version"] = await VersionAsync(api, entityKey, id);
        return await api.PostAsync($"/api/crm/{resource}/{id}/{action}", payload, ct);
    }

    private async Task<JsonArray> ListAsync(DemoApi api, string entityKey, string query)
    {
        JsonNode? page = await api.GetAsync($"/api/records/{entityKey}?pageSize=200&{query}", ct);
        return page!["items"]!.AsArray();
    }
}
