using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Lookups;
using Modulix.Shared.Records;
using static Modulix.Modules.Warehouse.WarehouseModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0032 dilim 3c: stok kartı. Mutlu yol (oluşturma, varsayılan birim, GTİP normalleştirme ve baştaki sıfır, süzme, arama,
/// güncelleme, silme), doğrulama (kod biçimi ve benzersizliği, GTİP, birim, zorunlu alanlar), tenant izolasyonu ve yetki.
/// </summary>
public class WarehouseStockItemTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Items = "/api/records/warehouse.stock-item";
    private const string ProductLookup = "warehouse.stock-item.product";

    [Fact]
    public async Task Stock_item_is_created_with_default_unit_and_normalized_gtip_listed_filtered_updated_and_deleted()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        // Birim verilmezse listenin varsayılanı atanır; GTİP ayraçları atılır ve baştaki sıfır korunur (metin saklanır).
        var cocoa = await PostAsync(admin, new JsonObject { ["code"] = "KKO-001", ["name"] = "Kakao tozu", ["gtip"] = "1805.00.00.00.00" });
        Assert.Equal("Piece", cocoa.Values["unitKey"]!.GetValue<string>());
        Assert.Equal("180500000000", cocoa.Values["gtip"]!.GetValue<string>());
        var tea = await PostAsync(admin, new JsonObject { ["code"] = "CAY-002", ["name"] = "Siyah çay", ["unitKey"] = "Kilogram", ["gtip"] = "0902 30 00" });
        Assert.Equal("09023000", tea.Values["gtip"]!.GetValue<string>());
        var plain = await PostAsync(admin, new JsonObject { ["code"] = "AMB-003", ["name"] = "Ambalaj", ["isActive"] = false });
        Assert.Null(plain.Values["gtip"]);

        Assert.Equal([tea.Id], (await ListAsync(admin, "gtip=09")).Select(i => i.Id));
        Assert.Equal([cocoa.Id], (await ListAsync(admin, "gtip=1805")).Select(i => i.Id));
        Assert.Equal([tea.Id], (await ListAsync(admin, "unitKey=Kilogram")).Select(i => i.Id));
        Assert.Equal([plain.Id], (await ListAsync(admin, "isActive=false")).Select(i => i.Id));
        Assert.Equal([cocoa.Id], (await ListAsync(admin, "search=kakao")).Select(i => i.Id));
        Assert.Equal([tea.Id], (await ListAsync(admin, "search=0902")).Select(i => i.Id));
        Assert.Equal(["AMB-003", "CAY-002", "KKO-001"], (await ListAsync(admin, null)).Select(i => i.Values["code"]!.GetValue<string>()));

        // GTİP temizlenebilir; güncelleme sürümü artırır.
        var update = await admin.PutAsJsonAsync($"{Items}/{cocoa.Id}", new RecordWriteRequest(new JsonObject { ["name"] = "Kakao tozu 25 kg", ["gtip"] = null }, cocoa.Version));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updated = (await update.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal("Kakao tozu 25 kg", updated.Values["name"]!.GetValue<string>());
        Assert.Null(updated.Values["gtip"]);
        Assert.True(updated.Version > cocoa.Version);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Items}/{updated.Id}?version={updated.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{Items}/{updated.Id}")).StatusCode);
    }

    [Fact]
    public async Task Stock_item_code_gtip_unit_and_required_fields_are_validated()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        await PostAsync(admin, new JsonObject { ["code"] = "Sku-1", ["name"] = "İlk kart" });

        // Kod tenant içinde benzersizdir (büyük/küçük harf yok sayılır); biçim denetlenir.
        var duplicate = await ValidationProblemAsync(await admin.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = "SKU-1", ["name"] = "Çift" })));
        Assert.Equal(["Bu kod başka bir stok kartında kullanılıyor."], duplicate.Errors["code"]);
        var badCode = await ValidationProblemAsync(await admin.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = "SKU 2", ["name"] = "Boşluklu" })));
        Assert.Contains("code", badCode.Errors.Keys);

        // GTİP yalnızca rakam ve 6–14 hane; hata iletisi anlaşılırdır.
        var letters = await ValidationProblemAsync(await admin.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = "G1", ["name"] = "Harfli", ["gtip"] = "8471AB" })));
        Assert.Contains("rakam", letters.Errors["gtip"][0]);
        var tooShort = await ValidationProblemAsync(await admin.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = "G2", ["name"] = "Kısa", ["gtip"] = "8471" })));
        Assert.Contains("hane", tooShort.Errors["gtip"][0]);

        var unknownUnit = await ValidationProblemAsync(await admin.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = "U1", ["name"] = "Birimsiz", ["unitKey"] = "Uydurma" })));
        Assert.Equal(["Listede olmayan değer."], unknownUnit.Errors["unitKey"]);
        var missing = await ValidationProblemAsync(await admin.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["description"] = "x" })));
        Assert.Contains("code", missing.Errors.Keys);
        Assert.Contains("name", missing.Errors.Keys);

        // Güncellemede de aynı kurallar: başka kartın koduna geçilemez.
        var other = await PostAsync(admin, new JsonObject { ["code"] = "SKU-9", ["name"] = "Başka kart" });
        var clash = await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Items}/{other.Id}", new RecordWriteRequest(new JsonObject { ["code"] = "sku-1" }, other.Version)));
        Assert.Equal(["Bu kod başka bir stok kartında kullanılıyor."], clash.Errors["code"]);
    }

    [Fact]
    public async Task Tenants_cannot_see_each_others_stock_items_and_may_reuse_the_same_code()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var itemA = await PostAsync(adminA, new JsonObject { ["code"] = "ORTAK-1", ["name"] = "A kartı", ["gtip"] = "090230" });

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Items}/{itemA.Id}")).StatusCode);
        Assert.DoesNotContain(await ListAsync(adminB, null), i => i.Id == itemA.Id);
        Assert.Empty(await ListAsync(adminB, "gtip=0902"));
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PutAsJsonAsync($"{Items}/{itemA.Id}", new RecordWriteRequest(new JsonObject { ["name"] = "Sızıntı" }, itemA.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.DeleteAsync($"{Items}/{itemA.Id}?version={itemA.Version}")).StatusCode);

        // Benzersizlik TenantId ile birlikte tanımlıdır: B aynı kodla kendi kartını açar.
        var itemB = await PostAsync(adminB, new JsonObject { ["code"] = "ORTAK-1", ["name"] = "B kartı" });
        Assert.NotEqual(itemA.Id, itemB.Id);
        Assert.Equal("A kartı", (await adminA.GetFromJsonAsync<RecordResponse>($"{Items}/{itemA.Id}"))!.Values["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Stock_items_need_their_own_permission()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var reader = await LoginAsync(s.Reader);
        using var writer = await LoginAsync(s.Writer);
        using var facilityOnly = await LoginAsync(s.FacilityOnly);
        var item = await PostAsync(admin, new JsonObject { ["code"] = "YET-1", ["name"] = "Yetki kartı" });

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Items}/{item.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = "R-1", ["name"] = "Okuyucu" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Items}/{item.Id}", new RecordWriteRequest(new JsonObject { ["name"] = "x" }, item.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Items}/{item.Id}?version={item.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await writer.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = "W-1", ["name"] = "Yazıcı" }))).StatusCode);

        // Tesis izni stok kartı izni vermez.
        Assert.Equal(HttpStatusCode.Forbidden, (await facilityOnly.GetAsync(Items)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await facilityOnly.GetAsync("/api/records/warehouse.facility")).StatusCode);
    }

    [Fact]
    public async Task Stock_item_product_link_is_added_shared_by_cards_and_removed()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await CreateProductAsync(admin, "URN-1");

        var first = await PostAsync(admin, new JsonObject { ["code"] = "BAG-1", ["name"] = "Bağlı kart", ["productId"] = product.ToString() });
        Assert.Equal(product.ToString(), first.Values["productId"]!.GetValue<string>());
        var second = await PostAsync(admin, new JsonObject { ["code"] = "BAG-2", ["name"] = "Aynı ürün", ["productId"] = product.ToString() });
        Assert.Equal(product.ToString(), second.Values["productId"]!.GetValue<string>());
        var plain = await PostAsync(admin, new JsonObject { ["code"] = "BAG-3", ["name"] = "Bağsız kart" });
        Assert.Null(plain.Values["productId"]);

        var found = (await admin.GetFromJsonAsync<LookupPageDto>($"/api/lookups/{ProductLookup}/search?q=URN"))!;
        Assert.Equal([product], found.Items.Select(i => i.Id));

        var removed = await PutAsync(admin, first, new JsonObject { ["productId"] = null });
        Assert.Null(removed.Values["productId"]);
        var added = await PutAsync(admin, plain, new JsonObject { ["productId"] = product.ToString() });
        Assert.Equal(product.ToString(), added.Values["productId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Stock_item_product_link_rejects_unknown_and_other_tenants_products()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var productB = await CreateProductAsync(adminB, "B-URN");
        var item = await PostAsync(adminA, new JsonObject { ["code"] = "RET-1", ["name"] = "Kart" });

        foreach (var id in new[] { productB, Guid.NewGuid() })
        {
            var created = await ValidationProblemAsync(await adminA.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = "RET-2", ["name"] = "Ret", ["productId"] = id.ToString() })));
            Assert.Equal(["Ürün bulunamadı."], created.Errors["productId"]);
            var updated = await ValidationProblemAsync(await adminA.PutAsJsonAsync($"{Items}/{item.Id}", new RecordWriteRequest(new JsonObject { ["productId"] = id.ToString() }, item.Version)));
            Assert.Equal(["Ürün bulunamadı."], updated.Errors["productId"]);
        }

        var malformed = await ValidationProblemAsync(await adminA.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = "RET-3", ["name"] = "Ret", ["productId"] = "x" })));
        Assert.Contains("productId", malformed.Errors.Keys);
        Assert.Equal([item.Id], (await ListAsync(adminA, null)).Select(i => i.Id));
        Assert.Null((await adminA.GetFromJsonAsync<RecordResponse>($"{Items}/{item.Id}"))!.Values["productId"]);
        Assert.Empty((await adminA.GetFromJsonAsync<LookupPageDto>($"/api/lookups/{ProductLookup}/search?q=B-URN"))!.Items);
    }

    [Fact]
    public async Task Stock_item_product_link_needs_product_read_permission_for_a_new_value_only()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var writer = await LoginAsync(s.Writer);
        var product = await CreateProductAsync(admin, "IZN-URN");
        var other = await CreateProductAsync(admin, "IZN-URN-2");
        var linked = await PostAsync(admin, new JsonObject { ["code"] = "IZN-1", ["name"] = "Bağlı", ["productId"] = product.ToString() });

        var created = await ValidationProblemAsync(await writer.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = "IZN-2", ["name"] = "Yeni", ["productId"] = product.ToString() })));
        Assert.Contains("productId", created.Errors.Keys);
        var changed = await ValidationProblemAsync(await writer.PutAsJsonAsync($"{Items}/{linked.Id}", new RecordWriteRequest(new JsonObject { ["productId"] = other.ToString() }, linked.Version)));
        Assert.Contains("productId", changed.Errors.Keys);
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.GetAsync($"/api/lookups/{ProductLookup}/search")).StatusCode);

        // Değişmeyen değer yeniden denetlenmez; kart düzenlenebilir.
        var renamed = await PutAsync(writer, linked, new JsonObject { ["name"] = "Yeni ad", ["productId"] = product.ToString() });
        Assert.Equal(product.ToString(), renamed.Values["productId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Stock_item_product_link_is_kept_when_crm_is_closed_and_the_card_stays_editable()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await CreateProductAsync(admin, "KPL-URN");
        var other = await CreateProductAsync(admin, "KPL-URN-2");
        var linked = await PostAsync(admin, new JsonObject { ["code"] = "KPL-1", ["name"] = "Bağlı", ["productId"] = product.ToString() });

        await factory.SetModuleAsync(s.TenantId, "crm", enabled: false);

        var renamed = await PutAsync(admin, linked, new JsonObject { ["name"] = "Yeni ad" });
        Assert.Equal(product.ToString(), renamed.Values["productId"]!.GetValue<string>());
        var resent = await PutAsync(admin, renamed, new JsonObject { ["productId"] = product.ToString() });
        var rejected = await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Items}/{linked.Id}", new RecordWriteRequest(new JsonObject { ["productId"] = other.ToString() }, resent.Version)));
        Assert.Contains("productId", rejected.Errors.Keys);
        await PostAsync(admin, new JsonObject { ["code"] = "KPL-2", ["name"] = "Bağsız" });
    }

    [Fact]
    public async Task Stock_item_product_lookup_resolve_does_not_leak_other_tenants_product_names()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var productA = await CreateProductAsync(adminA, "A-COZ");
        var productB = await CreateProductAsync(adminB, "B-COZ");

        var response = await adminA.PostAsJsonAsync($"/api/lookups/{ProductLookup}/resolve", new ResolveLookupRequest([productA, productB]));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain("B-COZ", await response.Content.ReadAsStringAsync());
        var items = (await response.Content.ReadFromJsonAsync<LookupResolveDto>())!.Items;

        var own = Assert.Single(items, i => i.Id == productA);
        Assert.False(own.Unavailable);
        Assert.NotNull(own.Label);
        // Başka tenant'ın kimliği ya hiç dönmez ya da adsız ve erişilemez döner.
        Assert.All(items.Where(i => i.Id == productB), i =>
        {
            Assert.True(i.Unavailable);
            Assert.Null(i.Label);
            Assert.Null(i.Secondary);
        });
    }

    [Fact]
    public async Task Stock_item_product_lookup_is_rejected_when_crm_is_closed()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await CreateProductAsync(admin, "ARA-URN");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/lookups/{ProductLookup}/search?q=ARA")).StatusCode);

        await factory.SetModuleAsync(s.TenantId, "crm", enabled: false);

        var search = await admin.GetAsync($"/api/lookups/{ProductLookup}/search?q=ARA");
        Assert.Equal(HttpStatusCode.Forbidden, search.StatusCode);
        Assert.DoesNotContain("ARA-URN", await search.Content.ReadAsStringAsync());
        var resolve = await admin.PostAsJsonAsync($"/api/lookups/{ProductLookup}/resolve", new ResolveLookupRequest([product]));
        Assert.DoesNotContain("ARA-URN", await resolve.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Stock_item_linked_to_a_deleted_product_is_still_read_and_edited()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        // Yalnız taslak ürün silinebilir.
        var product = await CreateProductAsync(admin, "SIL-URN", "Draft");
        var linked = await PostAsync(admin, new JsonObject { ["code"] = "SIL-1", ["name"] = "Bağlı", ["productId"] = product.ToString() });
        var current = (await admin.GetFromJsonAsync<ProductDto>($"/api/crm/products/{product}"))!;
        var deleted = await admin.DeleteAsync($"/api/crm/products/{product}?version={current.Version}");
        Assert.True(deleted.StatusCode == HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());

        var read = (await admin.GetFromJsonAsync<RecordResponse>($"{Items}/{linked.Id}"))!;
        Assert.Equal(product.ToString(), read.Values["productId"]!.GetValue<string>());
        Assert.Contains(await ListAsync(admin, null), i => i.Id == linked.Id);

        var renamed = await PutAsync(admin, read, new JsonObject { ["name"] = "Yeni ad" });
        Assert.Equal(product.ToString(), renamed.Values["productId"]!.GetValue<string>());
        // Form değişmeyen değeri geri gönderir.
        var resent = await PutAsync(admin, renamed, new JsonObject { ["description"] = "not", ["productId"] = product.ToString() });
        Assert.Equal(product.ToString(), resent.Values["productId"]!.GetValue<string>());
        var removed = await PutAsync(admin, resent, new JsonObject { ["productId"] = null });
        Assert.Null(removed.Values["productId"]);
        var again = await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Items}/{linked.Id}", new RecordWriteRequest(new JsonObject { ["productId"] = product.ToString() }, removed.Version)));
        Assert.Contains("productId", again.Errors.Keys);
    }

    [Fact]
    public async Task Stock_item_product_link_survives_an_update_by_a_user_without_product_read_permission()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var writer = await LoginAsync(s.Writer);
        var product = await CreateProductAsync(admin, "KOR-URN");
        var linked = await PostAsync(admin, new JsonObject { ["code"] = "KOR-1", ["name"] = "Bağlı", ["productId"] = product.ToString() });

        // Alan hiç gönderilmez (arayüz izinsiz kullanıcıda böyle davranır).
        await PutAsync(writer, linked, new JsonObject { ["name"] = "Yazıcının adı" });

        var stored = (await admin.GetFromJsonAsync<RecordResponse>($"{Items}/{linked.Id}"))!;
        Assert.Equal("Yazıcının adı", stored.Values["name"]!.GetValue<string>());
        Assert.Equal(product.ToString(), stored.Values["productId"]!.GetValue<string>());
    }

    private static async Task<Guid> CreateProductAsync(HttpClient client, string code, string status = "Active")
    {
        var unitResponse = await client.PostAsJsonAsync("/api/crm/units", new SaveMeasureUnitRequest("B" + code, "Birim " + code, "count"));
        Assert.True(unitResponse.IsSuccessStatusCode, await unitResponse.Content.ReadAsStringAsync());
        var unit = (await unitResponse.Content.ReadFromJsonAsync<MeasureUnitDto>())!;
        var response = await client.PostAsJsonAsync("/api/crm/products", new SaveProductRequest(code, "Ürün " + code, unit.Id, "Product", status));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ProductDto>())!.Id;
    }

    private static async Task<RecordResponse> PutAsync(HttpClient client, RecordResponse item, JsonObject values)
    {
        var response = await client.PutAsJsonAsync($"{Items}/{item.Id}", new RecordWriteRequest(values, item.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private async Task<(ModulixUser Admin, ModulixUser Reader, ModulixUser Writer, ModulixUser FacilityOnly, Guid TenantId)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "warehouse", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var writer = await factory.CreateUserAsync(tenant);
        var facilityOnly = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [StockItemsRead], Scope.All, reader);
        await factory.CreateRoleAsync(tenant.Id, [StockItemsRead, StockItemsWrite], Scope.All, writer);
        await factory.CreateRoleAsync(tenant.Id, [FacilitiesRead], Scope.All, facilityOnly);
        return (admin, reader, writer, facilityOnly, tenant.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<IReadOnlyList<RecordResponse>> ListAsync(HttpClient client, string? query)
    {
        var response = await client.GetAsync($"{Items}?pageSize=50{(query is null ? string.Empty : "&" + query)}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordPageResponse>())!.Items;
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(Items, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
