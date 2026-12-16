using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Paket ürünlü teklif satırının zorunlu bileşenleri (PackageChild, SourceComponentId): üretim, miktar eşitleme, ürün değişimi,
/// kilit (409/422), taslak dışı ve satılamaz bileşen, revizyon/çoğaltma kopyası, tenant izolasyonu ve yetki.
/// </summary>
public class QuotePackageLineTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Lines = "/api/crm/quote-lines";

    [Fact]
    public async Task Adding_a_package_creates_required_children_next_to_it_without_changing_totals()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        P p = await NewPackageAsync(admin, "A", (2m, false), (0.5m, false), (1m, true));
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto before = await PostAsync<QuoteLineDto>(admin, Lines, Line(quote.Id, p.Plain.Id, 1m, 50m));

        QuoteLineDto package = await PostAsync<QuoteLineDto>(admin, Lines, Line(quote.Id, p.Package.Id, 3m, 100m));
        QuoteLineDto after = await PostAsync<QuoteLineDto>(admin, Lines, Line(quote.Id, p.Plain.Id, 1m, 10m));

        List<QuoteLineDto> all = (await LinesAsync(admin, quote.Id)).OrderBy(l => l.Position).ToList();
        Assert.Equal(5, all.Count);
        Assert.Equal([before.Id, package.Id], all.Take(2).Select(l => l.Id));
        Assert.Equal(after.Id, all[4].Id);
        List<QuoteLineDto> children = all.Skip(2).Take(2).ToList();
        Assert.All(children, c =>
        {
            Assert.Equal("PackageChild", c.Role);
            Assert.Equal(package.StableKey, c.ParentStableKey);
            Assert.NotNull(c.SourceComponentId);
            Assert.Equal(0m, c.Net);
            Assert.Equal(0m, c.Gross);
        });
        Assert.Equal(new[] { 1.5m, 6m }, children.Select(c => c.Quantity).OrderBy(q => q).ToArray());
        Assert.DoesNotContain(all, l => l.ProductId == p.Components[2].Id);

        QuoteDto total = (await admin.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!;
        Assert.Equal(50m + 300m + 10m, total.NetTotal);
    }

    [Fact]
    public async Task Changing_package_quantity_rescales_automatic_children_but_not_manual_ones()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        P p = await NewPackageAsync(admin, "B", (2m, false), (0.5m, false), (1m, true));
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto package = await PostAsync<QuoteLineDto>(admin, Lines, Line(quote.Id, p.Package.Id, 3m, 100m));
        QuoteLineDto manual = await PostAsync<QuoteLineDto>(admin, Lines,
            Line(quote.Id, p.Components[2].Id, 7m, 10m) with { Role = "PackageChild", ParentStableKey = package.StableKey });
        Assert.Null(manual.SourceComponentId);

        await PutAsync(admin, package with { Quantity = 5m });

        List<QuoteLineDto> all = await LinesAsync(admin, quote.Id);
        Assert.Equal(new[] { 2.5m, 10m }, all.Where(l => l.SourceComponentId is not null).Select(l => l.Quantity).OrderBy(q => q).ToArray());
        Assert.Equal(7m, all.Single(l => l.Id == manual.Id).Quantity);
        Assert.Equal(4, all.Count);
    }

    [Fact]
    public async Task Changing_the_product_swaps_the_automatic_children_and_a_non_package_leaves_none()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        P first = await NewPackageAsync(admin, "C1", (2m, false), (1m, false));
        P second = await NewPackageAsync(admin, "C2", (4m, false));
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto package = await PostAsync<QuoteLineDto>(admin, Lines, Line(quote.Id, first.Package.Id, 1m, 100m));
        Assert.Equal(2, (await LinesAsync(admin, quote.Id)).Count(l => l.SourceComponentId is not null));

        QuoteLineDto current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{package.Id}"))!;
        await PutAsync(admin, current with { ProductId = second.Package.Id });
        List<QuoteLineDto> swapped = await LinesAsync(admin, quote.Id);
        QuoteLineDto child = Assert.Single(swapped, l => l.SourceComponentId is not null);
        Assert.Equal((second.Components[0].Id, 4m), (child.ProductId, child.Quantity));
        Assert.Equal(2, swapped.Count);

        current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{package.Id}"))!;
        await PutAsync(admin, current with { ProductId = first.Plain.Id });
        Assert.DoesNotContain(await LinesAsync(admin, quote.Id), l => l.SourceComponentId is not null);
    }

    [Fact]
    public async Task Automatic_children_are_locked_but_description_and_manual_children_stay_editable_and_package_delete_removes_all()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        P p = await NewPackageAsync(admin, "D", (2m, false), (1m, true));
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto package = await PostAsync<QuoteLineDto>(admin, Lines, Line(quote.Id, p.Package.Id, 3m, 100m));
        QuoteLineDto manual = await PostAsync<QuoteLineDto>(admin, Lines,
            Line(quote.Id, p.Components[1].Id, 1m, 10m) with { Role = "PackageChild", ParentStableKey = package.StableKey });
        QuoteLineDto auto = (await LinesAsync(admin, quote.Id)).Single(l => l.SourceComponentId is not null);

        await AssertStatusAsync(admin.DeleteAsync($"{Lines}/{auto.Id}?version={auto.Version}"), HttpStatusCode.Conflict);
        await AssertStatusAsync(admin.PutAsJsonAsync($"{Lines}/{auto.Id}", Save(auto) with { Quantity = auto.Quantity + 1m }), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(admin.PutAsJsonAsync($"{Lines}/{auto.Id}", Save(auto) with { Description = "Not" }), HttpStatusCode.OK);
        Assert.Equal(auto.Quantity, (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{auto.Id}"))!.Quantity);

        await AssertStatusAsync(admin.PutAsJsonAsync($"{Lines}/{manual.Id}", Save(manual) with { Quantity = 4m }), HttpStatusCode.OK);
        Assert.Equal(4m, (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{manual.Id}"))!.Quantity);
        manual = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{manual.Id}"))!;
        await AssertStatusAsync(admin.DeleteAsync($"{Lines}/{manual.Id}?version={manual.Version}"), HttpStatusCode.NoContent);
        Assert.Equal(2, (await LinesAsync(admin, quote.Id)).Count);

        QuoteLineDto pkgNow = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{package.Id}"))!;
        Assert.True((await admin.DeleteAsync($"{Lines}/{pkgNow.Id}?version={pkgNow.Version}")).IsSuccessStatusCode);
        Assert.Empty(await LinesAsync(admin, quote.Id));
        Assert.Equal(0m, (await admin.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!.NetTotal);
    }

    [Fact]
    public async Task Packages_cannot_be_added_to_a_presented_quote_or_with_an_inactive_required_component()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        P p = await NewPackageAsync(admin, "E", (1m, false));
        P bad = await NewPackageAsync(admin, "E2", (1m, false));
        ProductDto comp = (await admin.GetFromJsonAsync<ProductDto>($"/api/crm/products/{bad.Components[0].Id}"))!;
        HttpResponseMessage off = await admin.PutAsJsonAsync($"/api/crm/products/{comp.Id}",
            new SaveProductRequest(comp.Code, comp.Name, p.UnitId, Status: "Inactive", QuantityPrecision: 2, Version: comp.Version));
        Assert.True(off.IsSuccessStatusCode, await off.Content.ReadAsStringAsync());

        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        await AssertStatusAsync(admin.PostAsJsonAsync(Lines, Line(quote.Id, bad.Package.Id, 1m, 100m)), HttpStatusCode.UnprocessableEntity);
        Assert.Empty(await LinesAsync(admin, quote.Id));

        await PostAsync<QuoteLineDto>(admin, Lines, Line(quote.Id, p.Plain.Id, 1m, 10m));
        await PresentAsync(admin, quote.Id);
        await AssertStatusAsync(admin.PostAsJsonAsync(Lines, Line(quote.Id, p.Package.Id, 1m, 100m)), HttpStatusCode.UnprocessableEntity);
        Assert.Single(await LinesAsync(admin, quote.Id));
    }

    [Fact]
    public async Task Revise_and_duplicate_copy_the_children_with_remapped_parent_and_keep_the_lock()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        P p = await NewPackageAsync(admin, "F", (2m, false), (0.5m, false));
        QuoteDto v1 = await NewQuoteAsync(admin, s.CompanyId);
        await PostAsync<QuoteLineDto>(admin, Lines, Line(v1.Id, p.Package.Id, 3m, 100m));
        List<QuoteLineDto> original = await LinesAsync(admin, v1.Id);
        Assert.Equal(3, original.Count);
        await PresentAsync(admin, v1.Id);

        QuoteDto v2 = await PostAsync<QuoteDto>(admin, $"/api/crm/quotes/{v1.Id}/revise", new ReviseQuoteRequest("Değişiklik"));
        HttpResponseMessage copy = await admin.PostAsync($"/api/crm/quotes/{v1.Id}/duplicate", null);
        Assert.Equal(HttpStatusCode.Created, copy.StatusCode);
        QuoteDto dup = (await copy.Content.ReadFromJsonAsync<QuoteDto>())!;

        foreach (QuoteDto target in new[] { v2, dup })
        {
            List<QuoteLineDto> copied = await LinesAsync(admin, target.Id);
            Assert.Equal(3, copied.Count);
            QuoteLineDto pkg = copied.Single(l => l.Role != "PackageChild");
            List<QuoteLineDto> kids = copied.Where(l => l.SourceComponentId is not null).ToList();
            Assert.Equal(2, kids.Count);
            Assert.All(kids, k => Assert.Equal(pkg.StableKey, k.ParentStableKey));
            Assert.Equal(
                original.Where(l => l.SourceComponentId is not null).Select(l => l.SourceComponentId).OrderBy(g => g).ToArray(),
                kids.Select(l => l.SourceComponentId).OrderBy(g => g).ToArray());
            await AssertStatusAsync(admin.DeleteAsync($"{Lines}/{kids[0].Id}?version={kids[0].Version}"), HttpStatusCode.Conflict);
        }
    }

    [Fact]
    public async Task Package_lines_never_cross_tenants()
    {
        S a = await SetUpAsync();
        S b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        P pa = await NewPackageAsync(adminA, "G", (2m, false));
        QuoteDto quoteA = await NewQuoteAsync(adminA, a.CompanyId);
        await PostAsync<QuoteLineDto>(adminA, Lines, Line(quoteA.Id, pa.Package.Id, 1m, 100m));
        QuoteLineDto child = (await LinesAsync(adminA, quoteA.Id)).Single(l => l.SourceComponentId is not null);
        QuoteDto quoteB = await NewQuoteAsync(adminB, b.CompanyId);

        await AssertStatusAsync(adminB.PostAsJsonAsync(Lines, Line(quoteB.Id, pa.Package.Id, 1m, 100m)), HttpStatusCode.UnprocessableEntity);
        Assert.Empty(await LinesAsync(adminB, quoteB.Id));

        HttpResponseMessage list = await adminB.GetAsync($"{Lines}?quoteId={quoteA.Id}");
        if (list.StatusCode == HttpStatusCode.OK)
        {
            Assert.Empty((await list.Content.ReadFromJsonAsync<CrmPage<QuoteLineDto>>())!.Items);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.DeleteAsync($"{Lines}/{child.Id}?version={child.Version}")).StatusCode);
        Assert.Equal(2, (await LinesAsync(adminA, quoteA.Id)).Count);
    }

    [Fact]
    public async Task Adding_a_package_needs_the_quote_write_permission()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        P p = await NewPackageAsync(admin, "H", (2m, false));
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);

        ModulixUser reader = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [QuotesRead], Scope.All, reader);
        using HttpClient readerClient = await LoginAsync(reader);
        await AssertStatusAsync(readerClient.PostAsJsonAsync(Lines, Line(quote.Id, p.Package.Id, 1m, 100m)), HttpStatusCode.Forbidden);
        Assert.Empty(await LinesAsync(admin, quote.Id));
    }

    [Fact]
    public async Task A_user_cannot_add_a_package_to_a_quote_outside_their_scope()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        P p = await NewPackageAsync(admin, "K", (2m, false));
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto package = await PostAsync<QuoteLineDto>(admin, Lines, Line(quote.Id, p.Package.Id, 1m, 100m));

        ModulixUser own = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [QuotesRead, QuotesWrite], Scope.Own, own);
        using HttpClient ownClient = await LoginAsync(own);
        HttpResponseMessage add = await ownClient.PostAsJsonAsync(Lines, Line(quote.Id, p.Package.Id, 1m, 100m));
        Assert.False(add.IsSuccessStatusCode, $"Kapsam dışı teklife paket eklenebildi: {add.StatusCode}");
        HttpResponseMessage edit = await ownClient.PutAsJsonAsync($"{Lines}/{package.Id}", Save(package with { Quantity = 5m }));
        Assert.False(edit.IsSuccessStatusCode, $"Kapsam dışı paket kalemi değiştirilebildi: {edit.StatusCode}");

        List<QuoteLineDto> all = await LinesAsync(admin, quote.Id);
        Assert.Equal(2, all.Count);
        Assert.Equal(2m, all.Single(l => l.SourceComponentId is not null).Quantity);
    }

    [Fact]
    public async Task Automatic_children_do_not_feed_quantity_based_surcharges()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        P p = await NewPackageAsync(admin, "S", (2m, false));
        await PostAsync<SurchargeRuleDto>(admin, "/api/crm/surcharge-rules", new SaveSurchargeRuleRequest(
            "Bileşen başına ücret", "Fixed", "EUR", Amount: 10m, QuantityKeys: new JsonArray("quantity.bl-s-0"), TaxRatePercent: 0m));
        QuoteDto quote = await PostAsync<QuoteDto>(admin, "/api/crm/quotes",
            new SaveQuoteRequest("Teklif", s.CompanyId, Currency: "EUR", ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));

        // Paketle gelen bileşen (6 adet) ek ücreti tetiklemez: ne ilk eklemede ne sonraki hesapta.
        QuoteLineDto package = await PostAsync<QuoteLineDto>(admin, Lines, Line(quote.Id, p.Package.Id, 3m, 100m));
        Assert.Equal(300m, (await admin.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!.NetTotal);
        await PutAsync(admin, package with { Quantity = 4m });
        Assert.Equal(400m, (await admin.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!.NetTotal);

        // Aynı ürün ayrı kalem olarak satılınca kural çalışır (4 × 10).
        await PostAsync<QuoteLineDto>(admin, Lines, Line(quote.Id, p.Components[0].Id, 4m, 1m));
        Assert.Equal(400m + 4m + 40m, (await admin.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!.NetTotal);
    }

    // ---- yardımcılar

    private sealed record S(Core.Platform.Tenant Tenant, ModulixUser Admin, Guid CompanyId);

    // Package: paket ürün; Components: bileşen ürünleri (tanım sırasıyla); Plain: bileşeni olmayan ürün.
    private sealed record P(ProductDto Package, List<ProductDto> Components, ProductDto Plain, Guid UnitId);

    private static async Task<P> NewPackageAsync(HttpClient client, string tag, params (decimal Quantity, bool IsOptional)[] components)
    {
        MeasureUnitDto unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest($"U{tag}", $"Adet {tag}", "count"));
        ProductDto package = await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest($"PK-{tag}", $"Paket {tag}", unit.Id, Status: "Active", QuantityPrecision: 2));
        ProductDto plain = await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest($"PL-{tag}", $"Düz {tag}", unit.Id, Status: "Active", QuantityPrecision: 2));
        List<ProductDto> list = [];
        for (int i = 0; i < components.Length; i++)
        {
            ProductDto c = await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest($"BL-{tag}-{i}", $"Bileşen {tag}{i}", unit.Id, Status: "Active", QuantityPrecision: 2));
            await PostAsync<ProductComponentDto>(client, "/api/crm/product-components",
                new SaveProductComponentRequest(package.Id, c.Id, components[i].Quantity, IsOptional: components[i].IsOptional));
            list.Add(c);
        }

        return new P(package, list, plain, unit.Id);
    }

    private static SaveQuoteLineRequest Line(Guid quoteId, Guid productId, decimal quantity, decimal price) =>
        new(quoteId, "Kalem", "Product", productId, quantity, price, null, TaxRatePercent: 0m);

    private static SaveQuoteLineRequest Save(QuoteLineDto l) => new(
        l.QuoteId, l.Name, l.Kind, l.ProductId, l.Quantity, l.UnitPrice, l.UnitId, l.DiscountKind, l.DiscountValue, l.TaxRatePercent, l.TaxCode,
        l.Role, l.IsSelected, l.ParentStableKey, l.RecurringPeriod, l.Description, l.GroupName, l.Position, l.UnitCost, l.Version);

    private static async Task PutAsync(HttpClient client, QuoteLineDto line)
    {
        QuoteLineDto current = (await client.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        HttpResponseMessage response = await client.PutAsJsonAsync($"{Lines}/{line.Id}", Save(line with { Version = current.Version }));
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<List<QuoteLineDto>> LinesAsync(HttpClient client, Guid quoteId) =>
        (await client.GetFromJsonAsync<CrmPage<QuoteLineDto>>($"{Lines}?quoteId={quoteId}"))!.Items.ToList();

    private static async Task<QuoteDto> NewQuoteAsync(HttpClient client, Guid companyId) =>
        await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Teklif", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));

    private static async Task<QuoteDto> PresentAsync(HttpClient client, Guid id)
    {
        QuoteDto quote = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{id}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/crm/quotes/{id}/present", new QuoteTransitionRequest(quote.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }

    private static async Task AssertStatusAsync(Task<HttpResponseMessage> request, HttpStatusCode expected)
    {
        HttpResponseMessage response = await request;
        Assert.True(response.StatusCode == expected, $"{expected} beklenirken {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body, HttpStatusCode expected = HttpStatusCode.Created)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<S> SetUpAsync()
    {
        Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        using HttpClient client = await LoginAsync(admin);
        CompanyDto company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        return new S(tenant, admin, company.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
