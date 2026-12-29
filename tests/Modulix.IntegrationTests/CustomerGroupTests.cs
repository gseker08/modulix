using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Customization;
using Modulix.Shared.Imports;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>Fiyat listesinin müşteri grubu <c>crm.customer-group</c> seçim listesinden gelir; kayıtta duran eski serbest metin korunur.</summary>
public class CustomerGroupTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Lists = "/api/crm/price-lists";
    private const string Companies = "/api/crm/companies";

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

    [Fact]
    public async Task Company_group_is_used_when_the_request_has_no_group()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        await PublishWithPriceAsync(admin, await NewListAsync(admin, "Bayi listesi", "Bayi"), product.Id, 80m);
        await PublishWithPriceAsync(admin, await NewListAsync(admin, "Kurumsal listesi", "Kurumsal"), product.Id, 60m);
        var company = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest(
            "Bayi A.Ş.", CustomerGroup: "Bayi", SalesChannel: "ETicaret", SizeBand: "Orta"));
        Assert.Equal(("Bayi", "ETicaret", "Orta"), (company.CustomerGroup, company.SalesChannel, company.SizeBand));

        var price = await CalculateAsync(admin, new PriceCalculationRequestDto(product.Id, 1m, "TRY", CompanyId: company.Id));
        Assert.Equal(80m, price.ListTotal);

        // İstekteki grup firmanınkinden önce gelir.
        var chosen = await CalculateAsync(admin, new PriceCalculationRequestDto(product.Id, 1m, "TRY", CompanyId: company.Id, Segment: "Kurumsal"));
        Assert.Equal(60m, chosen.ListTotal);

        // Liste seçilmemiş teklif satırı da firmanın grubuyla fiyatlanır.
        var quote = await PostAsync<QuoteDto>(admin, "/api/crm/quotes", new SaveQuoteRequest("Teklif", company.Id));
        var line = await PostAsync<QuoteLineDto>(admin, "/api/crm/quote-lines", new SaveQuoteLineRequest(quote.Id, ProductId: product.Id, Quantity: 1m));
        Assert.Equal(80m, line.UnitPrice);

        var filtered = await admin.GetFromJsonAsync<CrmPage<CompanyDto>>($"{Companies}?customerGroup=Bayi&salesChannel=ETicaret&sizeBand=Orta");
        Assert.Equal(company.Id, Assert.Single(filtered!.Items).Id);
    }

    [Fact]
    public async Task Company_segmentation_rejects_unlisted_values_and_can_be_cleared()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        foreach (var invalid in new[]
        {
            new SaveCompanyRequest("A", CustomerGroup: "hediye"),
            new SaveCompanyRequest("B", SalesChannel: "Bayi"),
            new SaveCompanyRequest("C", SizeBand: "Dev"),
        })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(Companies, invalid)).StatusCode);
        }

        var company = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("D", CustomerGroup: "Kurumsal"));
        await RetireAsync(admin, "Kurumsal");

        // Pasif değer taşıyan kayıtta korunur, yeni kayda atanamaz; boş gönderilince temizlenir.
        var kept = await admin.PutAsJsonAsync($"{Companies}/{company.Id}", new SaveCompanyRequest("D2", CustomerGroup: "Kurumsal", Version: company.Version));
        Assert.True(kept.StatusCode == HttpStatusCode.OK, await kept.Content.ReadAsStringAsync());
        var current = (await kept.Content.ReadFromJsonAsync<CompanyDto>())!;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(Companies, new SaveCompanyRequest("E", CustomerGroup: "Kurumsal"))).StatusCode);

        var cleared = await admin.PutAsJsonAsync($"{Companies}/{company.Id}", new SaveCompanyRequest("D2", Version: current.Version));
        Assert.True(cleared.StatusCode == HttpStatusCode.OK, await cleared.Content.ReadAsStringAsync());
        Assert.Null((await cleared.Content.ReadFromJsonAsync<CompanyDto>())!.CustomerGroup);
    }

    [Fact]
    public async Task Another_tenants_company_group_has_no_effect_and_writing_needs_permission()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var company = await PostAsync<CompanyDto>(adminA, Companies, new SaveCompanyRequest("A firması", CustomerGroup: "Bayi"));

        var product = await NewProductAsync(adminB);
        await PublishWithPriceAsync(adminB, await NewListAsync(adminB, "B bayi listesi", "Bayi"), product.Id, 50m);
        var response = await adminB.PostAsJsonAsync("/api/crm/pricing/calculate", new PriceCalculationRequestDto(product.Id, 1m, "TRY", CompanyId: company.Id));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("price-not-found", (await response.Content.ReadFromJsonAsync<PriceCalculationErrorDto>())!.Code);
        Assert.Equal(HttpStatusCode.NotFound,(await adminB.GetAsync($"{Companies}/{company.Id}")).StatusCode);

        using var reader = await LoginAsync(a.Reader);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Companies, new SaveCompanyRequest("İzinsiz", CustomerGroup: "Bayi"))).StatusCode);
    }

    [Fact]
    public async Task Customer_and_explicit_lists_win_over_the_company_group_and_channel_or_size_do_not_matter()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        await PublishWithPriceAsync(admin, await NewListAsync(admin, "Bayi listesi", "Bayi"), product.Id, 80m);
        var explicitList = await PublishWithPriceAsync(admin, await NewListAsync(admin, "Kurumsal listesi", "Kurumsal"), product.Id, 60m);
        var company = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("Bayi A.Ş.", CustomerGroup: "Bayi"));
        var other = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest(
            "Diğer Bayi A.Ş.", CustomerGroup: "Bayi", SalesChannel: "Ihracat", SizeBand: "Buyuk"));
        var request = new PriceCalculationRequestDto(product.Id, 1m, "TRY", CompanyId: company.Id);

        Assert.Equal(80m, (await CalculateAsync(admin, request)).ListTotal);
        Assert.Equal(80m, (await CalculateAsync(admin, request with { CompanyId = other.Id })).ListTotal);
        Assert.Equal(60m, (await CalculateAsync(admin, request with { PriceListId = explicitList.Id })).ListTotal);

        var own = await ReadCreatedAsync<PriceListDto>(
            await admin.PostAsJsonAsync(Lists, new SavePriceListRequest("Özel liste", Scope: "Customer", CompanyId: company.Id)));
        await PublishWithPriceAsync(admin, own, product.Id, 90m);
        Assert.Equal(90m, (await CalculateAsync(admin, request)).ListTotal);
    }

    [Fact]
    public async Task Company_merge_keeps_the_segmentation_fields()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var full = new SaveCompanyRequest("Birleşen kaynak", CustomerGroup: "Bayi", SalesChannel: "ETicaret", SizeBand: "Orta");

        // Kaynaktan seçilen alanlar hedefe geçer.
        var source = await PostAsync<CompanyDto>(admin, Companies, full);
        var target = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("Boş hedef"));
        var request = new MergeRecordsRequest(source.Id, source.Version, target.Version,
            new() { ["customerGroup"] = "source", ["salesChannel"] = "source", ["sizeBand"] = "source" });
        var preview = await admin.PostAsJsonAsync($"{Companies}/{target.Id}/merge/preview", request);
        Assert.True(preview.StatusCode == HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        var fields = (await preview.Content.ReadFromJsonAsync<MergePreviewDto>())!.Fields;
        foreach (var name in new[] { "customerGroup", "salesChannel", "sizeBand" })
        {
            Assert.Contains(fields, f => f.Field == name && f.Suggested == "source");
        }

        var merged = await admin.PostAsJsonAsync($"{Companies}/{target.Id}/merge", request);
        Assert.True(merged.StatusCode == HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());
        var result = (await admin.GetFromJsonAsync<CompanyDto>($"{Companies}/{target.Id}"))!;
        Assert.Equal(("Bayi", "ETicaret", "Orta"), (result.CustomerGroup, result.SalesChannel, result.SizeBand));

        // Seçim verilmezse hedefin değerleri korunur.
        var other = await PostAsync<CompanyDto>(admin, Companies,
            new SaveCompanyRequest("Başka kaynak", CustomerGroup: "Kurumsal", SalesChannel: "Ihracat", SizeBand: "Mikro"));
        var again = await admin.PostAsJsonAsync($"{Companies}/{target.Id}/merge", new MergeRecordsRequest(other.Id, other.Version, result.Version));
        Assert.True(again.StatusCode == HttpStatusCode.OK, await again.Content.ReadAsStringAsync());
        var kept = (await admin.GetFromJsonAsync<CompanyDto>($"{Companies}/{target.Id}"))!;
        Assert.Equal(("Bayi", "ETicaret", "Orta"), (kept.CustomerGroup, kept.SalesChannel, kept.SizeBand));
    }

    [Fact]
    public async Task Company_import_keeps_the_segmentation_fields_and_rejects_unlisted_values()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var csv = "Firma adı;Müşteri grubu;Satış kanalı;Büyüklük\r\nAlınan;Bayi;E-ticaret;Orta (50–249)\r\nReddedilen;hediye;;\r\n";
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");

        var response = await admin.PostAsync("/api/imports?entityKey=crm.company&fileName=liste.csv", content);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var detail = (await response.Content.ReadFromJsonAsync<ImportRunDetailDto>())!;
        for (var attempt = 0; detail.Run.Status is "Pending" or "Running"; attempt++)
        {
            Assert.True(attempt < 1200, "İçe aktarma bitmedi.");
            await Task.Delay(100);
            detail = (await admin.GetFromJsonAsync<ImportRunDetailDto>($"/api/imports/{detail.Run.Id}"))!;
        }

        detail = (await admin.GetFromJsonAsync<ImportRunDetailDto>($"/api/imports/{detail.Run.Id}"))!;
        Assert.Equal((1, 1), (detail.Run.CreatedCount, detail.Run.FailedCount));
        Assert.Equal(3, Assert.Single(detail.Issues.Items).RowNo);
        var company = Assert.Single((await admin.GetFromJsonAsync<CrmPage<CompanyDto>>(Companies))!.Items);
        Assert.Equal(("Bayi", "ETicaret", "Orta"), (company.CustomerGroup, company.SalesChannel, company.SizeBand));
    }

    [Fact]
    public async Task Company_list_filters_and_sorts_by_segmentation_within_tenant_and_permission()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        await PostAsync<CompanyDto>(adminA, Companies, new SaveCompanyRequest("Bayi A.Ş.", CustomerGroup: "Bayi", SalesChannel: "BayiKanali"));
        await PostAsync<CompanyDto>(adminA, Companies, new SaveCompanyRequest("Kurumsal A.Ş.", CustomerGroup: "Kurumsal", SalesChannel: "Dogrudan"));

        var filtered = await adminA.GetFromJsonAsync<CrmPage<CompanyDto>>($"{Companies}?salesChannel=Dogrudan");
        Assert.Equal("Kurumsal A.Ş.", Assert.Single(filtered!.Items).Name);
        foreach (var (sort, first) in new[] { ("customerGroup", "Bayi A.Ş."), ("-customerGroup", "Kurumsal A.Ş."), ("salesChannel", "Bayi A.Ş."), ("-salesChannel", "Kurumsal A.Ş.") })
        {
            var sorted = await adminA.GetFromJsonAsync<CrmPage<CompanyDto>>($"{Companies}?sort={sort}");
            Assert.Equal(first, sorted!.Items[0].Name);
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await adminA.GetAsync($"{Companies}?customerGroup=hediye")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await adminA.GetAsync($"{Companies}?salesChannel=Bayi")).StatusCode);
        // Tenant izolasyonu: B kendi bayisini görür, A'nınkini görmez (süzgeçte de sıralamada da).
        await PostAsync<CompanyDto>(adminB, Companies, new SaveCompanyRequest("Bayi B Ltd.", CustomerGroup: "Bayi", SalesChannel: "BayiKanali"));
        Assert.Equal("Bayi B Ltd.", Assert.Single((await adminB.GetFromJsonAsync<CrmPage<CompanyDto>>($"{Companies}?customerGroup=Bayi"))!.Items).Name);
        Assert.Equal("Bayi B Ltd.", Assert.Single((await adminB.GetFromJsonAsync<CrmPage<CompanyDto>>($"{Companies}?sort=customerGroup"))!.Items).Name);
        Assert.Equal("Bayi A.Ş.", Assert.Single((await adminA.GetFromJsonAsync<CrmPage<CompanyDto>>($"{Companies}?customerGroup=Bayi"))!.Items).Name);

        using var reader = await LoginAsync(a.Reader);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"{Companies}?customerGroup=Bayi")).StatusCode);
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
