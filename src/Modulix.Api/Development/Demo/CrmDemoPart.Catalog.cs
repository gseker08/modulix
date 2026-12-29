using System.Text.Json.Nodes;
using Modulix.Modules.Crm;
using static Modulix.Api.Development.Demo.CrmDemoData;

namespace Modulix.Api.Development.Demo;

// Ürün/hizmet kataloğu ve fiyatlandırma: birimler, kategoriler, vergi oranları, ürünler, paket bileşenleri, fiyat listeleri,
// ek ücret kuralları ve indirim politikaları.
internal sealed partial class CrmDemoRun
{
    private sealed record UnitRow(string Code, string Name, string Group, decimal Factor);

    private sealed record CategoryRow(string Name, string? Parent);

    /// <summary>Ürün kartı. <see cref="Price"/> standart TRY listesindeki fiyat, <see cref="EuroPrice"/> Avrupa tarifesindeki fiyattır (yoksa null).</summary>
    private sealed record ProductRow(
        string Code, string Name, string Kind, string Category, string Unit, string Tax, decimal? Cost, decimal Price,
        string Description, decimal? EuroPrice = null, string? Recurring = null, string Status = "Active", string? Tags = null,
        int Precision = 0, int? DurationMinutes = null, string? DeliveryMode = null, string? Brand = null, string? Barcode = null);

    private static readonly UnitRow[] Units =
    [
        new("ADET", "Adet", "count", 1m),
        new("SEFER", "Sefer", "count", 1m),
        new("PALET", "Palet", "count", 1m),
        new("KONT", "Konteyner", "count", 1m),
        new("BEYAN", "Beyanname", "count", 1m),
        new("KG", "Kilogram", "weight", 1m),
        new("TON", "Ton", "weight", 1000m),
        new("M3", "Metreküp", "volume", 1m),
        new("M2", "Metrekare", "area", 1m),
        new("SAAT", "Saat", "time", 1m),
        new("GUN", "Gün", "time", 24m),
        new("KM", "Kilometre", "length", 1m),
    ];

    private static readonly CategoryRow[] Categories =
    [
        new("Taşımacılık", null),
        new("Yurt İçi Karayolu Taşıma", "Taşımacılık"),
        new("Uluslararası Karayolu Taşıma", "Taşımacılık"),
        new("Depolama ve Antrepo", null),
        new("Antrepo Depolama", "Depolama ve Antrepo"),
        new("Serbest Depolama", "Depolama ve Antrepo"),
        new("Elleçleme", null),
        new("Gümrük Hizmetleri", null),
        new("Katma Değerli Hizmetler", null),
        new("Masraf Kalemleri", null),
        new("Ambalaj Malzemeleri", null),
        new("Hizmet Paketleri", null),
    ];

    private static readonly ProductRow[] ProductRows =
    [
        new(YurtIciKompleArac, "Yurt İçi Komple Araç Taşıma (FTL)", "Service", "Yurt İçi Karayolu Taşıma", "SEFER", "KDV20", 21_500m, 28_500m,
            "13,60 tenteli tır ile kapıdan kapıya komple araç taşıma (ortalama 600 km).", Tags: "taşıma, FTL"),
        new(YurtIciParsiyel, "Yurt İçi Parsiyel Taşıma (LTL)", "Service", "Yurt İçi Karayolu Taşıma", "PALET", "KDV20", 950m, 1_350m,
            "Palet bazlı parsiyel taşıma; aktarma merkezi üzerinden 48 saatte teslim.", Tags: "taşıma, parsiyel"),
        new(FrigorifikTasima, "Frigorifik Araç Taşıma (Soğuk Zincir)", "Service", "Yurt İçi Karayolu Taşıma", "SEFER", "KDV20", 27_000m, 36_500m,
            "+2/+8 °C ve -18 °C ısı kontrollü, kayıt cihazlı frigorifik araçla taşıma.", Tags: "taşıma, soğuk zincir"),
        new(AdrTasima, "ADR'li Tehlikeli Madde Taşıma", "Service", "Yurt İçi Karayolu Taşıma", "SEFER", "KDV20", 31_000m, 42_000m,
            "ADR belgeli araç ve SRC-5 sürücü ile tehlikeli madde taşıma.", Tags: "taşıma, ADR"),
        new(SehirIciDagitim, "Şehir İçi Dağıtım (Teslimat Noktası)", "Service", "Yurt İçi Karayolu Taşıma", "ADET", "KDV20", 310m, 450m,
            "Panelvan ve kamyonetle şehir içi adrese teslim; teslimat noktası başına.", Tags: "dağıtım"),
        new(UluslararasiKompleTir, "Uluslararası Komple Tır Taşıma (Avrupa)", "Service", "Uluslararası Karayolu Taşıma", "SEFER", "KDV0", 141_000m, 178_500m,
            "Türkiye – Batı Avrupa hattında TIR karneli komple araç ihracat/ithalat taşıması.", EuroPrice: 3_650m, Tags: "taşıma, ihracat"),
        new(UluslararasiParsiyel, "Uluslararası Parsiyel Taşıma (Avrupa)", "Service", "Uluslararası Karayolu Taşıma", "M3", "KDV0", 3_300m, 4_650m,
            "Haftalık çıkışlı Avrupa parsiyel servisi; metreküp başına.", EuroPrice: 95m, Tags: "taşıma, ihracat, parsiyel", Precision: 2),
        new(AntrepoPaletDepolama, "Antrepo Palet Depolama (Aylık)", "Service", "Antrepo Depolama", "PALET", "KDV20", 240m, 385m,
            "A tipi genel antrepoda gümrüklü palet depolama; palet/ay.", Recurring: "Monthly", Tags: "antrepo, depolama"),
        new(SerbestDepoPaletDepolama, "Serbest Depo Palet Depolama (Aylık)", "Service", "Serbest Depolama", "PALET", "KDV20", 180m, 290m,
            "Millileşmiş ürünler için raflı depoda palet depolama; palet/ay.", Recurring: "Monthly", Tags: "depolama"),
        new(SogukHavaPaletDepolama, "Soğuk Hava Deposu Palet Depolama (Aylık)", "Service", "Serbest Depolama", "PALET", "KDV20", 420m, 640m,
            "+4 °C ve -18 °C odalarda palet depolama; palet/ay.", Recurring: "Monthly", Tags: "depolama, soğuk zincir"),
        new(KapaliAlanTahsisi, "Kapalı Alan Tahsisi (m² / Ay)", "Service", "Serbest Depolama", "M2", "KDV20", 190m, 310m,
            "Müşteriye özel ayrılmış kapalı depo alanı; m²/ay.", Recurring: "Monthly", Tags: "depolama"),
        new(PaletElleclemeGirisCikis, "Palet Giriş/Çıkış Elleçleme", "Service", "Elleçleme", "PALET", "KDV20", 55m, 95m,
            "Mal kabul ya da sevkiyatta palet başına forkliftli elleçleme.", Tags: "elleçleme"),
        new(KonteynerBosaltmaDolum, "Konteyner Boşaltma / Dolum", "Service", "Elleçleme", "KONT", "KDV20", 3_100m, 4_750m,
            "20'/40' konteyner boşaltma ya da dolum, lashing dahil.", Tags: "elleçleme, konteyner"),
        new(Etiketleme, "Etiketleme ve Barkodlama", "Service", "Katma Değerli Hizmetler", "ADET", "KDV20", 1.10m, 2.25m,
            "Ürün ya da koli başına etiket basımı ve yapıştırma.", Tags: "katma değerli"),
        new(SiparisToplamaPaketleme, "Sipariş Toplama ve Paketleme", "Service", "Katma Değerli Hizmetler", "ADET", "KDV20", 6.50m, 11.50m,
            "E-ticaret siparişi için toplama, paketleme ve kargoya teslim; sipariş başına.", Tags: "katma değerli, e-ticaret"),
        new(IthalatBeyannamesi, "İthalat Gümrük Beyannamesi Hizmeti", "Service", "Gümrük Hizmetleri", "BEYAN", "KDV20", 4_200m, 6_500m,
            "İthalat beyannamesi hazırlama, tescil ve takip.", Tags: "gümrük"),
        new(IhracatBeyannamesi, "İhracat Gümrük Beyannamesi Hizmeti", "Service", "Gümrük Hizmetleri", "BEYAN", "KDV20", 2_600m, 4_250m,
            "İhracat beyannamesi hazırlama, tescil ve kapama.", EuroPrice: 95m, Tags: "gümrük, ihracat"),
        new(AntrepoGirisBeyannamesi, "Antrepo Giriş Beyannamesi", "Service", "Gümrük Hizmetleri", "BEYAN", "KDV20", 2_100m, 3_400m,
            "Antrepo rejimi beyannamesi ve stok kayıt işlemleri.", Tags: "gümrük, antrepo"),
        new(GumrukDanismanligi, "Gümrük Mevzuat Danışmanlığı", "Service", "Gümrük Hizmetleri", "SAAT", "KDV20", 1_100m, 2_400m,
            "GTİP tespiti, rejim seçimi ve mevzuat danışmanlığı; saatlik.", Tags: "gümrük, danışmanlık", Precision: 1, DurationMinutes: 60, DeliveryMode: "Remote"),
        new(TasimaSigortasi, "Taşıma Sigortası Aracılığı (CMR / Emtia)", "Service", "Katma Değerli Hizmetler", "SEFER", "KDV20", 1_450m, 2_100m,
            "Sefer bazlı emtia nakliyat sigortası düzenleme.", EuroPrice: 45m, Tags: "sigorta"),
        new(ForkliftOperator, "Forklift ve Operatör (Saatlik)", "Service", "Elleçleme", "SAAT", "KDV20", 520m, 850m,
            "Müşteri sahasında ya da depoda operatörlü forklift.", Tags: "elleçleme", Precision: 1, DeliveryMode: "OnSite"),
        new(T1Kapama, "T1 Transit Beyanname Kapama", "Expense", "Masraf Kalemleri", "BEYAN", "KDV20", null, 1_850m,
            "Transit beyannamesinin varış gümrüğünde kapatılması masrafı.", EuroPrice: 40m, Tags: "masraf"),
        new(ArdiyeMasrafi, "Ardiye Masrafı Yansıtma", "Expense", "Masraf Kalemleri", "GUN", "KDV20", null, 750m,
            "Liman ya da geçici depolama ardiyesinin gün bazında yansıtılması.", Tags: "masraf"),
        new(DamgaVergisiHarclar, "Damga Vergisi ve Harçlar", "Expense", "Masraf Kalemleri", "ADET", "KDV0", null, 650m,
            "Beyanname damga vergisi ve gümrük harçlarının yansıtılması.", Tags: "masraf"),
        new(EuroPalet, "Ahşap Euro Palet (80x120)", "Product", "Ambalaj Malzemeleri", "ADET", "KDV20", 310m, 420m,
            "ISPM-15 ısıl işlemli, EPAL damgalı ahşap palet.", Tags: "ambalaj", Brand: "EPAL", Barcode: "8690000012011"),
        new(StrecFilm, "Streç Film (17 mikron, 300 m)", "Product", "Ambalaj Malzemeleri", "ADET", "KDV20", 105m, 165m,
            "Palet sarma için el tipi streç film; rulo.", Tags: "ambalaj", Brand: "Acme Pack", Barcode: "8690000012028"),
        new(AntrepoTamHizmetPaketi, "Antrepo Tam Hizmet Paketi", "Service", "Hizmet Paketleri", "PALET", "KDV20", 350m, 560m,
            "Palet başına aylık antrepo depolama, giriş-çıkış elleçleme ve stok raporlama.", Recurring: "Monthly", Tags: "paket, antrepo"),
        new(ETicaretFulfillmentPaketi, "E-Ticaret Fulfillment Paketi", "Service", "Hizmet Paketleri", "ADET", "KDV20", 320m, 440m,
            "Sipariş başına toplama, paketleme, etiketleme ve şehir içi teslimat.", Tags: "paket, e-ticaret"),

        // Satışta olmayan kartlar: taslak, pasif ve satıştan kaldırılmış (fiyat listesine girmez).
        new("TS-YI-EXP", "Ekspres Minivan Taşıma (Aynı Gün)", "Service", "Yurt İçi Karayolu Taşıma", "SEFER", "KDV20", 6_800m, 0m,
            "Acil sevkiyatlar için aynı gün minivan taşıma. Hizmet 2027 başında açılacak.", Status: "Draft", Tags: "taşıma, yeni"),
        new("TS-DMR-KNT", "Demiryolu Konteyner Taşıma", "Service", "Taşımacılık", "KONT", "KDV20", 19_500m, 0m,
            "Köseköy – Mersin hattında blok tren konteyner taşıma. Hat bakımı nedeniyle geçici olarak pasif.", Status: "Inactive", Tags: "taşıma, demiryolu"),
        new("DP-ARSV-KUTU", "Arşiv Kutu Depolama (Aylık)", "Service", "Serbest Depolama", "ADET", "KDV20", 9m, 0m,
            "Evrak arşiv kutusu depolama. Hizmet 2025 sonunda sonlandırıldı.", Recurring: "Monthly", Status: "Withdrawn", Tags: "depolama"),
    ];

    /// <summary>Paket bileşenleri: paket kodu, bileşen kodu, miktar.</summary>
    private static readonly (string Package, string Component, decimal Quantity)[] Components =
    [
        (AntrepoTamHizmetPaketi, AntrepoPaletDepolama, 1m),
        (AntrepoTamHizmetPaketi, PaletElleclemeGirisCikis, 2m),
        (ETicaretFulfillmentPaketi, SiparisToplamaPaketleme, 1m),
        (ETicaretFulfillmentPaketi, Etiketleme, 1m),
        (ETicaretFulfillmentPaketi, SehirIciDagitim, 1m),
    ];

    public async Task SeedCatalogAsync()
    {
        DemoApi api = await As("burak");

        foreach (UnitRow unit in Units)
        {
            units[unit.Code] = await CreateAsync(api, "crm.measure-unit", new JsonObject
            {
                ["code"] = unit.Code, ["name"] = unit.Name, ["groupKey"] = unit.Group, ["factorToBase"] = unit.Factor,
            });
        }

        Dictionary<string, Guid> categories = new(StringComparer.Ordinal);
        foreach (CategoryRow category in Categories)
        {
            categories[category.Name] = await CreateAsync(api, "crm.product-category", new JsonObject
            {
                ["name"] = category.Name,
                ["parentId"] = category.Parent is null ? null : categories[category.Parent].ToString(),
            });
        }

        await SeedTaxRatesAsync();

        foreach (ProductRow product in ProductRows)
        {
            bool recurring = product.Recurring is not null;
            products[product.Code] = await CreateAsync(api, "crm.product", new JsonObject
            {
                ["code"] = product.Code,
                ["name"] = product.Name,
                ["description"] = product.Description,
                ["kind"] = product.Kind,
                ["status"] = product.Status,
                ["categoryId"] = categories[product.Category].ToString(),
                ["baseUnitId"] = units[product.Unit].ToString(),
                ["taxCategory"] = product.Tax,
                ["tags"] = product.Tags,
                ["brand"] = product.Brand,
                ["barcode"] = product.Barcode,
                ["quantityPrecision"] = product.Precision,
                ["cost"] = product.Cost,
                ["costCurrency"] = "TRY",
                ["serviceDurationMinutes"] = product.DurationMinutes,
                ["deliveryMode"] = product.DeliveryMode,
                ["chargeType"] = recurring ? "Recurring" : "OneTime",
                ["recurringPeriod"] = product.Recurring,
                ["saleStart"] = product.Status == "Draft" ? Day(new DateOnly(Today.Year + 1, 1, 1)) : null,
                ["saleEnd"] = product.Status == "Withdrawn" ? Day(new DateOnly(Today.Year - 1, 12, 31)) : null,
            });
        }

        foreach ((string package, string component, decimal quantity) in Components)
        {
            await CreateAsync(api, "crm.product-component", new JsonObject
            {
                ["packageId"] = Product(package).ToString(), ["componentId"] = Product(component).ToString(), ["quantity"] = quantity,
            });
        }

        // Sektör profilinin önerdiği katalog kalemleri (varsa) da yüklenir; fiyatı firma sonradan verir.
        JsonNode? starter = await api.GetAsync("/api/crm/products/starter-pack", ct);
        if (starter?["missing"]?.GetValue<int>() > 0)
        {
            await api.PostAsync("/api/crm/products/starter-pack", null, ct);
        }
    }

    private async Task SeedTaxRatesAsync()
    {
        DemoApi api = await As("deniz");
        (string Code, string Name, decimal Rate, string From, string? To, bool Active)[] rates =
        [
            ("KDV20", "KDV %20 (genel oran)", 20m, "2023-07-10", null, true),
            ("KDV10", "KDV %10 (indirimli oran)", 10m, "2023-07-10", null, true),
            ("KDV1", "KDV %1 (indirimli oran)", 1m, "2008-01-01", null, true),
            ("KDV0", "KDV istisna (uluslararası taşıma, harçlar)", 0m, "2008-01-01", null, true),
            ("KDV18", "KDV %18 (10.07.2023 öncesi genel oran)", 18m, "2008-01-01", "2023-07-10", false),
        ];
        foreach ((string code, string name, decimal rate, string from, string? to, bool active) in rates)
        {
            await CreateAsync(api, "crm.tax-rate", new JsonObject
            {
                ["code"] = code, ["name"] = name, ["ratePercent"] = rate, ["validFrom"] = from, ["validTo"] = to, ["isActive"] = active,
            });
        }
    }

    public async Task SeedPricingAsync()
    {
        DemoApi api = await As("deniz");
        DateTimeOffset yearStart = new(Today.Year, 1, 1, 0, 0, 0, TimeSpan.FromHours(3));
        ProductRow[] sellable = [.. ProductRows.Where(p => p.Status == "Active")];

        // Standart liste: satıştaki bütün kalemler; parsiyel taşımada miktar kademesi vardır.
        Guid standard = await CreateListAsync(api, StandartFiyatListesi, "TRY", from: yearStart);
        foreach (ProductRow product in sellable.Where(p => p.Code != YurtIciParsiyel))
        {
            await AddPriceAsync(api, standard, product.Code, product.Price);
        }

        await AddPriceAsync(api, standard, YurtIciParsiyel, 1_350m, 0m, 10m);
        await AddPriceAsync(api, standard, YurtIciParsiyel, 1_200m, 10m, 33m);
        await AddPriceAsync(api, standard, YurtIciParsiyel, 1_050m, 33m);
        await PublishAsync(api, standard);

        Guid europe = await CreateListAsync(api, AvrupaTasimaTarifesi, "EUR", from: yearStart);
        foreach (ProductRow product in sellable.Where(p => p.EuroPrice is not null))
        {
            await AddPriceAsync(api, europe, product.Code, product.EuroPrice!.Value);
        }

        await PublishAsync(api, europe);

        Guid anka = await CreateListAsync(api, AnkaGidaOzelFiyatListesi, "TRY", "Customer", company: DemoMasterData.AnkaGida, from: yearStart);
        await AddPriceAsync(api, anka, FrigorifikTasima, 34_000m);
        await AddPriceAsync(api, anka, SogukHavaPaletDepolama, 590m);
        await AddPriceAsync(api, anka, PaletElleclemeGirisCikis, 85m);
        await PublishAsync(api, anka);

        // Müşteri grubu listesine örnek verinin kendi değeri eklenir; liste düzenleme yönetici yetkisi ister.
        string eCommerce = await OperationsDemoHelper.EnsureChoiceAsync(context.Api, CrmModule.Lists.CustomerGroup, "E-ticaret", null, ct);
        Guid segment = await CreateListAsync(api, ETicaretSegmentFiyatlari, "TRY", "Segment", segment: eCommerce, from: yearStart, tierMethod: "Graduated");
        await AddPriceAsync(api, segment, SiparisToplamaPaketleme, 11.50m, 0m, 5_000m);
        await AddPriceAsync(api, segment, SiparisToplamaPaketleme, 10.25m, 5_000m, 20_000m);
        await AddPriceAsync(api, segment, SiparisToplamaPaketleme, 9.40m, 20_000m);
        await AddPriceAsync(api, segment, Etiketleme, 1.95m);
        await PublishAsync(api, segment);

        // Gelecek yılın taslağı: ana kalemlerde yaklaşık %25 artış; henüz yayımlanmadı.
        Guid next = await CreateListAsync(api, GelecekYilFiyatListesi, "TRY", from: yearStart.AddYears(1));
        foreach (ProductRow product in sellable.Where(p => p.Kind == "Service" && p.Code != YurtIciParsiyel).Take(12))
        {
            await AddPriceAsync(api, next, product.Code, decimal.Round(product.Price * 1.25m, 0));
        }

        // Önceki yılın listesi: yayımlandı, yıl sonunda arşivlendi.
        Guid previous = await CreateListAsync(api, OncekiYilFiyatListesi, "TRY", from: yearStart.AddYears(-1), to: yearStart);
        foreach (ProductRow product in sellable.Where(p => p.Kind == "Service" && p.Code != YurtIciParsiyel).Take(12))
        {
            await AddPriceAsync(api, previous, product.Code, decimal.Round(product.Price * 0.78m, 0));
        }

        await PublishAsync(api, previous);
        await api.UpdateRecordAsync("crm.price-list", previous, new JsonObject { ["status"] = "Archived" }, ct);

        priceLists[StandartFiyatListesi] = standard;
        priceLists[AvrupaTasimaTarifesi] = europe;

        await SeedSurchargeRulesAsync(api);
        await SeedDiscountPoliciesAsync(api);
    }

    private Task<Guid> CreateListAsync(
        DemoApi api, string name, string currency, string scope = "Default", string? company = null, string? segment = null,
        DateTimeOffset? from = null, DateTimeOffset? to = null, string tierMethod = "Volume") =>
        CreateAsync(api, "crm.price-list", new JsonObject
        {
            ["name"] = name,
            ["currency"] = currency,
            ["scope"] = scope,
            ["companyId"] = company is null ? null : Company(company).ToString(),
            ["segment"] = segment,
            ["validFrom"] = from is null ? null : Stamp(from.Value),
            ["validTo"] = to is null ? null : Stamp(to.Value),
            ["tierMethod"] = tierMethod,
        });

    private Task AddPriceAsync(
        DemoApi api, Guid listId, string productCode, decimal price, decimal min = 0m, decimal? max = null) =>
        CreateAsync(api, "crm.price-list-item", new JsonObject
        {
            ["priceListId"] = listId.ToString(),
            ["productId"] = Product(productCode).ToString(),
            ["minQuantity"] = min,
            ["maxQuantity"] = max,
            ["unitPrice"] = price,
        });

    private Task PublishAsync(DemoApi api, Guid listId) =>
        api.UpdateRecordAsync("crm.price-list", listId, new JsonObject { ["status"] = "Published" }, ct);

    /// <summary>
    /// Ek ücret kuralları. Anahtarlar teklif bağlamından gelir: <c>group.tasima</c> "Taşıma" grubundaki kalemlerin tutarı,
    /// <c>quantity.&lt;ürün kodu&gt;</c> o ürünün miktarıdır; <c>ardiye-gun</c> ve <c>hafta-sonu-teslimat</c> teklifin özel alan anahtarlarıdır
    /// (alan tanımlanmadıkça kural uygulanmaz).
    /// </summary>
    private async Task SeedSurchargeRulesAsync(DemoApi api)
    {
        JsonObject[] rules =
        [
            new()
            {
                ["name"] = "Akaryakıt fiyat farkı", ["description"] = "Taşıma kalemlerinin toplamına uygulanan akaryakıt fiyat farkı.",
                ["kind"] = "Percent", ["percent"] = 4.5m, ["baseKey"] = "group.tasima", ["currency"] = "TRY", ["priority"] = 10,
                ["taxRatePercent"] = 20m, ["group"] = "akaryakit", ["presentation"] = "SeparateLine",
            },
            new()
            {
                ["name"] = "ADR evrak ve refakat bedeli", ["description"] = "ADR'li sefer başına tehlikeli madde evrakı ve refakat bedeli.",
                ["kind"] = "Fixed", ["amount"] = 2_750m, ["currency"] = "TRY", ["priority"] = 20, ["taxRatePercent"] = 20m,
                ["quantityKeys"] = new JsonArray("quantity.ts-yi-adr"),
                ["conditions"] = new JsonArray(new JsonObject { ["key"] = "quantity.ts-yi-adr", ["operator"] = "GreaterThan", ["value"] = "0" }),
                ["presentation"] = "SeparateLine",
            },
            new()
            {
                ["name"] = "Hafta sonu teslimat farkı", ["description"] = "Cumartesi/pazar teslimatı istenen tekliflerde sabit fark.",
                ["kind"] = "Fixed", ["amount"] = 3_500m, ["currency"] = "TRY", ["priority"] = 30, ["taxRatePercent"] = 20m,
                ["conditions"] = new JsonArray(new JsonObject { ["key"] = "hafta-sonu-teslimat", ["operator"] = "Equals", ["value"] = "true" }),
                ["presentation"] = "SeparateLine",
            },
            new()
            {
                ["name"] = "Ardiye (serbest süre sonrası günlük)", ["description"] = "7 günlük serbest süreden sonraki her gün için ardiye bedeli.",
                ["kind"] = "Duration", ["amount"] = 750m, ["currency"] = "TRY", ["priority"] = 40, ["taxRatePercent"] = 20m,
                ["durationKey"] = "ardiye-gun", ["freeUnits"] = 7m, ["group"] = "ardiye", ["presentation"] = "SeparateLine",
            },
            new()
            {
                ["name"] = "Asgari ardiye bedeli", ["description"] = "Ardiye toplamı asgari tutarın altında kalırsa fark eklenir. Yeni tarife yürürlüğe girene kadar pasif.",
                ["kind"] = "Minimum", ["amount"] = 5_000m, ["currency"] = "TRY", ["priority"] = 50, ["taxRatePercent"] = 20m,
                ["group"] = "ardiye", ["presentation"] = "IncludedInGroup", ["isActive"] = false,
            },
        ];
        foreach (JsonObject rule in rules)
        {
            await CreateAsync(api, "crm.surcharge-rule", rule);
        }
    }

    private async Task SeedDiscountPoliciesAsync(DemoApi api)
    {
        JsonObject[] policies =
        [
            new()
            {
                ["name"] = "Yıllık sözleşme indirimi", ["percent"] = 5m, ["priority"] = 10, ["stackable"] = true,
                ["maxTotalPercent"] = 15m, ["approvalAbovePercent"] = 10m, ["validFrom"] = Day(new DateOnly(Today.Year, 1, 1)),
            },
            new()
            {
                ["name"] = "Hacim indirimi (aylık 50 sefer ve üzeri)", ["percent"] = 7.5m, ["priority"] = 20, ["stackable"] = true,
                ["maxTotalPercent"] = 15m, ["approvalAbovePercent"] = 10m,
            },
            new()
            {
                ["name"] = "Yeni müşteri hoş geldin indirimi", ["amount"] = 25_000m, ["currency"] = "TRY", ["priority"] = 30, ["stackable"] = false,
                ["validFrom"] = Day(Today.AddMonths(-2)), ["validTo"] = Day(Today.AddMonths(4)),
            },
            new()
            {
                ["name"] = "Peşin ödeme indirimi", ["percent"] = 2m, ["priority"] = 40, ["stackable"] = true, ["maxTotalPercent"] = 15m,
            },
            new()
            {
                ["name"] = "Bahar kampanyası (sona erdi)", ["percent"] = 10m, ["priority"] = 50, ["stackable"] = false,
                ["validFrom"] = Day(new DateOnly(Today.Year, 3, 1)), ["validTo"] = Day(new DateOnly(Today.Year, 5, 31)), ["isActive"] = false,
            },
        ];
        foreach (JsonObject policy in policies)
        {
            await CreateAsync(api, "crm.discount-policy", policy);
        }
    }
}
