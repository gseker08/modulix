using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;

namespace Modulix.IntegrationTests;

/// <summary>
/// Hacim indirimi hesabı (katalog dilimi 3): yüzde/tutar listesi, kalem birimi, boşluk, bağsız kalem, yayımlı listede aralık değişimi,
/// pasif liste, bedelsiz kademe, indirim politikasıyla sıra ve tenant izolasyonu.
/// </summary>
public class PricingVolumeDiscountTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Items = "/api/crm/price-list-items";
    private const string Ranges = "/api/crm/discount-list-ranges";

    [Fact]
    public async Task Percent_list_discounts_the_unit_price_of_the_matching_range()
    {
        using var client = await NewClientAsync();
        var (product, _, discountList) = await SetUpCatalogAsync(client, "P1", "Yüzde", "Percent");
        await AddRangesAsync(client, discountList.Id, (5m, 9m, 3m), (10m, 24m, 5m), (50m, null, 12m));

        var line = await CalculateAsync(client, product.Id, 12m);
        Assert.Equal(120m, line.ListTotal);
        Assert.Equal(114m, line.DiscountedTotal);
        Assert.Equal(discountList.Id, line.VolumeDiscountListId);
        Assert.Equal("Yüzde", line.VolumeDiscountListName);
        Assert.Equal(5m, line.VolumeDiscountPercent);
        Assert.Equal(0m, line.VolumeDiscountAmount);
        Assert.Equal(114m, line.VolumeDiscountTotal);

        // Uçlar dahil: 9 adet %3, 50 adet %12.
        Assert.Equal(87.3m, (await CalculateAsync(client, product.Id, 9m)).DiscountedTotal);
        Assert.Equal(440m, (await CalculateAsync(client, product.Id, 50m)).DiscountedTotal);
    }

    [Fact]
    public async Task Amount_list_reduces_the_price_per_unit_and_never_goes_below_zero()
    {
        using var client = await NewClientAsync();
        var (product, _, discountList) = await SetUpCatalogAsync(client, "P2", "Tutar", "Amount", "TRY");
        await AddRangesAsync(client, discountList.Id, (1m, 9m, 2m), (10m, null, 20m));

        var line = await CalculateAsync(client, product.Id, 5m);
        Assert.Equal(50m, line.ListTotal);
        Assert.Equal(40m, line.DiscountedTotal);
        Assert.Equal(2m, line.VolumeDiscountAmount);
        Assert.Equal(0m, line.VolumeDiscountPercent);

        var floored = await CalculateAsync(client, product.Id, 10m);
        Assert.Equal(0m, floored.DiscountedTotal);
        Assert.Equal(0m, floored.VolumeDiscountTotal);
    }

    [Fact]
    public async Task Quantity_is_converted_to_the_item_unit_and_gaps_get_no_discount()
    {
        using var client = await NewClientAsync();
        var adt = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var koli = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("KOLI", "Koli", "count", 12m));
        var product = await NewProductAsync(client, "P3", adt.Id);
        var list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Koli listesi"));
        var discountList = await PostAsync<DiscountListDto>(client, "/api/crm/discount-lists", new SaveDiscountListRequest("Koli indirimi"));
        await AddRangesAsync(client, discountList.Id, (1m, 1m, 10m), (2m, 5m, 25m));
        await PostAsync<PriceListItemDto>(client, Items, new SavePriceListItemRequest(list.Id, product.Id, 1m, 120m, UnitId: koli.Id, DiscountListId: discountList.Id));
        await PublishAsync(client, list);

        // 24 adet = 2 koli → %25: 240 → 180. 12 adet = 1 koli → %10.
        Assert.Equal(180m, (await CalculateAsync(client, product.Id, 24m)).DiscountedTotal);
        Assert.Equal(108m, (await CalculateAsync(client, product.Id, 12m)).DiscountedTotal);

        // 84 adet = 7 koli: 2–5 dışında, boşluk.
        var gap = await CalculateAsync(client, product.Id, 84m);
        Assert.Equal(840m, gap.DiscountedTotal);
        Assert.Null(gap.VolumeDiscountListId);
    }

    [Fact]
    public async Task Item_without_a_discount_list_and_gap_quantities_match_the_plain_result()
    {
        using var client = await NewClientAsync();
        var adt = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var product = await NewProductAsync(client, "P4", adt.Id);
        var plain = await NewProductAsync(client, "P4B", adt.Id);
        var list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Karma"));
        var discountList = await PostAsync<DiscountListDto>(client, "/api/crm/discount-lists", new SaveDiscountListRequest("Boşluklu"));
        await AddRangesAsync(client, discountList.Id, (5m, 9m, 3m), (10m, 24m, 5m), (50m, null, 12m));
        await PostAsync<PriceListItemDto>(client, Items, new SavePriceListItemRequest(list.Id, product.Id, 1m, 10m, DiscountListId: discountList.Id));
        await PostAsync<PriceListItemDto>(client, Items, new SavePriceListItemRequest(list.Id, plain.Id, 1m, 10m));
        await PublishAsync(client, list);

        var unlinked = await CalculateAsync(client, plain.Id, 12m);
        Assert.Equal(120m, unlinked.DiscountedTotal);
        Assert.Null(unlinked.VolumeDiscountListId);
        Assert.Null(unlinked.VolumeDiscountListName);
        Assert.Equal((0m, 0m, 0m), (unlinked.VolumeDiscountPercent, unlinked.VolumeDiscountAmount, unlinked.VolumeDiscountTotal));

        var gap = await CalculateAsync(client, product.Id, 30m);
        Assert.Equal(300m, gap.DiscountedTotal);
        Assert.Null(gap.VolumeDiscountListId);
    }

    [Fact]
    public async Task Range_added_to_a_list_used_by_a_published_price_list_applies_to_new_calculations()
    {
        using var client = await NewClientAsync();
        var (product, _, discountList) = await SetUpCatalogAsync(client, "P5", "Sonradan", "Percent");
        await AddRangesAsync(client, discountList.Id, (5m, 9m, 3m));
        Assert.Equal(120m, (await CalculateAsync(client, product.Id, 12m)).DiscountedTotal);

        await AddRangesAsync(client, discountList.Id, (10m, 24m, 15m));
        Assert.Equal(102m, (await CalculateAsync(client, product.Id, 12m)).DiscountedTotal);
    }

    [Fact]
    public async Task Inactive_list_and_free_tier_are_skipped()
    {
        using var client = await NewClientAsync();
        var (product, _, discountList) = await SetUpCatalogAsync(client, "P6", "Pasifleşecek", "Percent");
        await AddRangesAsync(client, discountList.Id, (1m, null, 10m));
        Assert.Equal(108m, (await CalculateAsync(client, product.Id, 12m)).DiscountedTotal);

        var current = (await client.GetFromJsonAsync<DiscountListDto>($"/api/crm/discount-lists/{discountList.Id}"))!;
        var put = await client.PutAsJsonAsync($"/api/crm/discount-lists/{discountList.Id}",
            new SaveDiscountListRequest(current.Name, "Percent", null, false, current.Version));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var skipped = await CalculateAsync(client, product.Id, 12m);
        Assert.Equal(120m, skipped.DiscountedTotal);
        Assert.Null(skipped.VolumeDiscountListId);

        // Bedelsiz kademe: indirim listesi bağlı olsa da uygulanmaz.
        var adt = (await client.GetFromJsonAsync<CrmPage<MeasureUnitDto>>("/api/crm/units"))!.Items.Single(u => u.Code == "ADT");
        var freeProduct = await NewProductAsync(client, "P6F", adt.Id);
        var freeList = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Bedelsiz"));
        var active = await PostAsync<DiscountListDto>(client, "/api/crm/discount-lists", new SaveDiscountListRequest("Etkin"));
        await AddRangesAsync(client, active.Id, (1m, null, 50m));
        await PostAsync<PriceListItemDto>(client, Items, new SavePriceListItemRequest(freeList.Id, freeProduct.Id, 1m, 0m, IsFree: true, DiscountListId: active.Id));
        await PublishAsync(client, freeList);
        var free = await CalculateAsync(client, freeProduct.Id, 3m);
        Assert.True(free.IsFree);
        Assert.Equal(0m, free.DiscountedTotal);
        Assert.Null(free.VolumeDiscountListId);
    }

    [Fact]
    public async Task Volume_discount_is_applied_before_the_discount_policy()
    {
        using var client = await NewClientAsync();
        var (product, _, discountList) = await SetUpCatalogAsync(client, "P7", "Sıralı", "Percent");
        await AddRangesAsync(client, discountList.Id, (10m, 24m, 5m));
        var policy = await PostAsync<DiscountPolicyDto>(client, "/api/crm/discount-policies", new SaveDiscountPolicyRequest("Yüzde 10", Percent: 10m, Priority: 1));

        var response = await client.PostAsJsonAsync("/api/crm/pricing/calculate",
            new PriceCalculationRequestDto(product.Id, 12m, "TRY", DiscountPolicyIds: [policy.Id]));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var line = (await response.Content.ReadFromJsonAsync<PriceCalculationDto>())!;

        // 120 → hacim %5 = 114 → politika %10 = 102,6. Liste fiyatı 120 kalır.
        Assert.Equal(120m, line.ListTotal);
        Assert.Equal(114m, line.VolumeDiscountTotal);
        Assert.Equal(102.6m, line.DiscountedTotal);
    }

    [Fact]
    public async Task Another_tenants_list_with_the_same_names_does_not_affect_the_calculation()
    {
        using var clientA = await NewClientAsync();
        using var clientB = await NewClientAsync();
        var (productA, _, listA) = await SetUpCatalogAsync(clientA, "SAME", "Aynı ad", "Percent");
        await AddRangesAsync(clientA, listA.Id, (1m, null, 5m));
        var (productB, _, listB) = await SetUpCatalogAsync(clientB, "SAME", "Aynı ad", "Percent");
        await AddRangesAsync(clientB, listB.Id, (1m, null, 50m));

        var a = await CalculateAsync(clientA, productA.Id, 10m);
        var b = await CalculateAsync(clientB, productB.Id, 10m);
        Assert.Equal(95m, a.DiscountedTotal);
        Assert.Equal(listA.Id, a.VolumeDiscountListId);
        Assert.Equal(50m, b.DiscountedTotal);
        Assert.Equal(listB.Id, b.VolumeDiscountListId);
    }

    // Birim fiyatı 10 TRY olan yayımlı liste; indirim listesi kaleme bağlı (aralıklar sonradan eklenir).
    private static async Task<(ProductDto Product, PriceListDto List, DiscountListDto DiscountList)> SetUpCatalogAsync(
        HttpClient client, string code, string discountName, string kind, string? currency = null)
    {
        var adt = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var product = await NewProductAsync(client, code, adt.Id);
        var list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest($"Liste {code}"));
        var discountList = await PostAsync<DiscountListDto>(client, "/api/crm/discount-lists", new SaveDiscountListRequest(discountName, kind, currency));
        await PostAsync<PriceListItemDto>(client, Items, new SavePriceListItemRequest(list.Id, product.Id, 1m, 10m, DiscountListId: discountList.Id));
        await PublishAsync(client, list);
        return (product, list, discountList);
    }

    private static async Task AddRangesAsync(HttpClient client, Guid discountListId, params (decimal Begin, decimal? End, decimal Value)[] ranges)
    {
        foreach (var range in ranges)
        {
            await PostAsync<DiscountListRangeDto>(client, Ranges, new SaveDiscountListRangeRequest(discountListId, range.Begin, range.Value, range.End));
        }
    }

    private static async Task<ProductDto> NewProductAsync(HttpClient client, string code, Guid unitId) =>
        await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest(code, $"Ürün {code}", unitId, Status: "Active"));

    private static async Task PublishAsync(HttpClient client, PriceListDto list)
    {
        var response = await client.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}",
            new SavePriceListRequest(list.Name, list.Currency, list.Scope, list.CompanyId, list.Segment, list.ValidFrom, list.ValidTo, "Published", list.TierMethod, list.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task<PriceCalculationDto> CalculateAsync(HttpClient client, Guid productId, decimal quantity)
    {
        var response = await client.PostAsJsonAsync("/api/crm/pricing/calculate", new PriceCalculationRequestDto(productId, quantity, "TRY"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PriceCalculationDto>())!;
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<HttpClient> NewClientAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(admin.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
