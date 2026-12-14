using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// İlişkili ürünler ve paket bileşeni zorunluluğu (katalog dilimi 4): ilişki CRUD'u, doğrulamalar (yinelenen, kendine, ters TwoWay),
/// öneri ucu (tür grubu, yön, geçerlilik, satışa kapalı eleme), isteğe bağlı bileşen, tenant izolasyonu ve yetki.
/// </summary>
public class ProductRelationshipTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Relations = "/api/crm/product-relationships";
    private const string Components = "/api/crm/product-components";

    [Fact]
    public async Task Four_relationship_types_are_returned_grouped_and_respect_direction_validity_and_sellability()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        Guid unit = await NewUnitAsync(client);
        ProductDto a = await NewProductAsync(client, unit, "A");
        ProductDto up = await NewProductAsync(client, unit, "UP");
        ProductDto cross = await NewProductAsync(client, unit, "CROSS");
        ProductDto acc = await NewProductAsync(client, unit, "ACC");
        ProductDto sub = await NewProductAsync(client, unit, "SUB");

        await PostAsync<ProductRelationshipDto>(client, Relations, new SaveProductRelationshipRequest(a.Id, up.Id, "UpSell"));
        await PostAsync<ProductRelationshipDto>(client, Relations, new SaveProductRelationshipRequest(a.Id, cross.Id, "CrossSell"));
        await PostAsync<ProductRelationshipDto>(client, Relations, new SaveProductRelationshipRequest(a.Id, acc.Id, "Accessory"));
        await PostAsync<ProductRelationshipDto>(client, Relations, new SaveProductRelationshipRequest(a.Id, sub.Id, "Substitute"));
        // Aynı (ürün, tür) için ikinci bir karşı ürün gruba eklenir; aynı ürün bir türde yalnız bir kez görünür.
        ProductDto cross2 = await NewProductAsync(client, unit, "CROSS2");
        await PostAsync<ProductRelationshipDto>(client, Relations, new SaveProductRelationshipRequest(a.Id, cross2.Id, "CrossSell"));

        RelatedProductsDto related = await RelatedAsync(client, a.Id);
        Assert.Equal(["UpSell", "CrossSell", "Accessory", "Substitute"], related.Groups.Select(g => g.Type));
        Assert.Equal(["CROSS", "CROSS2"], related.Groups.Single(g => g.Type == "CrossSell").Items.Select(i => i.Code));
        Assert.All(related.Groups.SelectMany(g => g.Items), i => Assert.Equal("Forward", i.Direction));

        // OneWay: karşı ürünün önerisinde A görünmez.
        Assert.Empty((await RelatedAsync(client, up.Id)).Groups);

        // TwoWay: B'nin önerisinde A görünür.
        ProductDto b = await NewProductAsync(client, unit, "B");
        await PostAsync<ProductRelationshipDto>(client, Relations, new SaveProductRelationshipRequest(a.Id, b.Id, "CrossSell", "TwoWay"));
        RelatedProductsDto fromB = await RelatedAsync(client, b.Id);
        RelatedProductItemDto reverse = Assert.Single(Assert.Single(fromB.Groups).Items);
        Assert.Equal(("A", "Reverse"), (reverse.Code, reverse.Direction));

        // Geçerlilik: dün biten öneride yok, bugün biten var (kayıt durur).
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
        ProductDto old = await NewProductAsync(client, unit, "OLD");
        ProductDto edge = await NewProductAsync(client, unit, "EDGE");
        ProductRelationshipDto oldRelation = await PostAsync<ProductRelationshipDto>(client, Relations,
            new SaveProductRelationshipRequest(a.Id, old.Id, "Accessory", ValidTo: today.AddDays(-1)));
        await PostAsync<ProductRelationshipDto>(client, Relations, new SaveProductRelationshipRequest(a.Id, edge.Id, "Accessory", ValidTo: today));
        List<string> accessories = (await RelatedAsync(client, a.Id)).Groups.Single(g => g.Type == "Accessory").Items.Select(i => i.Code).ToList();
        Assert.Contains("EDGE", accessories);
        Assert.DoesNotContain("OLD", accessories);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Relations}/{oldRelation.Id}")).StatusCode);

        // Karşı ürün satışa kapalı (taslak) ise öneride yok, kayıt durur.
        ProductDto draft = await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("DRAFT", "Taslak", unit));
        ProductRelationshipDto draftRelation = await PostAsync<ProductRelationshipDto>(client, Relations,
            new SaveProductRelationshipRequest(a.Id, draft.Id, "Substitute"));
        Assert.DoesNotContain(
            (await RelatedAsync(client, a.Id)).Groups.Single(g => g.Type == "Substitute").Items, i => i.Code == "DRAFT");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Relations}/{draftRelation.Id}")).StatusCode);

        // İlişki bağı olan taslak ürün silinemez (409); bağ kalkınca silinir.
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/crm/products/{draft.Id}?version={draft.Version}")).StatusCode);
        Assert.True((await client.DeleteAsync($"{Relations}/{draftRelation.Id}?version={draftRelation.Version}")).IsSuccessStatusCode);
        Assert.True((await client.DeleteAsync($"/api/crm/products/{draft.Id}?version={draft.Version}")).IsSuccessStatusCode);

        // Düzenleme ve silme.
        ProductRelationshipDto edited = await ReadAsync<ProductRelationshipDto>(
            await client.PutAsJsonAsync($"{Relations}/{oldRelation.Id}", new SaveProductRelationshipRequest(a.Id, old.Id, "Accessory", ValidTo: today.AddDays(5), Version: oldRelation.Version)));
        Assert.Contains("OLD", (await RelatedAsync(client, a.Id)).Groups.Single(g => g.Type == "Accessory").Items.Select(i => i.Code));
        Assert.True((await client.DeleteAsync($"{Relations}/{edited.Id}?version={edited.Version}")).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Optional_components_are_saved_read_and_do_not_change_the_package_price()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        Guid unit = await NewUnitAsync(client);
        ProductDto package = await NewProductAsync(client, unit, "PKT");
        ProductDto required = await NewProductAsync(client, unit, "REQ");
        ProductDto optional = await NewProductAsync(client, unit, "OPT");

        ProductComponentDto defaulted = await PostAsync<ProductComponentDto>(client, Components, new SaveProductComponentRequest(package.Id, required.Id, 1m));
        ProductComponentDto flagged = await PostAsync<ProductComponentDto>(client, Components, new SaveProductComponentRequest(package.Id, optional.Id, 2m, IsOptional: true));
        Assert.False(defaulted.IsOptional);
        Assert.True(flagged.IsOptional);
        Assert.True((await client.GetFromJsonAsync<ProductComponentDto>($"{Components}/{flagged.Id}"))!.IsOptional);

        PriceListDto list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Genel"));
        await PostAsync<PriceListItemDto>(client, "/api/crm/price-list-items", new SavePriceListItemRequest(list.Id, package.Id, 1m, 500m));
        var publish = await client.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}",
            new SavePriceListRequest(list.Name, list.Currency, list.Scope, list.CompanyId, list.Segment, list.ValidFrom, list.ValidTo, "Published", list.TierMethod, list.Version));
        Assert.Equal(HttpStatusCode.OK, publish.StatusCode);

        PriceCalculationDto before = await CalculateAsync(client, package.Id);
        Assert.Equal(new[] { ("REQ", false), ("OPT", true) }.OrderBy(x => x.Item1), before.Components.Select(c => (c.Code, c.IsOptional)).OrderBy(x => x.Code));

        // Zorunluluğu çevirmek paket fiyatını değiştirmez.
        var flip = await client.PutAsJsonAsync($"{Components}/{defaulted.Id}",
            new SaveProductComponentRequest(package.Id, required.Id, 1m, defaulted.Version, IsOptional: true));
        Assert.Equal(HttpStatusCode.OK, flip.StatusCode);
        PriceCalculationDto after = await CalculateAsync(client, package.Id);
        Assert.All(after.Components, c => Assert.True(c.IsOptional));
        Assert.Equal((before.ListTotal, before.Net, before.Gross), (after.ListTotal, after.Net, after.Gross));
    }

    [Fact]
    public async Task Invalid_relationships_are_rejected_with_422()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        Guid unit = await NewUnitAsync(client);
        ProductDto a = await NewProductAsync(client, unit, "A");
        ProductDto b = await NewProductAsync(client, unit, "B");
        ProductDto c = await NewProductAsync(client, unit, "C");

        await PostAsync<ProductRelationshipDto>(client, Relations, new SaveProductRelationshipRequest(a.Id, b.Id, "UpSell"));
        await AssertStatusAsync(client.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(a.Id, b.Id, "UpSell", "TwoWay")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(a.Id, a.Id, "UpSell")), HttpStatusCode.UnprocessableEntity);

        // Ters yön: mevcut OneWay A→B varken ters TwoWay B→A reddedilir; ters OneWay serbesttir.
        await AssertStatusAsync(client.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(b.Id, a.Id, "UpSell", "TwoWay")), HttpStatusCode.UnprocessableEntity);
        await PostAsync<ProductRelationshipDto>(client, Relations, new SaveProductRelationshipRequest(b.Id, a.Id, "UpSell"));

        // Mevcut TwoWay A→C varken ters ekleme (OneWay de) reddedilir.
        await PostAsync<ProductRelationshipDto>(client, Relations, new SaveProductRelationshipRequest(a.Id, c.Id, "CrossSell", "TwoWay"));
        await AssertStatusAsync(client.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(c.Id, a.Id, "CrossSell")), HttpStatusCode.UnprocessableEntity);

        await AssertStatusAsync(client.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(a.Id, c.Id, "Bogus")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(a.Id, c.Id, "Accessory", "Both")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(a.Id, Guid.NewGuid(), "Accessory")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(Guid.NewGuid(), a.Id, "Accessory")), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Relationships_never_cross_tenants()
    {
        var (_, adminA) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        Guid unitA = await NewUnitAsync(clientA);
        Guid unitB = await NewUnitAsync(clientB);
        ProductDto a1 = await NewProductAsync(clientA, unitA, "A1");
        ProductDto a2 = await NewProductAsync(clientA, unitA, "A2");
        ProductDto b1 = await NewProductAsync(clientB, unitB, "B1");
        ProductRelationshipDto relation = await PostAsync<ProductRelationshipDto>(clientA, Relations, new SaveProductRelationshipRequest(a1.Id, a2.Id, "UpSell"));

        // B, A'nın ürününe ilişki kuramaz (hem ürün hem ilişkili ürün olarak).
        await AssertStatusAsync(clientB.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(a1.Id, b1.Id, "UpSell")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(clientB.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(b1.Id, a1.Id, "UpSell")), HttpStatusCode.UnprocessableEntity);

        // B, A'nın ilişkisini göremez, değiştiremez, silemez; öneri ucu 404 döner.
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Relations}/{relation.Id}")).StatusCode);
        await AssertStatusAsync(clientB.PutAsJsonAsync($"{Relations}/{relation.Id}",
            new SaveProductRelationshipRequest(a1.Id, a2.Id, "CrossSell", Version: relation.Version)), HttpStatusCode.NotFound);
        await AssertStatusAsync(clientB.DeleteAsync($"{Relations}/{relation.Id}?version={relation.Version}"), HttpStatusCode.NotFound);
        Assert.Equal(0, (await clientB.GetFromJsonAsync<CrmPage<ProductRelationshipDto>>(Relations))!.TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/crm/products/{a1.Id}/related")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientA.GetAsync($"/api/crm/products/{Guid.NewGuid()}/related")).StatusCode);
    }

    [Fact]
    public async Task Relationships_need_the_products_permissions()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        Guid unit = await NewUnitAsync(adminClient);
        ProductDto a = await NewProductAsync(adminClient, unit, "A");
        ProductDto b = await NewProductAsync(adminClient, unit, "B");
        ProductRelationshipDto relation = await PostAsync<ProductRelationshipDto>(adminClient, Relations, new SaveProductRelationshipRequest(a.Id, b.Id, "UpSell"));

        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ProductsRead], Scope.Own, reader);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead], Scope.Own, outsider);
        using var readerClient = await LoginAsync(reader);
        using var outsiderClient = await LoginAsync(outsider);

        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync(Relations)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"/api/crm/products/{a.Id}/related")).StatusCode);
        await AssertStatusAsync(readerClient.PostAsJsonAsync(Relations, new SaveProductRelationshipRequest(b.Id, a.Id, "CrossSell")), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.PutAsJsonAsync($"{Relations}/{relation.Id}",
            new SaveProductRelationshipRequest(a.Id, b.Id, "CrossSell", Version: relation.Version)), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.DeleteAsync($"{Relations}/{relation.Id}?version={relation.Version}"), HttpStatusCode.Forbidden);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync(Relations)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"/api/crm/products/{a.Id}/related")).StatusCode);
    }

    private static async Task<RelatedProductsDto> RelatedAsync(HttpClient client, Guid productId)
    {
        var response = await client.GetAsync($"/api/crm/products/{productId}/related");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RelatedProductsDto>())!;
    }

    private static async Task<PriceCalculationDto> CalculateAsync(HttpClient client, Guid productId)
    {
        var response = await client.PostAsJsonAsync("/api/crm/pricing/calculate", new PriceCalculationRequestDto(productId, 1m, "TRY"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PriceCalculationDto>())!;
    }

    private static async Task<Guid> NewUnitAsync(HttpClient client) =>
        (await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"))).Id;

    private static Task<ProductDto> NewProductAsync(HttpClient client, Guid unitId, string code) =>
        PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest(code, $"Ürün {code}", unitId, Status: "Active"));

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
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
