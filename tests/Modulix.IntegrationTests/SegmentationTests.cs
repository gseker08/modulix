using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Customization;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>Segmentasyon ayarı: fiyatı belirleyen alan, elle seçilen müşteri sınıfı ve fiyat listesinin ait olduğu alan.</summary>
public class SegmentationTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Url = "/api/crm/segmentation";
    private const string Lists = "/api/crm/price-lists";
    private const string Companies = "/api/crm/companies";

    [Fact]
    public async Task Tenant_without_a_setting_prices_by_customer_group()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        var list = await PublishedAsync(admin, "Bayi listesi", "Bayi", product.Id, 80m);
        var company = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("A", CustomerGroup: "Bayi", SalesChannel: "ETicaret"));

        Assert.Equal(SegmentationFields.CustomerGroup, list.SegmentField);
        Assert.Equal(80m, (await CalculateAsync(admin, product.Id, company.Id)).ListTotal);
        var setting = await SettingAsync(admin);
        Assert.Equal((SegmentationFields.CustomerGroup, 0, (long?)null), (setting.PricingField, setting.Classes.Count, setting.Version));
    }

    [Fact]
    public async Task Sales_channel_prices_apply_and_switching_back_restores_the_old_lists()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        await PublishedAsync(admin, "Varsayılan", null, product.Id, 100m);
        var groupList = await PublishedAsync(admin, "Bayi listesi", "Bayi", product.Id, 80m);
        var company = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("A", CustomerGroup: "Bayi", SalesChannel: "ETicaret"));

        var channel = await SaveAsync(admin, SegmentationFields.SalesChannel, []);
        // Yeni alanda liste yokken varsayılan liste uygulanır.
        Assert.Equal(100m, (await CalculateAsync(admin, product.Id, company.Id)).ListTotal);
        var channelList = await PublishedAsync(admin, "E-ticaret listesi", "ETicaret", product.Id, 70m);
        Assert.Equal(SegmentationFields.SalesChannel, channelList.SegmentField);
        Assert.Equal(70m, (await CalculateAsync(admin, product.Id, company.Id)).ListTotal);

        // Yayımlı listenin alanı ayar değişse de aynı kalır.
        Assert.Equal(SegmentationFields.CustomerGroup, (await admin.GetFromJsonAsync<PriceListDto>($"{Lists}/{groupList.Id}"))!.SegmentField);

        await SaveAsync(admin, SegmentationFields.CustomerGroup, [], channel.Version);
        Assert.Equal(80m, (await CalculateAsync(admin, product.Id, company.Id)).ListTotal);
    }

    [Fact]
    public async Task Class_prices_apply_and_the_requested_value_wins()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        var setting = await SaveAsync(admin, SegmentationFields.CustomerClass, [new(null, "A"), new(null, "B")]);
        var (a, b) = (setting.Classes[0].Key!, setting.Classes[1].Key!);
        await PublishedAsync(admin, "A listesi", a, product.Id, 60m);
        await PublishedAsync(admin, "B listesi", b, product.Id, 75m);
        var company = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("A firması", CustomerClass: a));

        Assert.Equal(60m, (await CalculateAsync(admin, product.Id, company.Id)).ListTotal);
        Assert.Equal(75m, (await CalculateAsync(admin, product.Id, company.Id, b)).ListTotal);
    }

    [Fact]
    public async Task Draft_list_moves_to_the_current_field_even_when_the_value_is_unchanged()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);

        // Grupta, satış kanalındaki "ETicaret" anahtarıyla (harf farkı dışında) aynı olan bir değer açılır.
        var groups = (await admin.GetFromJsonAsync<List<ChoiceListDto>>("/api/customization/lists"))!.Single(l => l.Key == CrmLists.CustomerGroup);
        var saved = await admin.PutAsJsonAsync($"/api/customization/lists/{CrmLists.CustomerGroup}", new SaveChoiceListRequest(
            [.. groups.Values.Select(v => new SaveChoiceValue(v.Key, v.Label, v.Category, v.Active)), new SaveChoiceValue(null, "ETicaret")]));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var key = (await saved.Content.ReadFromJsonAsync<ChoiceListDto>())!.Values.Single(v => v.Label == "ETicaret").Key;
        Assert.Equal("ETicaret", key, ignoreCase: true);

        var published = await PublishedAsync(admin, "Yayımlı", key, product.Id, 80m);
        var draft = await PostAsync<PriceListDto>(admin, Lists, new SavePriceListRequest("Taslak", Scope: "Segment", Segment: key));
        var groupOnly = await PostAsync<PriceListDto>(admin, Lists, new SavePriceListRequest("Bayi taslağı", Scope: "Segment", Segment: "Bayi"));
        await SaveAsync(admin, SegmentationFields.SalesChannel, []);

        var moved = await admin.PutAsJsonAsync($"{Lists}/{draft.Id}",
            new SavePriceListRequest(draft.Name, Scope: "Segment", Segment: draft.Segment, Version: draft.Version));
        Assert.True(moved.StatusCode == HttpStatusCode.OK, await moved.Content.ReadAsStringAsync());
        var list = (await moved.Content.ReadFromJsonAsync<PriceListDto>())!;
        Assert.Equal((SegmentationFields.SalesChannel, "ETicaret"), (list.SegmentField, list.Segment));

        // Geçerli alanda olmayan değer taslakta kaydedilemez; yayımlı listenin alanı sabit kalır.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PutAsJsonAsync($"{Lists}/{groupOnly.Id}",
            new SavePriceListRequest("Yeni ad", Scope: "Segment", Segment: groupOnly.Segment, Version: groupOnly.Version))).StatusCode);
        // Eski alanlı taslak, saklanan değeriyle arşivlenebilir.
        var retired = await admin.PutAsJsonAsync($"{Lists}/{groupOnly.Id}", new SavePriceListRequest(
            groupOnly.Name, Scope: "Segment", Segment: groupOnly.Segment, Status: "Archived", Version: groupOnly.Version));
        Assert.True(retired.StatusCode == HttpStatusCode.OK, await retired.Content.ReadAsStringAsync());
        var archived = await admin.PutAsJsonAsync($"{Lists}/{published.Id}", new SavePriceListRequest(
            published.Name, Scope: "Segment", Segment: published.Segment, Status: "Archived", Version: published.Version));
        Assert.True(archived.StatusCode == HttpStatusCode.OK, await archived.Content.ReadAsStringAsync());
        Assert.Equal(SegmentationFields.CustomerGroup, (await archived.Content.ReadFromJsonAsync<PriceListDto>())!.SegmentField);
    }

    [Fact]
    public async Task Company_list_filters_and_sorts_by_class()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var setting = await SaveAsync(admin, SegmentationFields.CustomerGroup, [new(null, "Altın"), new(null, "Gümüş")]);
        var (gold, silver) = (setting.Classes[0].Key!, setting.Classes[1].Key!);
        await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("Z firması", CustomerClass: gold));
        await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("A firması", CustomerClass: silver));

        var filtered = await admin.GetFromJsonAsync<CrmPage<CompanyDto>>($"{Companies}?customerClass={silver}");
        Assert.Equal("A firması", Assert.Single(filtered!.Items).Name);
        Assert.Equal("Z firması", (await admin.GetFromJsonAsync<CrmPage<CompanyDto>>($"{Companies}?sort=customerClass"))!.Items[0].Name);
        Assert.Equal("A firması", (await admin.GetFromJsonAsync<CrmPage<CompanyDto>>($"{Companies}?sort=-customerClass"))!.Items[0].Name);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.GetAsync($"{Companies}?customerClass=yok")).StatusCode);
    }

    [Fact]
    public async Task Preview_reports_the_effect_without_writing()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        await PublishedAsync(admin, "Bayi listesi", "Bayi", product.Id, 80m);
        await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("Kanallı", SalesChannel: "ETicaret"));
        await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("Kanalsız"));

        var response = await admin.PostAsJsonAsync($"{Url}/preview", new SegmentationPreviewRequest(SegmentationFields.SalesChannel));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var preview = (await response.Content.ReadFromJsonAsync<SegmentationPreviewDto>())!;

        Assert.Equal((1, 0, 1), (preview.InactiveLists, preview.NewFieldLists, preview.CompaniesWithoutValue));
        Assert.Equal("Bayi", Assert.Single(preview.InactiveValues));
        var setting = await SettingAsync(admin);
        Assert.Equal((SegmentationFields.CustomerGroup, 1), (setting.PricingField, setting.PublishedLists[SegmentationFields.CustomerGroup]));
    }

    [Fact]
    public async Task Invalid_class_sets_are_rejected()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        CustomerClassDto[][] invalid =
        [
            [new(null, "A")],
            [new(null, "A"), new(null, " ")],
            [new(null, "A"), new(null, "a")],
            [new(null, "A"), new("uydurma", "B")],
            [.. Enumerable.Range(1, 11).Select(i => new CustomerClassDto(null, $"S{i}"))],
        ];
        foreach (var classes in invalid)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutAsync(admin, SegmentationFields.CustomerGroup, classes)).StatusCode);
        }

        // Fiyat alanı sınıfken sınıf kümesi boş olamaz; tanımsız alan reddedilir.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutAsync(admin, SegmentationFields.CustomerClass, [])).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutAsync(admin, "SizeBand", [])).StatusCode);
    }

    [Fact]
    public async Task Used_class_cannot_be_deleted_and_a_passive_one_cannot_be_assigned()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var setting = await SaveAsync(admin, SegmentationFields.CustomerGroup, [new(null, "A"), new(null, "B"), new(null, "C")]);
        var company = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("D", CustomerClass: setting.Classes[0].Key));

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutAsync(admin, SegmentationFields.CustomerGroup, [.. setting.Classes.Skip(1)], setting.Version)).StatusCode);

        await SaveAsync(admin, SegmentationFields.CustomerGroup,
            [setting.Classes[0] with { Active = false }, setting.Classes[1], setting.Classes[2]], setting.Version);

        // Pasif sınıf taşıyan kayıtta korunur, yeni kayda atanamaz; boş gönderilince temizlenir.
        var kept = await admin.PutAsJsonAsync($"{Companies}/{company.Id}",
            new SaveCompanyRequest("D2", CustomerClass: setting.Classes[0].Key, Version: company.Version));
        Assert.True(kept.StatusCode == HttpStatusCode.OK, await kept.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PostAsJsonAsync(Companies, new SaveCompanyRequest("E", CustomerClass: setting.Classes[0].Key))).StatusCode);
        var current = (await kept.Content.ReadFromJsonAsync<CompanyDto>())!;
        var cleared = await admin.PutAsJsonAsync($"{Companies}/{company.Id}", new SaveCompanyRequest("D2", Version: current.Version));
        Assert.Null((await cleared.Content.ReadFromJsonAsync<CompanyDto>())!.CustomerClass);
    }

    [Fact]
    public async Task Updating_an_existing_setting_requires_the_current_version()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var first = await SaveAsync(admin, SegmentationFields.SalesChannel, []);

        Assert.Equal(HttpStatusCode.PreconditionRequired, (await PutAsync(admin, SegmentationFields.CustomerGroup, [])).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(admin, SegmentationFields.CustomerGroup, [], first.Version + 1)).StatusCode);
        Assert.Equal(SegmentationFields.SalesChannel, (await SettingAsync(admin)).PricingField);
    }

    [Fact]
    public async Task Preview_counts_only_the_callers_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var product = await NewProductAsync(adminA);
        await PublishedAsync(adminA, "A bayi listesi", "Bayi", product.Id, 80m);
        await PostAsync<CompanyDto>(adminA, Companies, new SaveCompanyRequest("A firması"));

        var response = await adminB.PostAsJsonAsync($"{Url}/preview", new SegmentationPreviewRequest(SegmentationFields.SalesChannel));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var preview = (await response.Content.ReadFromJsonAsync<SegmentationPreviewDto>())!;

        Assert.Equal((0, 0, 0), (preview.InactiveLists, preview.NewFieldLists, preview.CompaniesWithoutValue));
        Assert.Empty(preview.InactiveValues);
    }

    [Fact]
    public async Task Options_are_refused_without_company_or_price_read_permission()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var member = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead], Scope.All, member);
        using var client = await LoginAsync(member);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Url}/options")).StatusCode);
    }

    [Fact]
    public async Task Change_is_audited()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var first = await SaveAsync(admin, SegmentationFields.SalesChannel, []);
        await SaveAsync(admin, SegmentationFields.CustomerGroup, [], first.Version);

        var log = (await admin.GetFromJsonAsync<AuditPageResponse>("/api/audit?entityKey=crm.segmentation-policy"))!;
        Assert.Equal(2, log.TotalCount);
    }

    [Fact]
    public async Task Another_tenants_setting_and_classes_are_invisible()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var setting = await SaveAsync(adminA, SegmentationFields.CustomerClass, [new(null, "A"), new(null, "B")]);
        var key = setting.Classes[0].Key!;

        var other = await SettingAsync(adminB);
        Assert.Equal((SegmentationFields.CustomerGroup, 0), (other.PricingField, other.Classes.Count));
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await adminB.PostAsJsonAsync(Companies, new SaveCompanyRequest("B", CustomerClass: key))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutAsync(adminB, SegmentationFields.CustomerGroup, [new(key, "A"), new(null, "B")])).StatusCode);
    }

    [Fact]
    public async Task Writing_needs_the_matching_permission()
    {
        var s = await SetUpAsync();
        using var reader = await LoginAsync(s.Reader);

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(reader, SegmentationFields.SalesChannel, [])).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await reader.PostAsJsonAsync($"{Url}/preview", new SegmentationPreviewRequest(SegmentationFields.SalesChannel))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Companies, new SaveCompanyRequest("İzinsiz"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await reader.PostAsJsonAsync(Lists, new SavePriceListRequest("İzinsiz", Scope: "Segment", Segment: "Bayi"))).StatusCode);
        // Seçenekler fiyat okuyana açıktır.
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Url}/options")).StatusCode);
    }

    [Fact]
    public async Task Read_only_licence_refuses_saving_the_setting()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        await factory.SetEntitlementEndAsync(s.TenantId, "crm", DateTimeOffset.UtcNow.AddDays(-365));

        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(admin, SegmentationFields.SalesChannel, [])).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(Url)).StatusCode);
    }

    [Fact]
    public async Task Quote_line_without_a_list_is_priced_by_the_selected_field()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        await PublishedAsync(admin, "Varsayılan", null, product.Id, 100m);
        await PublishedAsync(admin, "Bayi listesi", "Bayi", product.Id, 80m);
        var setting = await SaveAsync(admin, SegmentationFields.SalesChannel, [new(null, "A"), new(null, "B")]);
        await PublishedAsync(admin, "E-ticaret listesi", "ETicaret", product.Id, 70m);
        var company = await PostAsync<CompanyDto>(admin, Companies,
            new SaveCompanyRequest("A", CustomerGroup: "Bayi", SalesChannel: "ETicaret", CustomerClass: setting.Classes[0].Key));
        Assert.Equal(70m, await QuoteLinePriceAsync(admin, company.Id, product.Id));

        await SaveAsync(admin, SegmentationFields.CustomerClass, setting.Classes, setting.Version);
        await PublishedAsync(admin, "A listesi", setting.Classes[0].Key, product.Id, 60m);
        Assert.Equal(60m, await QuoteLinePriceAsync(admin, company.Id, product.Id));

        // Firma kartı sınıfı geri verir.
        var card = (await admin.GetFromJsonAsync<CompanyDto>($"{Companies}/{company.Id}"))!;
        Assert.Equal(setting.Classes[0].Key, card.CustomerClass);
    }

    [Fact]
    public async Task List_without_a_stored_field_counts_as_customer_group()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        await PublishedAsync(admin, "Varsayılan", null, product.Id, 100m);
        var list = await PublishedAsync(admin, "Eski bayi listesi", "Bayi", product.Id, 80m);
        var company = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("A", CustomerGroup: "Bayi"));

        // Migration öncesinden kalan liste: alan sütunu boştur.
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [crm].[PriceLists] SET [SegmentField] = NULL WHERE [Id] = {list.Id}"));
        }

        Assert.Equal(80m, (await CalculateAsync(admin, product.Id, company.Id)).ListTotal);
        var setting = await SettingAsync(admin);
        Assert.Equal(1, setting.PublishedLists[SegmentationFields.CustomerGroup]);

        await SaveAsync(admin, SegmentationFields.SalesChannel, []);
        Assert.Equal(100m, (await CalculateAsync(admin, product.Id, company.Id, "Bayi")).ListTotal);
    }

    [Fact]
    public async Task Class_used_by_a_price_list_cannot_be_deleted_and_preview_counts_ready_lists()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await NewProductAsync(admin);
        var setting = await SaveAsync(admin, SegmentationFields.CustomerClass, [new(null, "A"), new(null, "B"), new(null, "C")]);
        await PublishedAsync(admin, "A listesi", setting.Classes[0].Key, product.Id, 60m);

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutAsync(admin, SegmentationFields.CustomerClass, [.. setting.Classes.Skip(1)], setting.Version)).StatusCode);

        // Pasif sınıfa yeni liste açılamaz.
        var passive = await SaveAsync(admin, SegmentationFields.CustomerClass,
            [setting.Classes[0], setting.Classes[1], setting.Classes[2] with { Active = false }], setting.Version);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(Lists,
            new SavePriceListRequest("Pasif", Scope: "Segment", Segment: passive.Classes[2].Key))).StatusCode);

        var leaving = await PreviewAsync(admin, SegmentationFields.CustomerGroup);
        Assert.Equal((1, 0), (leaving.InactiveLists, leaving.NewFieldLists));
        Assert.Equal("A", Assert.Single(leaving.InactiveValues));

        await SaveAsync(admin, SegmentationFields.CustomerGroup, passive.Classes, passive.Version);
        var returning = await PreviewAsync(admin, SegmentationFields.CustomerClass);
        Assert.Equal((0, 1), (returning.InactiveLists, returning.NewFieldLists));
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PostAsJsonAsync($"{Url}/preview", new SegmentationPreviewRequest("SizeBand"))).StatusCode);
    }

    [Fact]
    public async Task Company_writer_without_settings_permission_cannot_change_the_setting()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var writer = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, CompaniesWrite, PricesRead, PricesWrite], Scope.All, writer);
        using var client = await LoginAsync(writer);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Url}/options")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(client, SegmentationFields.SalesChannel, [])).StatusCode);
    }

    private static async Task<SegmentationPreviewDto> PreviewAsync(HttpClient client, string field)
    {
        var response = await client.PostAsJsonAsync($"{Url}/preview", new SegmentationPreviewRequest(field));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SegmentationPreviewDto>())!;
    }

    private static async Task<decimal?> QuoteLinePriceAsync(HttpClient client, Guid companyId, Guid productId)
    {
        var quote = await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Teklif", companyId));
        var line = await PostAsync<QuoteLineDto>(client, "/api/crm/quote-lines", new SaveQuoteLineRequest(quote.Id, ProductId: productId, Quantity: 1m));
        return line.UnitPrice;
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string field, IReadOnlyList<CustomerClassDto> classes, long? version = null) =>
        client.PutAsJsonAsync(Url, new SaveSegmentationRequest(field, classes, version));

    private static async Task<SegmentationSettingsDto> SaveAsync(
        HttpClient client, string field, IReadOnlyList<CustomerClassDto> classes, long? version = null)
    {
        var response = await PutAsync(client, field, classes, version);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SegmentationSettingsDto>())!;
    }

    private static async Task<SegmentationSettingsDto> SettingAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SegmentationSettingsDto>(Url))!;

    private static async Task<ProductDto> NewProductAsync(HttpClient client)
    {
        var unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        return await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("P-1", "Ürün", unit.Id, Status: "Active"));
    }

    // segment null ise varsayılan kapsamlı liste.
    private static async Task<PriceListDto> PublishedAsync(HttpClient client, string name, string? segment, Guid productId, decimal price)
    {
        var list = await PostAsync<PriceListDto>(client, Lists,
            new SavePriceListRequest(name, Scope: segment is null ? "Default" : "Segment", Segment: segment));
        await PostAsync<PriceListItemDto>(client, "/api/crm/price-list-items", new SavePriceListItemRequest(list.Id, productId, 1m, price));
        var response = await client.PutAsJsonAsync($"{Lists}/{list.Id}", new SavePriceListRequest(
            list.Name, list.Currency, list.Scope, list.CompanyId, list.Segment, Status: "Published", Version: list.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PriceListDto>())!;
    }

    private static async Task<PriceCalculationDto> CalculateAsync(HttpClient client, Guid productId, Guid companyId, string? segment = null)
    {
        var response = await client.PostAsJsonAsync("/api/crm/pricing/calculate",
            new PriceCalculationRequestDto(productId, 1m, "TRY", CompanyId: companyId, Segment: segment));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PriceCalculationDto>())!;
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

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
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
