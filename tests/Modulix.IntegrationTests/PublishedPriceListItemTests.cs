using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>Yayımlanmış fiyat listesinde satır düzenleme: mutlu yol, doğrulama, tenant izolasyonu, yetki ve denetim kaydı.</summary>
public class PublishedPriceListItemTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Items = "/api/crm/price-list-items";

    private static readonly string[] ReadOnlyPrices = [ProductsRead, PricesRead];

    [Fact]
    public async Task Lines_of_a_published_list_can_be_added_changed_and_deleted_and_calculation_uses_the_new_price()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (list, product, line) = await PublishedListAsync(admin);

        var other = await ProductAsync(admin, "P-2", product.BaseUnitId);
        var added = await PostAsync<PriceListItemDto>(admin, Items, new SavePriceListItemRequest(list.Id, other.Id, 1m, 50m));
        Assert.Equal(50m, await PriceAsync(admin, other.Id));

        var updated = await admin.PutAsJsonAsync($"{Items}/{line.Id}", new SavePriceListItemRequest(list.Id, product.Id, 1m, 120m, Version: line.Version));
        Assert.True(updated.StatusCode == HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        Assert.Equal(120m, await PriceAsync(admin, product.Id));

        Assert.True((await admin.DeleteAsync($"{Items}/{added.Id}?version={added.Version}")).IsSuccessStatusCode);
        var missing = await admin.PostAsJsonAsync("/api/crm/pricing/calculate", new PriceCalculationRequestDto(other.Id, 1m, "TRY"));
        Assert.Equal("price-not-found", (await missing.Content.ReadFromJsonAsync<PriceCalculationErrorDto>())!.Code);
    }

    [Fact]
    public async Task Percentage_line_added_to_a_published_list_is_priced_on_save()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (list, product, _) = await PublishedListAsync(admin);
        var costed = await PostAsync<ProductDto>(admin, "/api/crm/products",
            new SaveProductRequest("P-2", "Maliyetli", product.BaseUnitId, Status: "Active", Cost: 100m, CostCurrency: "TRY"));

        var added = await PostAsync<PriceListItemDto>(admin, Items,
            new SavePriceListItemRequest(list.Id, costed.Id, 1m, 0m, PricingMethod: "MarkupCurrentCost", CostPercent: 25m));

        Assert.Equal(125m, added.UnitPrice);
        Assert.Equal(125m, await PriceAsync(admin, costed.Id));
    }

    [Fact]
    public async Task Last_line_of_a_published_list_cannot_be_deleted()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (_, _, line) = await PublishedListAsync(admin);

        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Items}/{line.Id}?version={line.Version}")).StatusCode);
    }

    [Fact]
    public async Task Lines_of_an_archived_list_cannot_change()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (list, product, line) = await PublishedListAsync(admin);
        await SetStatusAsync(admin, list, "Archived");

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PostAsJsonAsync(Items, new SavePriceListItemRequest(list.Id, product.Id, 10m, 90m))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PutAsJsonAsync($"{Items}/{line.Id}", new SavePriceListItemRequest(list.Id, product.Id, 1m, 90m, Version: line.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Items}/{line.Id}?version={line.Version}")).StatusCode);
    }

    [Fact]
    public async Task A_line_cannot_be_moved_to_another_list()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (_, product, line) = await PublishedListAsync(admin);
        var draft = await PostAsync<PriceListDto>(admin, "/api/crm/price-lists", new SavePriceListRequest("Taslak"));

        var moved = await admin.PutAsJsonAsync($"{Items}/{line.Id}", new SavePriceListItemRequest(draft.Id, product.Id, 1m, 100m, Version: line.Version));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, moved.StatusCode);
        Assert.Contains("priceListId", await moved.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Middle_band_of_a_published_graduated_list_cannot_be_deleted()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (_, _, middle) = await GraduatedListAsync(admin);

        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Items}/{middle.Id}?version={middle.Version}")).StatusCode);
    }

    [Fact]
    public async Task Cost_based_line_of_a_published_list_cannot_be_changed_or_read_without_the_cost_permission()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (list, product, _) = await PublishedListAsync(admin);
        var costed = await PostAsync<ProductDto>(admin, "/api/crm/products",
            new SaveProductRequest("P-2", "Maliyetli", product.BaseUnitId, Status: "Active", Cost: 100m, CostCurrency: "TRY"));
        var line = await PostAsync<PriceListItemDto>(admin, Items,
            new SavePriceListItemRequest(list.Id, costed.Id, 1m, 0m, PricingMethod: "MarkupCurrentCost", CostPercent: 25m));
        var writer = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [PricesRead, PricesWrite, ProductsRead], Scope.All, writer);
        using var noCost = await LoginAsync(writer);

        foreach (var method in new[] { "MarkupCurrentCost", "Amount" })
        {
            var response = await noCost.PutAsJsonAsync($"{Items}/{line.Id}",
                new SavePriceListItemRequest(list.Id, costed.Id, 1m, 10m, PricingMethod: method, Version: line.Version));
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{method}: {response.StatusCode} {body}");
            Assert.Contains("pricingMethod", body);
        }

        var seen = (await noCost.GetFromJsonAsync<PriceListItemDto>($"{Items}/{line.Id}"))!;
        Assert.Null(seen.CostPercent);
        Assert.Null(seen.Percent);
        var stored = (await admin.GetFromJsonAsync<PriceListItemDto>($"{Items}/{line.Id}"))!;
        Assert.Equal("MarkupCurrentCost", stored.PricingMethod);
        Assert.Equal(25m, stored.CostPercent);
        Assert.Equal(125m, stored.UnitPrice);
    }

    [Fact]
    public async Task A_band_of_a_published_graduated_list_cannot_be_changed_to_leave_a_gap()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (list, product, middle) = await GraduatedListAsync(admin);

        var response = await admin.PutAsJsonAsync($"{Items}/{middle.Id}",
            new SavePriceListItemRequest(list.Id, product.Id, 10m, 90m, 15m, Version: middle.Version));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("minQuantity", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Middle_band_of_a_published_graduated_list_cannot_be_moved_to_another_product()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (list, product, middle) = await GraduatedListAsync(admin);
        var other = await ProductAsync(admin, "P-2", product.BaseUnitId);

        var response = await admin.PutAsJsonAsync($"{Items}/{middle.Id}",
            new SavePriceListItemRequest(list.Id, other.Id, 10m, 90m, 20m, Version: middle.Version));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("productId", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Header_of_a_published_list_stays_locked()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (list, _, _) = await PublishedListAsync(admin);

        var renamed = await admin.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}", Save(list) with { Name = "Yeni ad" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, renamed.StatusCode);
    }

    [Fact]
    public async Task Another_tenant_cannot_add_change_or_delete_lines()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var (list, product, line) = await PublishedListAsync(adminA);

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await adminB.PostAsJsonAsync(Items, new SavePriceListItemRequest(list.Id, product.Id, 10m, 1m))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await adminB.PutAsJsonAsync($"{Items}/{line.Id}", new SavePriceListItemRequest(list.Id, product.Id, 1m, 1m, Version: line.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.DeleteAsync($"{Items}/{line.Id}?version={line.Version}")).StatusCode);
        Assert.Equal(100m, await PriceAsync(adminA, product.Id));
    }

    [Fact]
    public async Task Changing_lines_requires_the_price_write_permission()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var reader = await LoginAsync(s.Reader);
        var (list, product, line) = await PublishedListAsync(admin);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await reader.PostAsJsonAsync(Items, new SavePriceListItemRequest(list.Id, product.Id, 10m, 90m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await reader.PutAsJsonAsync($"{Items}/{line.Id}", new SavePriceListItemRequest(list.Id, product.Id, 1m, 90m, Version: line.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Items}/{line.Id}?version={line.Version}")).StatusCode);
    }

    [Fact]
    public async Task Updating_a_published_line_is_audited()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (list, product, line) = await PublishedListAsync(admin);
        var before = await AuditCountAsync(admin);

        var updated = await admin.PutAsJsonAsync($"{Items}/{line.Id}", new SavePriceListItemRequest(list.Id, product.Id, 1m, 120m, Version: line.Version));

        Assert.True(updated.StatusCode == HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        Assert.Equal(before + 1, await AuditCountAsync(admin));
    }

    private static async Task<int> AuditCountAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<AuditPageResponse>("/api/audit?entityKey=crm.price-list-item"))!.TotalCount;

    private static async Task<(PriceListDto List, ProductDto Product, PriceListItemDto Line)> PublishedListAsync(HttpClient client)
    {
        var unit = await UnitAsync(client);
        var product = await ProductAsync(client, "P-1", unit.Id);
        var list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Genel"));
        var line = await PostAsync<PriceListItemDto>(client, Items, new SavePriceListItemRequest(list.Id, product.Id, 1m, 100m));
        return (await SetStatusAsync(client, list, "Published"), product, line);
    }

    // 1-10, 10-20 ve 20 üzeri bantlı yayımlanmış kademeli liste; orta bandı döner.
    private static async Task<(PriceListDto List, ProductDto Product, PriceListItemDto Middle)> GraduatedListAsync(HttpClient client)
    {
        var unit = await UnitAsync(client);
        var product = await ProductAsync(client, "P-1", unit.Id);
        var list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Kademeli", TierMethod: "Graduated"));
        await PostAsync<PriceListItemDto>(client, Items, new SavePriceListItemRequest(list.Id, product.Id, 1m, 100m, 10m));
        var middle = await PostAsync<PriceListItemDto>(client, Items, new SavePriceListItemRequest(list.Id, product.Id, 10m, 90m, 20m));
        await PostAsync<PriceListItemDto>(client, Items, new SavePriceListItemRequest(list.Id, product.Id, 20m, 80m));
        return (await SetStatusAsync(client, list, "Published"), product, middle);
    }

    private static Task<MeasureUnitDto> UnitAsync(HttpClient client) =>
        PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));

    private static Task<ProductDto> ProductAsync(HttpClient client, string code, Guid unitId) =>
        PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest(code, $"Ürün {code}", unitId, Status: "Active"));

    private static SavePriceListRequest Save(PriceListDto l) => new(
        l.Name, l.Currency, l.Scope, l.CompanyId, l.Segment, l.ValidFrom, l.ValidTo, l.Status, l.TierMethod, l.Version);

    private static async Task<PriceListDto> SetStatusAsync(HttpClient client, PriceListDto list, string status)
    {
        var response = await client.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}", Save(list) with { Status = status });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PriceListDto>())!;
    }

    private static async Task<decimal> PriceAsync(HttpClient client, Guid productId)
    {
        var response = await client.PostAsJsonAsync("/api/crm/pricing/calculate", new PriceCalculationRequestDto(productId, 1m, "TRY"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PriceCalculationDto>())!.ListTotal;
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin, ModulixUser Reader)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, ReadOnlyPrices, Scope.All, reader);
        return (tenant, admin, reader);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
