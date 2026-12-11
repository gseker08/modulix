using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// İndirim listeleri (katalog dilimi 3, hacim indirimi): liste + aralık uçları, aralık doğrulaması (örtüşme, uçlar, değer sınırı, tek açık uç),
/// tür/para birimi kilidi, fiyat kalemine bağlama kuralları (etkin, para birimi uyumu), kullanılan listenin silinememesi, tenant izolasyonu ve yetki.
/// </summary>
public class DiscountListTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Lists = "/api/crm/discount-lists";
    private const string Ranges = "/api/crm/discount-list-ranges";
    private const string Items = "/api/crm/price-list-items";

    [Fact]
    public async Task Discount_list_and_its_ranges_support_crud_through_the_endpoints()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);

        var list = await PostAsync<DiscountListDto>(client, Lists, new SaveDiscountListRequest("Toptan yüzde"));
        Assert.Equal(("Percent", null, true, 0), (list.Kind, list.Currency, list.IsActive, list.RangeCount));

        var first = await PostAsync<DiscountListRangeDto>(client, Ranges, new SaveDiscountListRangeRequest(list.Id, 5m, 3m, 9m));
        var second = await PostAsync<DiscountListRangeDto>(client, Ranges, new SaveDiscountListRangeRequest(list.Id, 10m, 5m, 24m));
        // Boşluk serbest (25–49 yok); en sonda açık uçlu aralık.
        await PostAsync<DiscountListRangeDto>(client, Ranges, new SaveDiscountListRangeRequest(list.Id, 50m, 10m));

        var listed = await client.GetFromJsonAsync<CrmPage<DiscountListRangeDto>>($"{Ranges}?discountListId={list.Id}");
        Assert.Equal([5m, 10m, 50m], listed!.Items.Select(r => r.BeginQuantity));
        Assert.Null(listed.Items[2].EndQuantity);
        Assert.Equal(3, (await client.GetFromJsonAsync<DiscountListDto>($"{Lists}/{list.Id}"))!.RangeCount);

        var edited = await client.PutAsJsonAsync($"{Ranges}/{first.Id}", new SaveDiscountListRangeRequest(list.Id, 5m, 4m, 9m, first.Version));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(4m, (await edited.Content.ReadFromJsonAsync<DiscountListRangeDto>())!.Value);

        var removed = await client.DeleteAsync($"{Ranges}/{second.Id}?version={second.Version}");
        Assert.True(removed.IsSuccessStatusCode, await removed.Content.ReadAsStringAsync());
        Assert.Equal(2, (await client.GetFromJsonAsync<DiscountListDto>($"{Lists}/{list.Id}"))!.RangeCount);

        var current = (await client.GetFromJsonAsync<DiscountListDto>($"{Lists}/{list.Id}"))!;
        var renamed = await client.PutAsJsonAsync($"{Lists}/{list.Id}", new SaveDiscountListRequest("Toptan", "Percent", null, false, current.Version));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var inactive = await client.GetFromJsonAsync<CrmPage<DiscountListDto>>($"{Lists}?active=false");
        Assert.Contains(inactive!.Items, l => l.Id == list.Id);

        // Liste silinince aralıkları da gider.
        var after = (await client.GetFromJsonAsync<DiscountListDto>($"{Lists}/{list.Id}"))!;
        var deleted = await client.DeleteAsync($"{Lists}/{list.Id}?version={after.Version}");
        Assert.True(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync());
        Assert.Equal(0, (await client.GetFromJsonAsync<CrmPage<DiscountListRangeDto>>($"{Ranges}?discountListId={list.Id}"))!.TotalCount);
    }

    [Fact]
    public async Task Invalid_lists_and_ranges_are_rejected_with_422()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var percent = await PostAsync<DiscountListDto>(client, Lists, new SaveDiscountListRequest("Yüzde"));
        var amount = await PostAsync<DiscountListDto>(client, Lists, new SaveDiscountListRequest("Tutar", "Amount", "TRY"));

        // Liste: aynı ad, tutar türünde para birimi zorunlu, bilinmeyen tür.
        await AssertStatusAsync(client.PostAsJsonAsync(Lists, new SaveDiscountListRequest("Yüzde")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Lists, new SaveDiscountListRequest("Parasız", "Amount")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Lists, new SaveDiscountListRequest("Garip", "Other")), HttpStatusCode.UnprocessableEntity);

        // Aralık: End < Begin, yüzde > 100, değer <= 0, Begin <= 0.
        await AssertStatusAsync(client.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(percent.Id, 10m, 5m, 9m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(percent.Id, 1m, 100.5m, 5m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(percent.Id, 1m, 0m, 5m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(amount.Id, 1m, -2m, 5m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(percent.Id, 0m, 5m, 5m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(Guid.NewGuid(), 1m, 5m, 5m)), HttpStatusCode.UnprocessableEntity);

        // Örtüşme (uçlar dahil): 5–9 varken 9–12 örtüşür, 10–12 örtüşmez; ikinci açık uçlu aralık ve açık uçtan sonra aralık reddedilir.
        await PostAsync<DiscountListRangeDto>(client, Ranges, new SaveDiscountListRangeRequest(percent.Id, 5m, 3m, 9m));
        await AssertStatusAsync(client.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(percent.Id, 9m, 3m, 12m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(percent.Id, 7m, 3m)), HttpStatusCode.UnprocessableEntity);
        await PostAsync<DiscountListRangeDto>(client, Ranges, new SaveDiscountListRangeRequest(percent.Id, 10m, 5m, 12m));
        await PostAsync<DiscountListRangeDto>(client, Ranges, new SaveDiscountListRangeRequest(percent.Id, 20m, 8m));
        await AssertStatusAsync(client.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(percent.Id, 30m, 9m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(percent.Id, 15m, 9m, 25m)), HttpStatusCode.UnprocessableEntity);

        // Aralığı olan listenin türü ve para birimi değişmez.
        var current = (await client.GetFromJsonAsync<DiscountListDto>($"{Lists}/{percent.Id}"))!;
        await AssertStatusAsync(client.PutAsJsonAsync($"{Lists}/{percent.Id}", new SaveDiscountListRequest("Yüzde", "Amount", "TRY", true, current.Version)),
            HttpStatusCode.UnprocessableEntity);
        await PostAsync<DiscountListRangeDto>(client, Ranges, new SaveDiscountListRangeRequest(amount.Id, 1m, 2m, 4m));
        var amountNow = (await client.GetFromJsonAsync<DiscountListDto>($"{Lists}/{amount.Id}"))!;
        await AssertStatusAsync(client.PutAsJsonAsync($"{Lists}/{amount.Id}", new SaveDiscountListRequest("Tutar", "Amount", "USD", true, amountNow.Version)),
            HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Linking_to_price_items_checks_currency_and_activity_and_blocks_deleting_used_lists()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var product = await PostAsync<ProductDto>(client, "/api/crm/products",
            new SaveProductRequest("D-1", "Ürün D-1", unit.Id, Status: "Active", Cost: 60m, CostCurrency: "TRY", ListPrice: 100m, ListPriceCurrency: "TRY"));
        var tryList = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("TL liste"));
        var percent = await PostAsync<DiscountListDto>(client, Lists, new SaveDiscountListRequest("Yüzde"));
        var tryAmount = await PostAsync<DiscountListDto>(client, Lists, new SaveDiscountListRequest("TL tutar", "Amount", "TRY"));
        var usdAmount = await PostAsync<DiscountListDto>(client, Lists, new SaveDiscountListRequest("USD tutar", "Amount", "USD"));
        var passive = await PostAsync<DiscountListDto>(client, Lists, new SaveDiscountListRequest("Pasif", IsActive: false));

        await AssertStatusAsync(client.PostAsJsonAsync(Items, Item(tryList.Id, product.Id, usdAmount.Id)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Items, Item(tryList.Id, product.Id, passive.Id)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Items, Item(tryList.Id, product.Id, Guid.NewGuid())), HttpStatusCode.UnprocessableEntity);

        var linked = await PostAsync<PriceListItemDto>(client, Items, Item(tryList.Id, product.Id, tryAmount.Id));
        Assert.Equal(tryAmount.Id, linked.DiscountListId);
        var byList = await client.GetFromJsonAsync<CrmPage<PriceListItemDto>>($"{Items}?discountListId={tryAmount.Id}");
        Assert.Equal([linked.Id], byList!.Items.Select(i => i.Id));
        Assert.Equal(0, (await client.GetFromJsonAsync<CrmPage<PriceListItemDto>>($"{Items}?discountListId={percent.Id}"))!.TotalCount);

        // Kaleme bağlı listenin (aralığı olmasa da) para birimi değişmez: bağlı kalemle uyuşmazlık oluşmasın.
        await AssertStatusAsync(client.PutAsJsonAsync($"{Lists}/{tryAmount.Id}",
            new SaveDiscountListRequest(tryAmount.Name, "Amount", "USD", true) with { Version = tryAmount.Version }), HttpStatusCode.UnprocessableEntity);

        // Kaleme bağlı liste silinemez (409), bağ kalkınca silinir.
        await AssertStatusAsync(client.DeleteAsync($"{Lists}/{tryAmount.Id}?version={tryAmount.Version}"), HttpStatusCode.Conflict);
        var freed = await client.PutAsJsonAsync($"{Items}/{linked.Id}",
            new SavePriceListItemRequest(tryList.Id, product.Id, 1m, 10m, Version: linked.Version, DiscountListId: null));
        Assert.Equal(HttpStatusCode.OK, freed.StatusCode);
        var gone = await client.DeleteAsync($"{Lists}/{tryAmount.Id}?version={tryAmount.Version}");
        Assert.True(gone.IsSuccessStatusCode, await gone.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task One_tenant_cannot_see_or_use_another_tenants_discount_lists()
    {
        var (_, adminA) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var listA = await PostAsync<DiscountListDto>(clientA, Lists, new SaveDiscountListRequest("Yalnızca A"));
        var rangeA = await PostAsync<DiscountListRangeDto>(clientA, Ranges, new SaveDiscountListRangeRequest(listA.Id, 1m, 5m, 9m));

        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Lists}/{listA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Ranges}/{rangeA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"{Lists}/{listA.Id}?version={listA.Version}")).StatusCode);
        Assert.Equal(0, (await clientB.GetFromJsonAsync<CrmPage<DiscountListDto>>(Lists))!.TotalCount);
        Assert.Equal(0, (await clientB.GetFromJsonAsync<CrmPage<DiscountListRangeDto>>($"{Ranges}?discountListId={listA.Id}"))!.TotalCount);

        // B, A'nın listesine aralık ekleyemez ve kendi kalemine A'nın listesini bağlayamaz.
        await AssertStatusAsync(clientB.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(listA.Id, 20m, 5m, 30m)), HttpStatusCode.UnprocessableEntity);
        var unit = await PostAsync<MeasureUnitDto>(clientB, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var product = await PostAsync<ProductDto>(clientB, "/api/crm/products",
            new SaveProductRequest("B-1", "Ürün B-1", unit.Id, Status: "Active", Cost: 60m, CostCurrency: "TRY", ListPrice: 100m, ListPriceCurrency: "TRY"));
        var listB = await PostAsync<PriceListDto>(clientB, "/api/crm/price-lists", new SavePriceListRequest("B listesi"));
        await AssertStatusAsync(clientB.PostAsJsonAsync(Items, Item(listB.Id, product.Id, listA.Id)), HttpStatusCode.UnprocessableEntity);

        // Aynı ad başka tenant'ta serbesttir.
        await PostAsync<DiscountListDto>(clientB, Lists, new SaveDiscountListRequest("Yalnızca A"));
    }

    [Fact]
    public async Task Discount_lists_need_the_prices_permissions()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var list = await PostAsync<DiscountListDto>(adminClient, Lists, new SaveDiscountListRequest("Yetki"));
        var range = await PostAsync<DiscountListRangeDto>(adminClient, Ranges, new SaveDiscountListRangeRequest(list.Id, 1m, 5m, 9m));

        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [PricesRead], Scope.Own, reader);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead], Scope.Own, outsider);
        using var readerClient = await LoginAsync(reader);
        using var outsiderClient = await LoginAsync(outsider);

        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync(Lists)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"{Ranges}?discountListId={list.Id}")).StatusCode);
        await AssertStatusAsync(readerClient.PostAsJsonAsync(Lists, new SaveDiscountListRequest("Yasak")), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.PutAsJsonAsync($"{Lists}/{list.Id}", new SaveDiscountListRequest("Yasak", Version: list.Version)), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.DeleteAsync($"{Lists}/{list.Id}?version={list.Version}"), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.PostAsJsonAsync(Ranges, new SaveDiscountListRangeRequest(list.Id, 20m, 5m, 30m)), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.DeleteAsync($"{Ranges}/{range.Id}?version={range.Version}"), HttpStatusCode.Forbidden);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync(Lists)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"{Ranges}?discountListId={list.Id}")).StatusCode);
    }

    private static SavePriceListItemRequest Item(Guid listId, Guid productId, Guid discountListId) =>
        new(listId, productId, 1m, 10m, DiscountListId: discountListId);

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
