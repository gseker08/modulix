using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Customization;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>Fiyat listesinin müşteri grubu <c>crm.customer-group</c> seçim listesinden gelir; kayıtta duran eski serbest metin korunur.</summary>
public class CustomerGroupTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Lists = "/api/crm/price-lists";

    [Fact]
    public async Task Group_price_applies_for_the_selected_group()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        var list = await NewListAsync(admin, "Bayi listesi", "bayi");
        Assert.Equal("Bayi", list.Segment);

        await PublishWithPriceAsync(admin, list, product.Id, 80m);

        var price = await CalculateAsync(admin, new PriceCalculationRequestDto(product.Id, 1m, "TRY", Segment: "Bayi"));
        Assert.Equal(80m, price.ListTotal);
    }

    [Fact]
    public async Task Legacy_free_text_is_kept_applied_and_archived()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        var published = await PublishWithPriceAsync(admin, await NewListAsync(admin, "Eski bayi listesi", "Bayi"), product.Id, 70m);
        var draft = await NewListAsync(admin, "Eski toptan taslağı", "Kurumsal");

        // Seçim listesinden önce yazılmış değerler doğrudan veritabanında kurulur.
        await SetStoredSegmentAsync(s.TenantId, published.Id, "bayi");
        await SetStoredSegmentAsync(s.TenantId, draft.Id, "toptan");

        var price = await CalculateAsync(admin, new PriceCalculationRequestDto(product.Id, 1m, "TRY", Segment: "Bayi"));
        Assert.Equal(70m, price.ListTotal);

        var stored = (await admin.GetFromJsonAsync<PriceListDto>($"{Lists}/{published.Id}"))!;
        var archived = await PutAsync(admin, stored, Save(stored) with { Status = "Archived" });
        Assert.True(archived.StatusCode == HttpStatusCode.OK, await archived.Content.ReadAsStringAsync());

        var legacy = (await admin.GetFromJsonAsync<PriceListDto>($"{Lists}/{draft.Id}"))!;
        var renamed = await PutAsync(admin, legacy, Save(legacy) with { Name = "Eski toptan taslağı (yeni ad)" });
        Assert.True(renamed.StatusCode == HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync());
        Assert.Equal("toptan", (await renamed.Content.ReadFromJsonAsync<PriceListDto>())!.Segment);
    }

    [Fact]
    public async Task Unlisted_retired_or_empty_group_is_rejected()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CreateAsync(admin, "Listede yok", "hediye")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CreateAsync(admin, "Boş", " ")).StatusCode);

        await RetireAsync(admin, "Kurumsal");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CreateAsync(admin, "Pasif", "Kurumsal")).StatusCode);
    }

    [Fact]
    public async Task Retired_group_stays_on_records_that_already_carry_it()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        await PublishWithPriceAsync(admin, await NewListAsync(admin, "Kurumsal listesi", "Kurumsal"), product.Id, 60m);
        var draft = await NewListAsync(admin, "Kurumsal taslağı", "Kurumsal");
        var other = await NewListAsync(admin, "Bayi taslağı", "Bayi");

        await RetireAsync(admin, "Kurumsal");

        // Taslak hiç değiştirilmeden kaydedilir; değer korunur.
        var stored = (await admin.GetFromJsonAsync<PriceListDto>($"{Lists}/{draft.Id}"))!;
        var saved = await PutAsync(admin, stored, Save(stored));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        Assert.Equal("Kurumsal", (await saved.Content.ReadFromJsonAsync<PriceListDto>())!.Segment);

        // Pasif değer başka bir kayda yeni atanamaz; yayımlı liste uygulanmaya devam eder.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutAsync(admin, other, Save(other) with { Segment = "Kurumsal" })).StatusCode);
        var price = await CalculateAsync(admin, new PriceCalculationRequestDto(product.Id, 1m, "TRY", Segment: "Kurumsal"));
        Assert.Equal(60m, price.ListTotal);
    }

    [Fact]
    public async Task Read_only_licence_refuses_writing_a_group_list()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var list = await NewListAsync(admin, "Bayi listesi", "Bayi");

        await factory.SetEntitlementEndAsync(s.TenantId, "crm", DateTimeOffset.UtcNow.AddDays(-365));

        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync(admin, "Süresi dolmuş", "Bayi")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(admin, list, Save(list) with { Segment = "Kurumsal" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{Lists}/{list.Id}")).StatusCode);
    }

    [Fact]
    public async Task Another_tenants_group_is_not_accepted()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);

        var list = await GroupListAsync(adminA);
        var saved = await adminA.PutAsJsonAsync($"/api/customization/lists/{CrmLists.CustomerGroup}", new SaveChoiceListRequest(
            [.. list.Values.Select(v => new SaveChoiceValue(v.Key, v.Label, v.Category, v.Active)), new SaveChoiceValue(null, "Toptanci")]));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var key = (await saved.Content.ReadFromJsonAsync<ChoiceListDto>())!.Values.Single(v => v.Label == "Toptanci").Key;

        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(adminA, "A listesi", key)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CreateAsync(adminB, "B listesi", key)).StatusCode);
    }

    [Fact]
    public async Task Writing_a_group_list_requires_price_write_permission()
    {
        var s = await SetUpAsync();
        using var reader = await LoginAsync(s.Reader);

        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync(reader, "İzinsiz", "Bayi")).StatusCode);
    }

    private static async Task RetireAsync(HttpClient client, string key)
    {
        var list = await GroupListAsync(client);
        var saved = await client.PutAsJsonAsync($"/api/customization/lists/{CrmLists.CustomerGroup}", new SaveChoiceListRequest(
            [.. list.Values.Select(v => new SaveChoiceValue(v.Key, v.Label, v.Category, v.Key != key))]));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, string name, string segment) =>
        client.PostAsJsonAsync(Lists, new SavePriceListRequest(name, Scope: "Segment", Segment: segment));

    private static async Task<PriceListDto> NewListAsync(HttpClient client, string name, string segment) =>
        await ReadCreatedAsync<PriceListDto>(await CreateAsync(client, name, segment));

    private static async Task<ProductDto> NewProductAsync(HttpClient client)
    {
        var unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        return await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("P-1", "Ürün", unit.Id, Status: "Active"));
    }

    private static async Task<PriceListDto> PublishWithPriceAsync(HttpClient client, PriceListDto list, Guid productId, decimal price)
    {
        await PostAsync<PriceListItemDto>(client, "/api/crm/price-list-items", new SavePriceListItemRequest(list.Id, productId, 1m, price));
        var response = await PutAsync(client, list, Save(list) with { Status = "Published" });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PriceListDto>())!;
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, PriceListDto list, SavePriceListRequest request) =>
        client.PutAsJsonAsync($"{Lists}/{list.Id}", request);

    private static SavePriceListRequest Save(PriceListDto l) => new(
        l.Name, l.Currency, l.Scope, l.CompanyId, l.Segment, l.ValidFrom, l.ValidTo, l.Status, l.TierMethod, l.Version);

    private static async Task<PriceCalculationDto> CalculateAsync(HttpClient client, PriceCalculationRequestDto request)
    {
        var response = await client.PostAsJsonAsync("/api/crm/pricing/calculate", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PriceCalculationDto>())!;
    }

    private static async Task<ChoiceListDto> GroupListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<ChoiceListDto>>("/api/customization/lists"))!.Single(l => l.Key == CrmLists.CustomerGroup);

    private async Task SetStoredSegmentAsync(Guid tenantId, Guid listId, string segment)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [crm].[PriceLists] SET [Segment] = {segment} WHERE [Id] = {listId}"));
    }

    private async Task<(Guid TenantId, ModulixUser Admin, ModulixUser Reader)> SetUpAsync()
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

        await factory.CreateRoleAsync(tenant.Id, [PricesRead], Scope.All, reader);
        return (tenant.Id, admin, reader);
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body) =>
        await ReadCreatedAsync<T>(await client.PostAsJsonAsync(url, body));

    private static async Task<T> ReadCreatedAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
