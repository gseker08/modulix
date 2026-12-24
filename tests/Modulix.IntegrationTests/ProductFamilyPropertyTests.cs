using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Ürün ailesi özellikleri (katalog dilimi 5): özellik, seçenek ve geçersiz kılma CRUD'u, kalıtım (etkin uç), doğrulamalar,
/// silme kuralları, tenant izolasyonu ve yetki.
/// </summary>
public class ProductFamilyPropertyTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Categories = "/api/crm/product-categories";
    private const string Properties = "/api/crm/product-family-properties";
    private const string Options = "/api/crm/product-family-property-options";
    private const string Overrides = "/api/crm/product-family-property-overrides";

    [Fact]
    public async Task Effective_properties_combine_inherited_and_own_with_overrides()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        ProductCategoryDto root = await NewFamilyAsync(client, "Kök");
        ProductCategoryDto child = await NewFamilyAsync(client, "Alt", root.Id);

        ProductFamilyPropertyDto note = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Not", "Text", SortOrder: 1));
        ProductFamilyPropertyDto color = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Renk", "Choice", SortOrder: 2));
        ProductFamilyPropertyOptionDto red = await PostAsync<ProductFamilyPropertyOptionDto>(client, Options,
            new SaveProductFamilyPropertyOptionRequest(color.Id, "Kirmizi", 1));
        await PostAsync<ProductFamilyPropertyOptionDto>(client, Options, new SaveProductFamilyPropertyOptionRequest(color.Id, "Mavi", 2));

        // Choice varsayılanı oluşturmada verilemez; seçenekler eklendikten sonra güncellemeyle atanır.
        await AssertStatusAsync(client.PostAsJsonAsync(Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Boy", "Choice", DefaultValue: "x")), HttpStatusCode.UnprocessableEntity);
        ProductFamilyPropertyDto colorWithDefault = await ReadAsync<ProductFamilyPropertyDto>(await client.PutAsJsonAsync($"{Properties}/{color.Id}",
            new SaveProductFamilyPropertyRequest(root.Id, "Renk", "Choice", DefaultValue: red.Key, SortOrder: 2, Version: color.Version)));
        Assert.Equal(red.Key, colorWithDefault.DefaultValue);

        ProductFamilyPropertyDto own = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
            new SaveProductFamilyPropertyRequest(child.Id, "Ağırlık", "Decimal", SortOrder: 3));
        ProductFamilyPropertyOverrideDto overrideRow = await PostAsync<ProductFamilyPropertyOverrideDto>(client, Overrides,
            new SaveProductFamilyPropertyOverrideRequest(child.Id, note.Id, DefaultValue: "varsayilan", IsRequired: true));

        EffectiveFamilyPropertyDto[] childProps = await EffectiveAsync(client, child.Id);
        Assert.Equal(3, childProps.Length);
        EffectiveFamilyPropertyDto effNote = childProps.Single(p => p.PropertyId == note.Id);
        Assert.Equal(("Kök", true, true, overrideRow.Id), (effNote.SourceFamilyName, effNote.IsInherited, effNote.IsOverridden, effNote.OverrideId));
        Assert.Equal("varsayilan", effNote.DefaultValue);
        Assert.True(effNote.IsRequired);
        EffectiveFamilyPropertyDto effColor = childProps.Single(p => p.PropertyId == color.Id);
        Assert.Equal(("Kök", true, false, null), (effColor.SourceFamilyName, effColor.IsInherited, effColor.IsOverridden, effColor.OverrideId));
        Assert.Equal(red.Key, effColor.DefaultValue);
        Assert.Equal(2, effColor.Options.Count);
        EffectiveFamilyPropertyDto effOwn = childProps.Single(p => p.PropertyId == own.Id);
        Assert.Equal(("Alt", false, false), (effOwn.SourceFamilyName, effOwn.IsInherited, effOwn.IsOverridden));

        // Kök ailenin etkin ucunda alt ailenin özelliği ve override'ı görünmez.
        EffectiveFamilyPropertyDto[] rootProps = await EffectiveAsync(client, root.Id);
        Assert.Equal(2, rootProps.Length);
        EffectiveFamilyPropertyDto rootNote = rootProps.Single(p => p.PropertyId == note.Id);
        Assert.False(rootNote.IsOverridden);
        Assert.False(rootNote.IsInherited);
        Assert.Null(rootNote.DefaultValue);
        Assert.False(rootNote.IsRequired);
    }

    [Fact]
    public async Task Invalid_family_property_requests_are_rejected()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        ProductCategoryDto root = await NewFamilyAsync(client, "Kök");
        ProductCategoryDto child = await NewFamilyAsync(client, "Alt", root.Id);
        ProductCategoryDto grandChild = await NewFamilyAsync(client, "Torun", child.Id);
        ProductCategoryDto sibling = await NewFamilyAsync(client, "Kardeş", root.Id);
        ProductCategoryDto other = await NewFamilyAsync(client, "Başka");

        ProductFamilyPropertyDto text = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
            new SaveProductFamilyPropertyRequest(child.Id, "Renk", "Text"));

        // dataType güncellemede değişmez.
        await AssertStatusAsync(client.PutAsJsonAsync($"{Properties}/{text.Id}",
            new SaveProductFamilyPropertyRequest(child.Id, "Renk", "Integer", Version: text.Version)), HttpStatusCode.UnprocessableEntity);

        // Ata ve torunda aynı ad reddedilir; kardeş ailede kabul edilir.
        await AssertStatusAsync(client.PostAsJsonAsync(Properties, new SaveProductFamilyPropertyRequest(root.Id, "Renk", "Text")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Properties, new SaveProductFamilyPropertyRequest(grandChild.Id, "Renk", "Text")), HttpStatusCode.UnprocessableEntity);
        await PostAsync<ProductFamilyPropertyDto>(client, Properties, new SaveProductFamilyPropertyRequest(sibling.Id, "Renk", "Text"));

        // Değer doğrulamaları.
        await AssertStatusAsync(client.PostAsJsonAsync(Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Oran", "Decimal", DefaultValue: "1,123456")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Aralık", "Integer", MinValue: 10, MaxValue: 5)), HttpStatusCode.UnprocessableEntity);

        // Choice olmayan özelliğe seçenek eklenemez.
        await AssertStatusAsync(client.PostAsJsonAsync(Options, new SaveProductFamilyPropertyOptionRequest(text.Id, "Seçenek")), HttpStatusCode.UnprocessableEntity);

        // Geçersiz kılma: özelliğin kendi ailesine ve ata/kardeş ailelere yazılamaz; ikinci kayıt reddedilir.
        ProductFamilyPropertyDto rootProp = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Not", "Text"));
        await AssertStatusAsync(client.PostAsJsonAsync(Overrides,
            new SaveProductFamilyPropertyOverrideRequest(root.Id, rootProp.Id, IsRequired: true)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Overrides,
            new SaveProductFamilyPropertyOverrideRequest(other.Id, rootProp.Id, IsRequired: true)), HttpStatusCode.UnprocessableEntity);
        await PostAsync<ProductFamilyPropertyOverrideDto>(client, Overrides,
            new SaveProductFamilyPropertyOverrideRequest(child.Id, rootProp.Id, IsRequired: true));
        await AssertStatusAsync(client.PostAsJsonAsync(Overrides,
            new SaveProductFamilyPropertyOverrideRequest(child.Id, rootProp.Id, IsHidden: true)), HttpStatusCode.UnprocessableEntity);

        // Varsayılan olan seçenek silinemez (409).
        ProductFamilyPropertyDto choice = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Beden", "Choice"));
        ProductFamilyPropertyOptionDto optionA = await PostAsync<ProductFamilyPropertyOptionDto>(client, Options,
            new SaveProductFamilyPropertyOptionRequest(choice.Id, "Küçük"));
        await ReadAsync<ProductFamilyPropertyDto>(await client.PutAsJsonAsync($"{Properties}/{choice.Id}",
            new SaveProductFamilyPropertyRequest(root.Id, "Beden", "Choice", DefaultValue: optionA.Key, Version: choice.Version)));
        await AssertStatusAsync(client.DeleteAsync($"{Options}/{optionA.Id}?version={optionA.Version}"), HttpStatusCode.Conflict);

        // Özelliği olan aile silinemez (409).
        await AssertStatusAsync(client.DeleteAsync($"{Categories}/{sibling.Id}?version={sibling.Version}"), HttpStatusCode.Conflict);

        // Başka dalda aynı adlı özellik varken o ailenin ata zincirine taşımak reddedilir.
        await PostAsync<ProductFamilyPropertyDto>(client, Properties, new SaveProductFamilyPropertyRequest(other.Id, "Not", "Text"));
        await AssertStatusAsync(client.PutAsJsonAsync($"{Categories}/{other.Id}",
            new SaveProductCategoryRequest(other.Name, root.Id, true, other.Version)), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Deleting_a_property_removes_its_options_and_overrides()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        ProductCategoryDto root = await NewFamilyAsync(client, "Kök");
        ProductCategoryDto child = await NewFamilyAsync(client, "Alt", root.Id);
        ProductFamilyPropertyDto choice = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Renk", "Choice"));
        ProductFamilyPropertyOptionDto option = await PostAsync<ProductFamilyPropertyOptionDto>(client, Options,
            new SaveProductFamilyPropertyOptionRequest(choice.Id, "Mavi"));
        ProductFamilyPropertyOverrideDto overrideRow = await PostAsync<ProductFamilyPropertyOverrideDto>(client, Overrides,
            new SaveProductFamilyPropertyOverrideRequest(child.Id, choice.Id, DefaultValue: option.Key));

        // Ailede özellik varken silinemez.
        await AssertStatusAsync(client.DeleteAsync($"{Categories}/{child.Id}?version={child.Version}"), HttpStatusCode.Conflict);

        Assert.True((await client.DeleteAsync($"{Properties}/{choice.Id}?version={choice.Version}")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Options}/{option.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Overrides}/{overrideRow.Id}")).StatusCode);
        Assert.Empty(await EffectiveAsync(client, child.Id));

        Assert.True((await client.DeleteAsync($"{Categories}/{child.Id}?version={child.Version}")).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Moving_a_family_away_from_the_owner_of_an_overridden_property_is_rejected()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        ProductCategoryDto root = await NewFamilyAsync(client, "Kök");
        ProductCategoryDto other = await NewFamilyAsync(client, "Diğer kök");
        ProductCategoryDto child = await NewFamilyAsync(client, "Alt", root.Id);
        ProductFamilyPropertyDto note = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Not", "Text"));
        ProductFamilyPropertyOverrideDto overrideRow = await PostAsync<ProductFamilyPropertyOverrideDto>(client, Overrides,
            new SaveProductFamilyPropertyOverrideRequest(child.Id, note.Id, DefaultValue: "x"));

        // Geçersiz kılınan özelliğin sahibi yeni üst zincirde değil: başka köke ya da köke taşıma reddedilir.
        await AssertStatusAsync(client.PutAsJsonAsync($"{Categories}/{child.Id}",
            new SaveProductCategoryRequest("Alt", other.Id, Version: child.Version)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PutAsJsonAsync($"{Categories}/{child.Id}",
            new SaveProductCategoryRequest("Alt", null, Version: child.Version)), HttpStatusCode.UnprocessableEntity);

        // Geçersiz kılma kaldırılınca taşınır.
        Assert.True((await client.DeleteAsync($"{Overrides}/{overrideRow.Id}?version={overrideRow.Version}")).IsSuccessStatusCode);
        Assert.True((await client.PutAsJsonAsync($"{Categories}/{child.Id}",
            new SaveProductCategoryRequest("Alt", other.Id, Version: child.Version))).IsSuccessStatusCode);
        Assert.Empty(await EffectiveAsync(client, child.Id));
    }

    [Fact]
    public async Task Family_properties_never_cross_tenants()
    {
        var (_, adminA) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        ProductCategoryDto familyA = await NewFamilyAsync(clientA, "A ailesi");
        ProductFamilyPropertyDto propertyA = await PostAsync<ProductFamilyPropertyDto>(clientA, Properties,
            new SaveProductFamilyPropertyRequest(familyA.Id, "Not", "Text"));

        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Categories}/{familyA.Id}/properties")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync($"{Categories}/{familyA.Id}/properties")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Properties}/{propertyA.Id}")).StatusCode);
        await AssertStatusAsync(clientB.PutAsJsonAsync($"{Properties}/{propertyA.Id}",
            new SaveProductFamilyPropertyRequest(familyA.Id, "Not", "Text", Version: propertyA.Version)), HttpStatusCode.NotFound);
        await AssertStatusAsync(clientB.DeleteAsync($"{Properties}/{propertyA.Id}?version={propertyA.Version}"), HttpStatusCode.NotFound);
        await AssertStatusAsync(clientB.PostAsJsonAsync(Properties, new SaveProductFamilyPropertyRequest(familyA.Id, "Yeni", "Text")), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(0, (await clientB.GetFromJsonAsync<CrmPage<ProductFamilyPropertyDto>>($"{Properties}?familyId={familyA.Id}"))!.TotalCount);
        Assert.Equal(0, (await clientB.GetFromJsonAsync<CrmPage<ProductFamilyPropertyDto>>(Properties))!.TotalCount);
        Assert.Equal(1, (await clientA.GetFromJsonAsync<CrmPage<ProductFamilyPropertyDto>>($"{Properties}?familyId={familyA.Id}"))!.TotalCount);
    }

    [Fact]
    public async Task Family_properties_need_the_products_permissions()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        ProductCategoryDto family = await NewFamilyAsync(adminClient, "Aile");
        ProductFamilyPropertyDto property = await PostAsync<ProductFamilyPropertyDto>(adminClient, Properties,
            new SaveProductFamilyPropertyRequest(family.Id, "Not", "Text"));

        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ProductsRead], Scope.Own, reader);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead], Scope.Own, outsider);
        using var readerClient = await LoginAsync(reader);
        using var outsiderClient = await LoginAsync(outsider);

        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync(Properties)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"{Properties}/{property.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"{Categories}/{family.Id}/properties")).StatusCode);
        await AssertStatusAsync(readerClient.PostAsJsonAsync(Properties, new SaveProductFamilyPropertyRequest(family.Id, "Yeni", "Text")), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.PutAsJsonAsync($"{Properties}/{property.Id}",
            new SaveProductFamilyPropertyRequest(family.Id, "Not", "Text", Version: property.Version)), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.DeleteAsync($"{Properties}/{property.Id}?version={property.Version}"), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.PostAsJsonAsync(Options, new SaveProductFamilyPropertyOptionRequest(property.Id, "X")), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.PostAsJsonAsync(Overrides, new SaveProductFamilyPropertyOverrideRequest(family.Id, property.Id)), HttpStatusCode.Forbidden);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync(Properties)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"{Categories}/{family.Id}/properties")).StatusCode);
    }

    [Fact]
    public async Task Narrowing_a_limit_is_rejected_while_an_override_default_conflicts()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        ProductCategoryDto root = await NewFamilyAsync(client, "Kök");
        ProductCategoryDto second = await NewFamilyAsync(client, "Zeta", root.Id);
        ProductCategoryDto first = await NewFamilyAsync(client, "Beta", root.Id);
        ProductFamilyPropertyDto length = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Boy", "Integer", MinValue: 1, MaxValue: 100));
        ProductFamilyPropertyOverrideDto one = await PostAsync<ProductFamilyPropertyOverrideDto>(client, Overrides,
            new SaveProductFamilyPropertyOverrideRequest(second.Id, length.Id, DefaultValue: "80"));
        ProductFamilyPropertyOverrideDto two = await PostAsync<ProductFamilyPropertyOverrideDto>(client, Overrides,
            new SaveProductFamilyPropertyOverrideRequest(first.Id, length.Id, DefaultValue: "70"));

        SaveProductFamilyPropertyRequest Bounds(decimal min, decimal max, long version) =>
            new(root.Id, "Boy", "Integer", MinValue: min, MaxValue: max, Version: version);

        // İki aile çakışır: adlar tekil ve sıralı, hata değişen sınır alanında, veri değişmez.
        HttpResponseMessage rejected = await client.PutAsJsonAsync($"{Properties}/{length.Id}", Bounds(1, 50, length.Version));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        using (JsonDocument problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync()))
        {
            JsonElement errors = problem.RootElement.GetProperty("errors");
            Assert.Contains("Beta, Zeta", errors.GetProperty("maxValue")[0].GetString());
            Assert.False(errors.TryGetProperty("minValue", out _));
        }

        ProductFamilyPropertyDto unchanged = (await client.GetFromJsonAsync<ProductFamilyPropertyDto>($"{Properties}/{length.Id}"))!;
        Assert.Equal((100m, length.Version), (unchanged.MaxValue, unchanged.Version));
        await AssertStatusAsync(client.PutAsJsonAsync($"{Properties}/{length.Id}", Bounds(75, 100, length.Version)), HttpStatusCode.UnprocessableEntity);

        // Sınırı sağlayan daraltma ve genişletme geçer.
        ProductFamilyPropertyDto narrowed = await ReadAsync<ProductFamilyPropertyDto>(
            await client.PutAsJsonAsync($"{Properties}/{length.Id}", Bounds(1, 80, length.Version)));
        ProductFamilyPropertyDto widened = await ReadAsync<ProductFamilyPropertyDto>(
            await client.PutAsJsonAsync($"{Properties}/{length.Id}", Bounds(0, 200, narrowed.Version)));

        // Override silinince daraltma geçer.
        Assert.True((await client.DeleteAsync($"{Overrides}/{one.Id}?version={one.Version}")).IsSuccessStatusCode);
        Assert.True((await client.DeleteAsync($"{Overrides}/{two.Id}?version={two.Version}")).IsSuccessStatusCode);
        await ReadAsync<ProductFamilyPropertyDto>(await client.PutAsJsonAsync($"{Properties}/{length.Id}", Bounds(1, 50, widened.Version)));

        // Text: maxLength kaldırılınca etkin sınır varsayılana düşer, o da denetlenir.
        ProductFamilyPropertyDto note = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
            new SaveProductFamilyPropertyRequest(root.Id, "Not", "Text", MaxLength: 2000));
        await PostAsync<ProductFamilyPropertyOverrideDto>(client, Overrides,
            new SaveProductFamilyPropertyOverrideRequest(first.Id, note.Id, DefaultValue: new string('a', 1500)));
        await AssertStatusAsync(client.PutAsJsonAsync($"{Properties}/{note.Id}",
            new SaveProductFamilyPropertyRequest(root.Id, "Not", "Text", Version: note.Version)), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Limit_checks_ignore_other_tenants_and_need_the_write_permission()
    {
        var (tenantA, adminA) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);

        async Task<(SaveProductFamilyPropertyRequest Request, Guid Id)> SeedAsync(HttpClient client, string overrideValue)
        {
            ProductCategoryDto root = await NewFamilyAsync(client, "Kök");
            ProductCategoryDto child = await NewFamilyAsync(client, "Alt", root.Id);
            ProductFamilyPropertyDto property = await PostAsync<ProductFamilyPropertyDto>(client, Properties,
                new SaveProductFamilyPropertyRequest(root.Id, "Boy", "Integer", MinValue: 1, MaxValue: 100));
            await PostAsync<ProductFamilyPropertyOverrideDto>(client, Overrides,
                new SaveProductFamilyPropertyOverrideRequest(child.Id, property.Id, DefaultValue: overrideValue));
            return (new(root.Id, "Boy", "Integer", MinValue: 1, MaxValue: 50, Version: property.Version), property.Id);
        }

        var a = await SeedAsync(clientA, "30");
        var b = await SeedAsync(clientB, "80");

        var reader = await factory.CreateUserAsync(tenantA);
        await factory.CreateRoleAsync(tenantA.Id, [ProductsRead], Scope.Own, reader);
        using var readerClient = await LoginAsync(reader);
        await AssertStatusAsync(readerClient.PutAsJsonAsync($"{Properties}/{a.Id}", a.Request), HttpStatusCode.Forbidden);

        await AssertStatusAsync(clientA.PutAsJsonAsync($"{Properties}/{a.Id}", a.Request), HttpStatusCode.OK);
        await AssertStatusAsync(clientB.PutAsJsonAsync($"{Properties}/{b.Id}", b.Request), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Family_product_counts_cover_only_direct_products_of_the_own_tenant()
    {
        var (tenant, admin) = await SetUpAsync();
        var (_, otherAdmin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        using var otherClient = await LoginAsync(otherAdmin);
        ProductCategoryDto root = await NewFamilyAsync(client, "Kök");
        ProductCategoryDto child = await NewFamilyAsync(client, "Alt", root.Id);
        await NewFamilyAsync(client, "Boş", root.Id);
        MeasureUnitDto unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        Guid?[] families = [root.Id, root.Id, child.Id, child.Id, child.Id, null];
        for (int i = 0; i < families.Length; i++)
        {
            await PostAsync<ProductDto>(client, "/api/crm/products",
                new SaveProductRequest($"SAY-{i}", $"Ürün {i}", unit.Id, Status: i == 0 ? "Active" : "Draft", CategoryId: families[i]));
        }

        string url = $"{Categories}/product-counts";
        ProductCategoryProductCountDto[] counts = (await client.GetFromJsonAsync<ProductCategoryProductCountDto[]>(url))!;
        Assert.Equal(2, counts.Length);
        Assert.Equal(2, counts.Single(c => c.CategoryId == root.Id).Count);
        Assert.Equal(3, counts.Single(c => c.CategoryId == child.Id).Count);
        Assert.Empty((await otherClient.GetFromJsonAsync<ProductCategoryProductCountDto[]>(url))!);

        var outsider = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead], Scope.Own, outsider);
        using var outsiderClient = await LoginAsync(outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync(url)).StatusCode);
    }

    private static async Task<EffectiveFamilyPropertyDto[]> EffectiveAsync(HttpClient client, Guid familyId)
    {
        var response = await client.GetAsync($"{Categories}/{familyId}/properties");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<EffectiveFamilyPropertyDto[]>())!;
    }

    private static Task<ProductCategoryDto> NewFamilyAsync(HttpClient client, string name, Guid? parentId = null) =>
        PostAsync<ProductCategoryDto>(client, Categories, new SaveProductCategoryRequest(name, parentId));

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
