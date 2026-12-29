using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Hacim indiriminin teklif satırına yansıması: mutlu yol, miktar değişimi, elle fiyat, sunulmuş teklif, doğrulama, tenant izolasyonu ve yetki.
/// </summary>
public class LineVolumeDiscountTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Lines = "/api/crm/quote-lines";
    private const string OpportunityLines = "/api/crm/opportunity-lines";

    [Fact]
    public async Task Volume_discount_follows_the_quantity_and_is_frozen_once_presented()
    {
        using HttpClient client = await NewAdminClientAsync();
        (Guid productId, Guid discountListId, Guid companyId) = await SetUpCatalogAsync(client);
        QuoteDto quote = await NewQuoteAsync(client, companyId);

        QuoteLineDto line = await PostAsync<QuoteLineDto>(client, Lines, new SaveQuoteLineRequest(quote.Id, ProductId: productId, Quantity: 12m));
        Assert.Equal((10m, 120m, 6m, 6m, 114m), (line.UnitPrice, line.ListAmount, line.VolumeDiscount, line.LineDiscount, line.Net));
        Assert.Equal(discountListId, line.VolumeDiscountListId);
        Assert.False(line.PriceOverridden);

        // 4 adet aralığın altında: indirim sıfırlanır; 50 adet üst kademe.
        line = await UpdateAsync(client, line, Echo(line) with { Quantity = 4m });
        Assert.Equal((0m, 40m), (line.VolumeDiscount, line.Net));
        Assert.Null(line.VolumeDiscountListId);
        line = await UpdateAsync(client, line, Echo(line) with { Quantity = 50m });
        Assert.Equal((60m, 440m), (line.VolumeDiscount, line.Net));

        QuoteDto totals = await GetQuoteAsync(client, quote.Id);
        Assert.Equal((500m, 60m, 440m), (totals.ListTotal, totals.DiscountTotal, totals.NetTotal));

        HttpResponseMessage present = await client.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/present", new QuoteTransitionRequest(totals.Version));
        Assert.True(present.StatusCode == HttpStatusCode.OK, await present.Content.ReadAsStringAsync());
        // Satırın düştüğü "50 ve üzeri" kademesi sonradan değişse de sunulmuş teklif sabit kalır.
        DiscountListRangeDto top = (await client.GetFromJsonAsync<CrmPage<DiscountListRangeDto>>($"/api/crm/discount-list-ranges?discountListId={discountListId}"))!
            .Items.Single(r => r.BeginQuantity == 50m);
        HttpResponseMessage change = await client.PutAsJsonAsync($"/api/crm/discount-list-ranges/{top.Id}",
            new SaveDiscountListRangeRequest(discountListId, top.BeginQuantity, 50m, top.EndQuantity, top.Version));
        Assert.True(change.StatusCode == HttpStatusCode.OK, await change.Content.ReadAsStringAsync());
        Assert.Equal(440m, (await GetQuoteAsync(client, quote.Id)).NetTotal);
    }

    [Fact]
    public async Task A_manually_priced_line_gets_no_volume_discount_and_client_values_are_ignored()
    {
        using HttpClient client = await NewAdminClientAsync();
        (Guid productId, _, Guid companyId) = await SetUpCatalogAsync(client);
        QuoteDto quote = await NewQuoteAsync(client, companyId);

        QuoteLineDto line = await PostAsync<QuoteLineDto>(client, Lines,
            new SaveQuoteLineRequest(quote.Id, ProductId: productId, Quantity: 12m, UnitPrice: 9m));
        Assert.True(line.PriceOverridden);
        Assert.Equal((0m, 108m), (line.VolumeDiscount, line.Net));

        line = await UpdateAsync(client, line, Echo(line) with { Quantity = 50m });
        Assert.Equal((9m, 0m, 450m), (line.UnitPrice, line.VolumeDiscount, line.Net));

        // Gövdedeki hacim alanları yazılmaz.
        HttpResponseMessage forged = await client.PostAsJsonAsync(Lines,
            new { quoteId = quote.Id, productId, quantity = 4m, volumeDiscount = 30m, volumeDiscountPercent = 90m, priceOverridden = true });
        Assert.True(forged.StatusCode == HttpStatusCode.Created, await forged.Content.ReadAsStringAsync());
        QuoteLineDto plain = (await forged.Content.ReadFromJsonAsync<QuoteLineDto>())!;
        Assert.Equal((0m, 40m, false), (plain.VolumeDiscount, plain.Net, plain.PriceOverridden));
    }

    [Fact]
    public async Task A_fixed_line_discount_above_the_discounted_amount_is_rejected()
    {
        using HttpClient client = await NewAdminClientAsync();
        (Guid productId, _, Guid companyId) = await SetUpCatalogAsync(client);
        QuoteDto quote = await NewQuoteAsync(client, companyId);

        HttpResponseMessage response = await client.PostAsJsonAsync(Lines,
            new SaveQuoteLineRequest(quote.Id, ProductId: productId, Quantity: 12m, DiscountKind: "Amount", DiscountValue: 115m));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("discountValue", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Another_tenant_cannot_see_or_change_the_discounted_line()
    {
        using HttpClient clientA = await NewAdminClientAsync();
        using HttpClient clientB = await NewAdminClientAsync();
        (Guid productId, _, Guid companyId) = await SetUpCatalogAsync(clientA);
        QuoteDto quote = await NewQuoteAsync(clientA, companyId);
        QuoteLineDto line = await PostAsync<QuoteLineDto>(clientA, Lines, new SaveQuoteLineRequest(quote.Id, ProductId: productId, Quantity: 12m));

        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Lines}/{line.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"{Lines}/{line.Id}", Echo(line) with { Quantity = 50m })).StatusCode);
    }

    [Fact]
    public async Task Volume_discount_needs_no_discount_permission_but_manual_discount_and_price_do()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        ModulixUser rep = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(
            tenant.Id, ["crm.quotes.read", "crm.quotes.write", "crm.companies.read", "crm.products.read", "crm.prices.read"], rep);
        using HttpClient adminClient = await LoginAsync(admin);
        using HttpClient repClient = await LoginAsync(rep);
        (Guid productId, _, Guid companyId) = await SetUpCatalogAsync(adminClient);
        QuoteDto quote = await NewQuoteAsync(repClient, companyId);

        QuoteLineDto line = await PostAsync<QuoteLineDto>(repClient, Lines, new SaveQuoteLineRequest(quote.Id, ProductId: productId, Quantity: 12m));
        Assert.Equal(6m, line.VolumeDiscount);

        HttpResponseMessage discount = await repClient.PutAsJsonAsync($"{Lines}/{line.Id}", Echo(line) with { DiscountKind = "Percent", DiscountValue = 10m });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, discount.StatusCode);
        Assert.Contains("discountValue", await discount.Content.ReadAsStringAsync());
        HttpResponseMessage price = await repClient.PutAsJsonAsync($"{Lines}/{line.Id}", Echo(line) with { UnitPrice = 1m });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, price.StatusCode);
        Assert.Contains("unitPrice", await price.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Opportunity_lines_get_the_volume_discount_and_the_import_reprices_only_system_priced_lines()
    {
        using HttpClient client = await NewAdminClientAsync();
        (Guid productId, Guid discountListId, Guid companyId) = await SetUpCatalogAsync(client);
        OpportunityDto opportunity = await NewOpportunityAsync(client, companyId);

        OpportunityLineDto line = await PostAsync<OpportunityLineDto>(client, OpportunityLines,
            new SaveOpportunityLineRequest(opportunity.Id, ProductId: productId, Quantity: 12m));
        Assert.Equal((10m, 6m, 114m), (line.UnitPrice, line.VolumeDiscount, line.LineTotal));
        Assert.Equal(discountListId, line.VolumeDiscountListId);
        Assert.False(line.PriceOverridden);
        Assert.Equal(114m, (await GetOpportunityAsync(client, opportunity.Id)).Amount);

        // Saklı fiyatın geri gönderilmesi elle fiyat sayılmaz; miktar değişince indirim yeniden çözülür.
        line = await UpdateOpportunityLineAsync(client, line, EchoOpportunity(line) with { Quantity = 50m });
        Assert.Equal((60m, 440m), (line.VolumeDiscount, line.LineTotal));
        Assert.False(line.PriceOverridden);

        OpportunityLineDto manual = await PostAsync<OpportunityLineDto>(client, OpportunityLines,
            new SaveOpportunityLineRequest(opportunity.Id, ProductId: productId, Quantity: 12m, UnitPrice: 9m));
        Assert.Equal((true, 0m, 108m), (manual.PriceOverridden, manual.VolumeDiscount, manual.LineTotal));

        QuoteDto quote = await PostAsync<QuoteDto>(client, "/api/crm/quotes",
            new SaveQuoteRequest("Teklif", companyId, OpportunityId: opportunity.Id, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        HttpResponseMessage import = await client.PostAsync($"/api/crm/quotes/{quote.Id}/import-opportunity-lines", null);
        Assert.True(import.IsSuccessStatusCode, await import.Content.ReadAsStringAsync());
        List<QuoteLineDto> imported = (await client.GetFromJsonAsync<CrmPage<QuoteLineDto>>($"{Lines}?quoteId={quote.Id}"))!
            .Items.OrderBy(l => l.Position).ToList();
        Assert.Equal([60m, 0m], imported.Select(l => l.VolumeDiscount));
        Assert.Equal([440m, 108m], imported.Select(l => l.Net));
    }

    [Fact]
    public async Task Opportunity_volume_discount_is_hidden_without_the_amount_permission_but_still_recalculated()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        ModulixUser blind = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, ["crm.opportunities.read", "crm.opportunities.write"], Scope.All, blind);
        using HttpClient adminClient = await LoginAsync(admin);
        using HttpClient blindClient = await LoginAsync(blind);
        (Guid productId, _, Guid companyId) = await SetUpCatalogAsync(adminClient);
        OpportunityDto opportunity = await NewOpportunityAsync(adminClient, companyId);

        OpportunityLineDto created = await PostAsync<OpportunityLineDto>(blindClient, OpportunityLines,
            new SaveOpportunityLineRequest(opportunity.Id, ProductId: productId, Quantity: 12m));
        Assert.Null(created.VolumeDiscount);
        Assert.Null(created.VolumeDiscountListName);

        await UpdateOpportunityLineAsync(blindClient, created, EchoOpportunity(created) with { Quantity = 4m });
        OpportunityLineDto stored = (await adminClient.GetFromJsonAsync<OpportunityLineDto>($"{OpportunityLines}/{created.Id}"))!;
        Assert.Equal((10m, 0m, 40m), (stored.UnitPrice, stored.VolumeDiscount, stored.LineTotal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_the_manual_price_permission_a_manual_quote_line_cannot_change_quantity_or_unit(bool legacy)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        ModulixUser rep = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(
            tenant.Id, ["crm.quotes.read", "crm.quotes.write", "crm.companies.read", "crm.products.read", "crm.prices.read"], rep);
        using HttpClient adminClient = await LoginAsync(admin);
        using HttpClient repClient = await LoginAsync(rep);
        (Guid productId, _, Guid companyId) = await SetUpCatalogAsync(adminClient);
        MeasureUnitDto box = await PostAsync<MeasureUnitDto>(adminClient, "/api/crm/units", new SaveMeasureUnitRequest("KT", "Kutu", "count", 12m));
        QuoteDto quote = await NewQuoteAsync(repClient, companyId);
        QuoteLineDto line = await PostAsync<QuoteLineDto>(adminClient, Lines,
            new SaveQuoteLineRequest(quote.Id, ProductId: productId, Quantity: 12m, UnitPrice: 9m));
        if (legacy)
        {
            await ClearPriceFlagAsync(tenant.Id, "crm.QuoteLines", line.Id);
        }

        line = (await repClient.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        SaveQuoteLineRequest[] changes =
        [
            Echo(line) with { UnitPrice = null, Quantity = 50m },
            Echo(line) with { UnitPrice = null, UnitId = box.Id },
        ];
        foreach (SaveQuoteLineRequest change in changes)
        {
            HttpResponseMessage response = await repClient.PutAsJsonAsync($"{Lines}/{line.Id}", change);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Contains("unitPrice", await response.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_the_amount_permission_a_manual_opportunity_line_is_repriced_only_on_a_unit_change(bool legacy)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        ModulixUser blind = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, ["crm.opportunities.read", "crm.opportunities.write"], Scope.All, blind);
        using HttpClient adminClient = await LoginAsync(admin);
        using HttpClient blindClient = await LoginAsync(blind);
        (Guid productId, _, Guid companyId) = await SetUpCatalogAsync(adminClient);
        MeasureUnitDto box = await PostAsync<MeasureUnitDto>(adminClient, "/api/crm/units", new SaveMeasureUnitRequest("KT", "Kutu", "count", 12m));
        OpportunityDto opportunity = await NewOpportunityAsync(adminClient, companyId);
        OpportunityLineDto line = await PostAsync<OpportunityLineDto>(adminClient, OpportunityLines,
            new SaveOpportunityLineRequest(opportunity.Id, ProductId: productId, Quantity: 12m, UnitPrice: 9m));
        if (legacy)
        {
            await ClearPriceFlagAsync(tenant.Id, "crm.OpportunityLines", line.Id);
        }

        OpportunityLineDto hidden = (await blindClient.GetFromJsonAsync<OpportunityLineDto>($"{OpportunityLines}/{line.Id}"))!;
        hidden = await UpdateOpportunityLineAsync(blindClient, hidden, EchoOpportunity(hidden) with { Quantity = 50m });
        OpportunityLineDto stored = (await adminClient.GetFromJsonAsync<OpportunityLineDto>($"{OpportunityLines}/{line.Id}"))!;
        Assert.Equal((9m, true, 0m), (stored.UnitPrice, stored.PriceOverridden, stored.VolumeDiscount));

        await UpdateOpportunityLineAsync(blindClient, hidden, EchoOpportunity(hidden) with { UnitId = box.Id });
        stored = (await adminClient.GetFromJsonAsync<OpportunityLineDto>($"{OpportunityLines}/{line.Id}"))!;
        Assert.False(stored.PriceOverridden);
        Assert.NotEqual(9m, stored.UnitPrice);
    }

    // Bu alandan önceki satırı taklit eder: "elle fiyat" işareti bilinmiyor.
    private async Task ClearPriceFlagAsync(Guid tenantId, string table, Guid lineId) =>
        Assert.Equal(1, await factory.ScalarAsync<int>(
            tenantId, $"UPDATE {table} SET PriceOverridden = NULL WHERE Id = @id; SELECT @@ROWCOUNT;", ("@id", lineId)));

    private static SaveOpportunityLineRequest EchoOpportunity(OpportunityLineDto l) => new(
        l.OpportunityId, l.Name, l.ProductId, l.UnitId, l.UnitName, l.Quantity, l.UnitPrice, l.DiscountKind, l.DiscountValue, l.Description,
        l.Position, l.Version);

    private static async Task<OpportunityDto> NewOpportunityAsync(HttpClient client, Guid companyId)
    {
        PriceListDto list = (await client.GetFromJsonAsync<CrmPage<PriceListDto>>("/api/crm/price-lists"))!.Items.Single();
        return await PostAsync<OpportunityDto>(client, "/api/crm/opportunities",
            new SaveOpportunityRequest("Fırsat", companyId, Currency: "TRY", PriceListId: list.Id, AmountSource: "Lines"));
    }

    private static async Task<OpportunityDto> GetOpportunityAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<OpportunityDto>($"/api/crm/opportunities/{id}"))!;

    private static async Task<OpportunityLineDto> UpdateOpportunityLineAsync(
        HttpClient client, OpportunityLineDto line, SaveOpportunityLineRequest request)
    {
        HttpResponseMessage response = await client.PutAsJsonAsync($"{OpportunityLines}/{line.Id}", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<OpportunityLineDto>())!;
    }

    private static SaveQuoteLineRequest Echo(QuoteLineDto l) => new(
        l.QuoteId, l.Name, l.Kind, l.ProductId, l.Quantity, l.UnitPrice, l.UnitId, l.DiscountKind, l.DiscountValue, l.TaxRatePercent, l.TaxCode,
        l.Role, l.IsSelected, l.ParentStableKey, l.RecurringPeriod, l.Description, l.GroupName, l.Position, l.UnitCost, l.Version);

    // Birim fiyatı 10 TRY olan yayımlı liste; 10 ve üzeri %5, 50 ve üzeri %12 indirim listesi.
    internal static async Task<(Guid ProductId, Guid DiscountListId, Guid CompanyId)> SetUpCatalogAsync(HttpClient client)
    {
        MeasureUnitDto unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        ProductDto product = await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("HCM", "Ürün", unit.Id, Status: "Active"));
        PriceListDto list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Liste", Scope: "Default"));
        DiscountListDto discounts = await PostAsync<DiscountListDto>(client, "/api/crm/discount-lists", new SaveDiscountListRequest("Hacim"));
        await PostAsync<DiscountListRangeDto>(client, "/api/crm/discount-list-ranges", new SaveDiscountListRangeRequest(discounts.Id, 10m, 5m, 49m));
        await PostAsync<DiscountListRangeDto>(client, "/api/crm/discount-list-ranges", new SaveDiscountListRangeRequest(discounts.Id, 50m, 12m));
        await PostAsync<PriceListItemDto>(client, "/api/crm/price-list-items",
            new SavePriceListItemRequest(list.Id, product.Id, 1m, 10m, DiscountListId: discounts.Id));
        HttpResponseMessage publish = await client.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}",
            new SavePriceListRequest(list.Name, list.Currency, list.Scope, list.CompanyId, list.Segment, list.ValidFrom, list.ValidTo, "Published", list.TierMethod, list.Version));
        Assert.True(publish.StatusCode == HttpStatusCode.OK, await publish.Content.ReadAsStringAsync());
        CompanyDto company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest($"Hacim {Guid.NewGuid():N}"[..14]));
        return (product.Id, discounts.Id, company.Id);
    }

    private static Task<QuoteDto> NewQuoteAsync(HttpClient client, Guid companyId) =>
        PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Teklif", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));

    private static async Task<QuoteDto> GetQuoteAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{id}"))!;

    private static async Task<QuoteLineDto> UpdateAsync(HttpClient client, QuoteLineDto line, SaveQuoteLineRequest request)
    {
        HttpResponseMessage response = await client.PutAsJsonAsync($"{Lines}/{line.Id}", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<QuoteLineDto>())!;
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<HttpClient> NewAdminClientAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return await LoginAsync(admin);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
