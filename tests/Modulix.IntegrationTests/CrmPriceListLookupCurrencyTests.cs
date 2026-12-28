using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Lookups;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Fırsat ve teklif formundaki fiyat listesi seçicisi yalnızca yayımlanmış listeleri getirir ve belgenin para birimine göre süzülür
/// (<c>parentValue</c>): mutlu yol, geçersiz değer,
/// tenant izolasyonu ve yetki. Uyuşmayan listenin kayıtta reddedilmesi OpportunityLineTests'te denetlenir.
/// </summary>
public class CrmPriceListLookupCurrencyTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly string[] NoPricePermissions = [CompaniesRead, OpportunitiesRead, OpportunitiesWrite, QuotesRead, QuotesWrite];

    [Theory]
    [InlineData("crm.opportunity.price-list")]
    [InlineData("crm.quote.price-list")]
    public async Task Price_list_lookup_returns_only_lists_in_the_given_currency(string key)
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var lira = await CreateListAsync(admin, "TL liste", "TRY");
        var dollar = await CreateListAsync(admin, "Dolar liste", "USD");

        Assert.Equal([dollar.Id], (await SearchAsync(admin, key, "USD")).Items.Select(i => i.Id));
        Assert.Equal([lira.Id], (await SearchAsync(admin, key, " try ")).Items.Select(i => i.Id));
        Assert.Equal(new[] { lira.Id, dollar.Id }.Order(), (await SearchAsync(admin, key, null)).Items.Select(i => i.Id).Order());
    }

    [Theory]
    [InlineData("crm.opportunity.price-list")]
    [InlineData("crm.quote.price-list")]
    public async Task Price_list_lookup_returns_only_published_lists(string key)
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        await CreateDraftListAsync(admin, "Taslak liste", "USD");
        var published = await CreateListAsync(admin, "Yayımlanmış liste", "USD");
        var archived = await CreateListAsync(admin, "Arşiv liste", "USD");
        await SetStatusAsync(admin, archived, "Archived");

        Assert.Equal([published.Id], (await SearchAsync(admin, key, "USD")).Items.Select(i => i.Id));
        Assert.Equal([published.Id], (await SearchAsync(admin, key, null)).Items.Select(i => i.Id));
    }

    [Fact]
    public async Task Invalid_currency_value_is_rejected_and_unknown_currency_returns_nothing()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        await CreateListAsync(admin, "TL liste", "TRY");

        var invalid = await admin.GetAsync("/api/lookups/crm.opportunity.price-list/search?parentValue=XX");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Empty((await SearchAsync(admin, "crm.opportunity.price-list", "ZZZ")).Items);
    }

    [Fact]
    public async Task Price_list_lookup_never_returns_another_tenants_lists()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        await CreateListAsync(adminA, "A'nın listesi", "USD");

        Assert.Empty((await SearchAsync(adminB, "crm.opportunity.price-list", "USD")).Items);
        Assert.Empty((await SearchAsync(adminB, "crm.quote.price-list", "USD")).Items);
    }

    [Fact]
    public async Task Price_list_lookup_needs_permission_to_read_prices()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var noPrices = await LoginAsync(s.NoPrices);
        await CreateListAsync(admin, "Yetkili liste", "USD");

        Assert.Equal(HttpStatusCode.Forbidden, (await noPrices.GetAsync("/api/lookups/crm.opportunity.price-list/search?parentValue=USD")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noPrices.GetAsync("/api/lookups/crm.quote.price-list/search?parentValue=USD")).StatusCode);
    }

    private async Task<(ModulixUser Admin, ModulixUser NoPrices)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var noPrices = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, NoPricePermissions, Scope.All, noPrices);
        return (admin, noPrices);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    // Yayım en az bir kalem ister: listeye yeni bir ürün fiyatı eklenip yayımlanır.
    private static async Task<PriceListDto> CreateListAsync(HttpClient client, string name, string currency)
    {
        var list = await CreateDraftListAsync(client, name, currency);
        var code = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest(code, code, "count"));
        var product = await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest(code, code, unit.Id, Status: "Active"));
        await PostAsync<PriceListItemDto>(client, "/api/crm/price-list-items", new SavePriceListItemRequest(list.Id, product.Id, 1m, 100m));
        return await SetStatusAsync(client, list, "Published");
    }

    private static Task<PriceListDto> CreateDraftListAsync(HttpClient client, string name, string currency) =>
        PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest(name, currency));

    private static async Task<PriceListDto> SetStatusAsync(HttpClient client, PriceListDto list, string status)
    {
        var response = await client.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}",
            new SavePriceListRequest(list.Name, list.Currency, list.Scope, list.CompanyId, list.Segment, list.ValidFrom, list.ValidTo, status, list.TierMethod, list.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PriceListDto>())!;
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object request)
    {
        var response = await client.PostAsJsonAsync(url, request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<LookupPageDto> SearchAsync(HttpClient client, string key, string? currency)
    {
        var url = $"/api/lookups/{key}/search?page=1{(currency is null ? string.Empty : $"&parentValue={Uri.EscapeDataString(currency)}")}";
        var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<LookupPageDto>())!;
    }
}
