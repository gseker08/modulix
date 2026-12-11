using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Fiyat kalemi yöntemleri (katalog dilimi 2): liste yüzdesi, markup, marj, yuvarlama, kalem birimi; taslakta önizleme, yayımda dondurma,
/// doğrulama (422), satılabilir miktar, tenant izolasyonu, yetki ve maliyet gizliliği.
/// </summary>
public class PriceListItemMethodTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Items = "/api/crm/price-list-items";
    private const string Preview = "/api/crm/pricing/price-list-items/preview";

    [Fact]
    public async Task Methods_are_previewed_in_draft_frozen_on_publish_and_survive_cost_changes()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var adt = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var koli = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("KOLI", "Koli", "count", 12m));
        var pList = await NewProductAsync(client, "P-LIST", adt.Id);
        var pMarkup = await NewProductAsync(client, "P-MARKUP", adt.Id);
        var pMargin = await NewProductAsync(client, "P-MARGIN", adt.Id);
        var pBox = await NewProductAsync(client, "P-BOX", adt.Id);
        var pLegacy = await NewProductAsync(client, "P-LEGACY", adt.Id);
        var list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Yöntemli liste"));

        // Liste fiyatının %80'i = 80; markup %25 (güncel maliyet 60) = 75; marj %20 (standart maliyet 50) = 62,5 → ".99" ile yukarı = 62,99.
        var itemList = await PostAsync<PriceListItemDto>(client, Items, Item(list.Id, pList.Id, "PercentOfList", percent: 80m));
        var itemMarkup = await PostAsync<PriceListItemDto>(client, Items, Item(list.Id, pMarkup.Id, "MarkupCurrentCost", costPercent: 25m));
        var itemMargin = await PostAsync<PriceListItemDto>(client, Items,
            Item(list.Id, pMargin.Id, "MarginStandardCost", costPercent: 20m) with { RoundingPolicy = "Up", RoundingOption = "EndsIn", RoundingAmount = 0.99m });
        await PostAsync<PriceListItemDto>(client, Items, Item(list.Id, pBox.Id, "Amount", unitPrice: 120m) with { UnitId = koli.Id });
        await PostAsync<PriceListItemDto>(client, Items, Item(list.Id, pLegacy.Id, "Amount", unitPrice: 100m));

        // Taslakta Amount dışı kalemin fiyatı saklanmaz; yönetici maliyet yüzdesini görür, liste kalemi yüzdesi "percent"te kalır.
        Assert.Equal(0m, itemList.UnitPrice);
        Assert.Equal(80m, itemList.Percent);
        Assert.Null(itemList.CostPercent);
        Assert.Equal(25m, itemMarkup.CostPercent);
        Assert.Null(itemMarkup.Percent);

        var preview = await PostPreviewAsync(client, new PriceItemPreviewRequestDto(list.Id, pMargin.Id, "MarginStandardCost", CostPercent: 20m,
            RoundingPolicy: "Up", RoundingOption: "EndsIn", RoundingAmount: 0.99m));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var previewBody = (await preview.Content.ReadFromJsonAsync<PriceItemPreviewDto>())!;
        Assert.Equal(62.99m, previewBody.ItemUnitPrice);
        Assert.Equal(62.99m, previewBody.BaseUnitPrice);
        Assert.Equal(0.49m, previewBody.RoundingDifference);
        Assert.DoesNotContain("50", previewBody.MethodDescription);

        await PublishAsync(client, list);
        Assert.Equal(80m, (await CalculateAsync(client, pList.Id, 1m)).ListTotal);
        Assert.Equal(75m, (await CalculateAsync(client, pMarkup.Id, 1m)).ListTotal);
        Assert.Equal(62.99m, (await CalculateAsync(client, pMargin.Id, 1m)).ListTotal);
        Assert.Equal(100m, (await CalculateAsync(client, pLegacy.Id, 1m)).ListTotal);
        // 12'lik koli 120: 24 adet = 2 koli = 240.
        Assert.Equal(240m, (await CalculateAsync(client, pBox.Id, 24m)).ListTotal);

        // Yayımdan sonra maliyet ve liste fiyatı değişse de dondurulmuş fiyat aynı kalır.
        var changed = await client.PutAsJsonAsync($"/api/crm/products/{pMarkup.Id}", Save(pMarkup) with { Cost = 500m, ListPrice = 900m });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(75m, (await CalculateAsync(client, pMarkup.Id, 1m)).ListTotal);
        var frozen = (await client.GetFromJsonAsync<PriceListItemDto>($"{Items}/{itemMarkup.Id}"))!;
        Assert.Equal(75m, frozen.UnitPrice);
        _ = (tenant, itemList, itemMargin);
    }

    [Fact]
    public async Task Invalid_item_rules_are_rejected_with_422_at_save_and_publish()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var adt = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var koli = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("KOLI", "Koli", "count", 12m));
        var massGroup = await PostAsync<UnitGroupDto>(client, "/api/crm/unit-groups", new SaveUnitGroupRequest("Ağırlık", BaseUnitCode: "KG", BaseUnitName: "Kilogram"));
        var kg = (await client.GetFromJsonAsync<CrmPage<MeasureUnitDto>>($"/api/crm/units?unitGroupId={massGroup.Id}&pageSize=10"))!.Items.Single();
        var product = await NewProductAsync(client, "P-1", adt.Id);
        var noStandard = await NewProductAsync(client, "P-2", adt.Id, standardCost: null);
        var list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Taslak"));
        var flat = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Sabit", TierMethod: "Flat"));
        var usd = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Dolar", "USD"));

        await AssertStatusAsync(PostItemAsync(client, Item(list.Id, product.Id, "PercentOfList")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(PostItemAsync(client, Item(list.Id, product.Id, "PercentOfList", percent: 0m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(PostItemAsync(client, Item(list.Id, product.Id, "MarginCurrentCost", costPercent: 100m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(PostItemAsync(client, Item(list.Id, product.Id, "MarkupCurrentCost", costPercent: -1m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(PostItemAsync(client, Item(list.Id, product.Id, "PercentOfList", percent: 50m) with { IsFree = true }), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(PostItemAsync(client, Item(list.Id, product.Id, "Amount", unitPrice: 5m) with { UnitId = kg.Id }), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(PostItemAsync(client, Item(flat.Id, product.Id, "PercentOfList", percent: 50m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(PostItemAsync(client, Item(list.Id, product.Id, "PercentOfList", percent: 50m) with { RoundingAmount = 5m }), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(PostItemAsync(client, Item(list.Id, product.Id, "PercentOfList", percent: 50m) with { RoundingPolicy = "Up" }), HttpStatusCode.UnprocessableEntity);
        // Eksik standart maliyet; para birimi farkı (ürün TRY, liste USD).
        await AssertStatusAsync(PostItemAsync(client, Item(list.Id, noStandard.Id, "MarkupStandardCost", costPercent: 10m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(PostItemAsync(client, Item(usd.Id, product.Id, "PercentOfList", percent: 50m)), HttpStatusCode.UnprocessableEntity);

        // Farklı birimli kademeler temel birimde örtüşür: koli [1,3) = 12..36 adet; adet [20,40).
        await PostAsync<PriceListItemDto>(client, Items, Item(list.Id, product.Id, "Amount", unitPrice: 100m) with { UnitId = koli.Id, MaxQuantity = 3m });
        await AssertStatusAsync(PostItemAsync(client, Item(list.Id, product.Id, "Amount", unitPrice: 9m) with { MinQuantity = 20m, MaxQuantity = 40m }),
            HttpStatusCode.UnprocessableEntity);
        await PostAsync<PriceListItemDto>(client, Items, Item(list.Id, product.Id, "Amount", unitPrice: 9m) with { MinQuantity = 36m });

        // Yayımda: ürünün liste fiyatı para birimi sonradan değişirse yayım 422 olur ve liste taslak kalır.
        var other = await NewProductAsync(client, "P-3", adt.Id);
        var late = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Geç"));
        await PostAsync<PriceListItemDto>(client, Items, Item(late.Id, other.Id, "PercentOfList", percent: 50m));
        var refreshed = (await client.GetFromJsonAsync<ProductDto>($"/api/crm/products/{other.Id}"))!;
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/crm/products/{other.Id}", Save(refreshed) with { ListPriceCurrency = "USD" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PutAsJsonAsync($"/api/crm/price-lists/{late.Id}", SaveList(late) with { Status = "Published" })).StatusCode);
        Assert.Equal("Draft", (await client.GetFromJsonAsync<PriceListDto>($"/api/crm/price-lists/{late.Id}"))!.Status);

        // ListPrice varsa para birimi zorunlu.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync("/api/crm/products",
            new SaveProductRequest("P-NOCUR", "Para birimsiz", adt.Id, ListPrice: 10m))).StatusCode);
    }

    [Fact]
    public async Task Whole_quantity_selling_rejects_fractional_quantities_in_the_item_unit()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var adt = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var koli = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("KOLI", "Koli", "count", 12m));
        var product = await NewProductAsync(client, "P-1", adt.Id);
        var list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Koli"));
        await PostAsync<PriceListItemDto>(client, Items, Item(list.Id, product.Id, "Amount", unitPrice: 120m) with { UnitId = koli.Id, QuantitySelling = "Whole" });
        await PublishAsync(client, list);

        // 18 adet = 1,5 koli: reddedilir; 24 adet = 2 koli.
        var rejected = await client.PostAsJsonAsync("/api/crm/pricing/calculate", new PriceCalculationRequestDto(product.Id, 18m, "TRY"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("invalid-quantity", (await rejected.Content.ReadFromJsonAsync<PriceCalculationErrorDto>())!.Code);
        Assert.Equal(240m, (await CalculateAsync(client, product.Id, 24m)).ListTotal);
    }

    [Fact]
    public async Task Another_tenant_cannot_use_lists_items_or_products_of_this_tenant()
    {
        var (_, adminA) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var adtA = await PostAsync<MeasureUnitDto>(clientA, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var productA = await NewProductAsync(clientA, "P-A", adtA.Id);
        var listA = await PostAsync<PriceListDto>(clientA, "/api/crm/price-lists", new SavePriceListRequest("A listesi"));
        var itemA = await PostAsync<PriceListItemDto>(clientA, Items, Item(listA.Id, productA.Id, "PercentOfList", percent: 50m));

        var adtB = await PostAsync<MeasureUnitDto>(clientB, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var productB = await NewProductAsync(clientB, "P-B", adtB.Id);
        var listB = await PostAsync<PriceListDto>(clientB, "/api/crm/price-lists", new SavePriceListRequest("B listesi"));

        var intoA = await PostItemAsync(clientB, Item(listA.Id, productB.Id, "Amount", unitPrice: 1m));
        Assert.True(intoA.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound, intoA.StatusCode.ToString());
        var withA = await PostItemAsync(clientB, Item(listB.Id, productA.Id, "Amount", unitPrice: 1m));
        Assert.True(withA.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound, withA.StatusCode.ToString());
        var unitA = await PostItemAsync(clientB, Item(listB.Id, productB.Id, "Amount", unitPrice: 1m) with { UnitId = adtA.Id });
        Assert.True(unitA.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound, unitA.StatusCode.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Items}/{itemA.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await PostPreviewAsync(clientB, new PriceItemPreviewRequestDto(listA.Id, productB.Id, "PercentOfList", 50m))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostPreviewAsync(clientB, new PriceItemPreviewRequestDto(listB.Id, productA.Id, "PercentOfList", 50m))).StatusCode);
    }

    [Fact]
    public async Task Writing_items_needs_prices_write_and_cost_based_methods_need_the_cost_permission()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var adt = await PostAsync<MeasureUnitDto>(adminClient, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var product = await NewProductAsync(adminClient, "P-1", adt.Id);
        var list = await PostAsync<PriceListDto>(adminClient, "/api/crm/price-lists", new SavePriceListRequest("Liste"));
        var costItem = await PostAsync<PriceListItemDto>(adminClient, Items, Item(list.Id, product.Id, "MarkupCurrentCost", costPercent: 25m));

        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [PricesRead, ProductsRead], Scope.All, reader);
        var noCost = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [PricesRead, PricesWrite, ProductsRead], Scope.All, noCost);
        using var readerClient = await LoginAsync(reader);
        using var noCostClient = await LoginAsync(noCost);

        await AssertStatusAsync(PostItemAsync(readerClient, Item(list.Id, product.Id, "PercentOfList", percent: 50m)), HttpStatusCode.Forbidden);

        // Maliyet izni olmayan yüzdeyi ve standart maliyeti görmez; maliyet tabanlı kalem kaydedemez, önizleyemez.
        var seen = (await noCostClient.GetFromJsonAsync<PriceListItemDto>($"{Items}/{costItem.Id}"))!;
        Assert.Equal("MarkupCurrentCost", seen.PricingMethod);
        Assert.Null(seen.CostPercent);
        Assert.Null(seen.Percent);
        var seenProduct = (await noCostClient.GetFromJsonAsync<ProductDto>($"/api/crm/products/{product.Id}"))!;
        Assert.Null(seenProduct.StandardCost);
        Assert.Null(seenProduct.Cost);
        // Gizli alan (costPercent) gönderimi boru hattında 403; yüzdesiz maliyet tabanlı kayıt depoda 422 olur.
        await AssertStatusAsync(PostItemAsync(noCostClient, Item(list.Id, product.Id, "MarkupStandardCost", costPercent: 10m)), HttpStatusCode.Forbidden);
        await AssertStatusAsync(PostItemAsync(noCostClient, Item(list.Id, product.Id, "MarkupStandardCost")), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostPreviewAsync(noCostClient, new PriceItemPreviewRequestDto(list.Id, product.Id, "MarkupCurrentCost", CostPercent: 10m))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostPreviewAsync(noCostClient, new PriceItemPreviewRequestDto(list.Id, product.Id, "PercentOfList", 50m))).StatusCode);
        var second = await NewProductAsync(adminClient, "P-2", adt.Id);
        await PostAsync<PriceListItemDto>(noCostClient, Items, Item(list.Id, second.Id, "PercentOfList", percent: 50m));

        // Maliyet tabanlı kalemi maliyet izni olmayan değiştiremez: yöntemi çevirip saklı yüzdeyi "percent" alanında okuyamaz.
        await AssertStatusAsync(noCostClient.PutAsJsonAsync($"{Items}/{costItem.Id}",
            Item(list.Id, product.Id, "PercentOfList") with { Version = costItem.Version }), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(noCostClient.PutAsJsonAsync($"{Items}/{costItem.Id}",
            Item(list.Id, product.Id, "Amount", unitPrice: 10m) with { Version = costItem.Version }), HttpStatusCode.UnprocessableEntity);

        var adminSees = (await adminClient.GetFromJsonAsync<PriceListItemDto>($"{Items}/{costItem.Id}"))!;
        Assert.Equal("MarkupCurrentCost", adminSees.PricingMethod);
        Assert.Equal(25m, adminSees.CostPercent);
        Assert.Null(adminSees.Percent);
    }

    [Fact]
    public async Task A_unit_used_by_a_price_list_item_cannot_be_deleted()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var adt = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var koli = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("KOLI", "Koli", "count", 12m));
        var product = await NewProductAsync(client, "P-1", adt.Id);
        var list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Liste"));
        var item = await PostAsync<PriceListItemDto>(client, Items, Item(list.Id, product.Id, "Amount", unitPrice: 120m) with { UnitId = koli.Id });

        await AssertStatusAsync(client.DeleteAsync($"/api/crm/units/{koli.Id}?version={koli.Version}"), HttpStatusCode.Conflict);

        // Kalem silinince birim silinebilir.
        await AssertStatusAsync(client.DeleteAsync($"{Items}/{item.Id}?version={item.Version}"), HttpStatusCode.NoContent);
        await AssertStatusAsync(client.DeleteAsync($"/api/crm/units/{koli.Id}?version={koli.Version}"), HttpStatusCode.NoContent);
    }

    private static SavePriceListItemRequest Item(
        Guid listId, Guid productId, string method, decimal unitPrice = 0m, decimal? percent = null, decimal? costPercent = null) =>
        new(listId, productId, 1m, unitPrice, PricingMethod: method, Percent: percent, CostPercent: costPercent);

    private static Task<HttpResponseMessage> PostItemAsync(HttpClient client, SavePriceListItemRequest request) => client.PostAsJsonAsync(Items, request);

    private static Task<HttpResponseMessage> PostPreviewAsync(HttpClient client, PriceItemPreviewRequestDto request) => client.PostAsJsonAsync(Preview, request);

    private static async Task<ProductDto> NewProductAsync(HttpClient client, string code, Guid unitId, decimal? standardCost = 50m) =>
        await PostAsync<ProductDto>(client, "/api/crm/products",
            new SaveProductRequest(code, $"Ürün {code}", unitId, Status: "Active", Cost: 60m, CostCurrency: "TRY", ListPrice: 100m, ListPriceCurrency: "TRY", StandardCost: standardCost));

    private static SaveProductRequest Save(ProductDto p) => new(
        p.Code, p.Name, p.BaseUnitId, p.Kind, p.Status, p.Description, p.CategoryId, p.ExternalCode, p.Barcode, p.Brand, p.Model, p.Tags,
        p.SaleStart, p.SaleEnd, p.TaxCategory, p.PriceIncludesTax, p.QuantityPrecision, p.Cost, p.CostCurrency ?? "TRY",
        p.ServiceDurationMinutes, p.DeliveryMode, p.ChargeType, p.RecurringPeriod, p.Version, p.ListPrice, p.ListPriceCurrency, p.StandardCost);

    private static SavePriceListRequest SaveList(PriceListDto l) => new(
        l.Name, l.Currency, l.Scope, l.CompanyId, l.Segment, l.ValidFrom, l.ValidTo, l.Status, l.TierMethod, l.Version);

    private static async Task PublishAsync(HttpClient client, PriceListDto list)
    {
        var response = await client.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}", SaveList(list) with { Status = "Published" });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task<PriceCalculationDto> CalculateAsync(HttpClient client, Guid productId, decimal quantity)
    {
        var response = await client.PostAsJsonAsync("/api/crm/pricing/calculate", new PriceCalculationRequestDto(productId, quantity, "TRY"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PriceCalculationDto>())!;
    }

    private static async Task AssertStatusAsync(Task<HttpResponseMessage> request, HttpStatusCode expected)
    {
        var response = await request;
        Assert.True(response.StatusCode == expected, $"{expected} beklenirken {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return (tenant, admin);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
