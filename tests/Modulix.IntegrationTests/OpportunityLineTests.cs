using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Fırsat ürün satırları: sunucuda hesaplanan satır tutarı, Lines kaynağında fırsat tutarı = satır toplamı, kaynak geçişi, doğrulama,
/// kapalı fırsat kilidi, tenant izolasyonu, tutar izni (fiyat alanları), "Fırsattan ürünleri al" ucu ve teklif eşitlemesinde Lines → Manual.
/// </summary>
public class OpportunityLineTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Lines = "/api/crm/opportunity-lines";

    private static readonly string[] SalesPermissions =
    [
        CompaniesRead, CompaniesWrite, OpportunitiesRead, OpportunitiesWrite, OpportunityAmountsRead, OpportunitiesClose,
        QuotesRead, QuotesWrite, QuotesPresent, QuotesDiscount, QuotesManualPrice, PricesRead, PricesWrite, "core.settings.manage",
    ];

    [Fact]
    public async Task Lines_are_added_updated_and_deleted_and_the_line_total_and_lines_mode_amount_are_computed_on_the_server()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var opp = await OpportunityAsync(client, await CompanyIdAsync(client), "Satırlı", amountSource: "Lines");
        Assert.Equal(0m, opp.Amount);

        var first = await PostAsync<OpportunityLineDto>(client, Lines, new SaveOpportunityLineRequest(opp.Id, "Palet", Quantity: 2m, UnitPrice: 100m));
        Assert.Equal(200m, first.LineTotal);
        var second = await PostAsync<OpportunityLineDto>(client, Lines,
            new SaveOpportunityLineRequest(opp.Id, "Hizmet", Quantity: 1m, UnitPrice: 300m, DiscountKind: "Percent", DiscountValue: 10m));
        Assert.Equal(270m, second.LineTotal);
        Assert.Equal(470m, (await GetOpportunityAsync(client, opp.Id)).Amount);

        // İstemcinin gönderdiği satır tutarı kaynak değildir; güncelleme toplamı yeniden hesaplar.
        var update = await client.PutAsJsonAsync($"{Lines}/{first.Id}", new SaveOpportunityLineRequest(opp.Id, "Palet", Quantity: 3m, UnitPrice: 100m, Version: first.Version));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(300m, (await update.Content.ReadFromJsonAsync<OpportunityLineDto>())!.LineTotal);
        Assert.Equal(570m, (await GetOpportunityAsync(client, opp.Id)).Amount);

        var current = (await client.GetFromJsonAsync<OpportunityLineDto>($"{Lines}/{second.Id}"))!;
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Lines}/{second.Id}?version={current.Version}")).StatusCode);
        Assert.Equal(300m, (await GetOpportunityAsync(client, opp.Id)).Amount);
        Assert.Single((await client.GetFromJsonAsync<CrmPage<OpportunityLineDto>>($"{Lines}?opportunityId={opp.Id}"))!.Items);
    }

    [Fact]
    public async Task Switching_from_manual_to_lines_takes_the_line_sum_and_a_manual_amount_is_rejected_in_lines_mode()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var opp = await OpportunityAsync(client, await CompanyIdAsync(client), "Geçiş", amount: 999m);
        await PostAsync<OpportunityLineDto>(client, Lines, new SaveOpportunityLineRequest(opp.Id, "Kalem", Quantity: 4m, UnitPrice: 25m));
        Assert.Equal(999m, (await GetOpportunityAsync(client, opp.Id)).Amount); // Manual: satır tutarı dokunmaz

        var current = await GetOpportunityAsync(client, opp.Id);
        var toLines = await client.PutAsJsonAsync($"/api/crm/opportunities/{opp.Id}", Save(current) with { AmountSource = "Lines" });
        Assert.Equal(HttpStatusCode.OK, toLines.StatusCode);
        var switched = (await toLines.Content.ReadFromJsonAsync<OpportunityDto>())!;
        Assert.Equal(("Lines", 100m), (switched.AmountSource, switched.Amount));

        var manual = await client.PutAsJsonAsync($"/api/crm/opportunities/{opp.Id}", Save(switched) with { Amount = 5m });
        Assert.Contains("amount", (await ProblemAsync(manual)).Errors.Keys);

        // Lines'tan Manual'a dönüşte son tutar kalır.
        var back = await client.PutAsJsonAsync($"/api/crm/opportunities/{opp.Id}", Save(switched) with { AmountSource = "Manual" });
        Assert.Equal(("Manual", 100m), ((await back.Content.ReadFromJsonAsync<OpportunityDto>())!.AmountSource, 100m));
    }

    [Fact]
    public async Task Invalid_lines_closed_opportunities_currency_changes_and_price_list_currency_mismatch_are_rejected()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var opp = await OpportunityAsync(client, await CompanyIdAsync(client), "Doğrulama");

        Assert.Contains("quantity", (await ProblemAsync(await client.PostAsJsonAsync(Lines, new SaveOpportunityLineRequest(opp.Id, "X", Quantity: 0m, UnitPrice: 1m)))).Errors.Keys);
        Assert.Contains("quantity", (await ProblemAsync(await client.PostAsJsonAsync(Lines, new SaveOpportunityLineRequest(opp.Id, "X", Quantity: -1m, UnitPrice: 1m)))).Errors.Keys);
        Assert.Contains("discountValue", (await ProblemAsync(await client.PostAsJsonAsync(Lines,
            new SaveOpportunityLineRequest(opp.Id, "X", Quantity: 1m, UnitPrice: 10m, DiscountKind: "Percent", DiscountValue: 101m)))).Errors.Keys);
        Assert.Contains("discountValue", (await ProblemAsync(await client.PostAsJsonAsync(Lines,
            new SaveOpportunityLineRequest(opp.Id, "X", Quantity: 1m, UnitPrice: 10m, DiscountKind: "Amount", DiscountValue: 11m)))).Errors.Keys);
        Assert.Contains("name", (await ProblemAsync(await client.PostAsJsonAsync(Lines, new SaveOpportunityLineRequest(opp.Id, "  ", Quantity: 1m, UnitPrice: 1m)))).Errors.Keys);

        // Satır varken para birimi değiştirilemez.
        await PostAsync<OpportunityLineDto>(client, Lines, new SaveOpportunityLineRequest(opp.Id, "Kalem", Quantity: 1m, UnitPrice: 10m));
        var currentOpp = await GetOpportunityAsync(client, opp.Id);
        Assert.Contains("currency", (await ProblemAsync(await client.PutAsJsonAsync($"/api/crm/opportunities/{opp.Id}", Save(currentOpp) with { Currency = "USD" }))).Errors.Keys);

        // Fiyat listesinin para birimi fırsatınkiyle aynı olmalı.
        var usdList = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Dolar liste", "USD"));
        Assert.Contains("priceListId", (await ProblemAsync(await client.PutAsJsonAsync($"/api/crm/opportunities/{opp.Id}", Save(currentOpp) with { PriceListId = usdList.Id }))).Errors.Keys);

        // Kapalı fırsatta satır eklenemez, düzenlenemez, silinemez.
        var line = (await client.GetFromJsonAsync<CrmPage<OpportunityLineDto>>($"{Lines}?opportunityId={opp.Id}"))!.Items.Single();
        var win = await client.PostAsJsonAsync($"/api/crm/opportunities/{opp.Id}/win", new WinOpportunityRequestDto(currentOpp.Version));
        Assert.True(win.IsSuccessStatusCode, await win.Content.ReadAsStringAsync());
        Assert.Contains("opportunityId", (await ProblemAsync(await client.PostAsJsonAsync(Lines, new SaveOpportunityLineRequest(opp.Id, "Geç", Quantity: 1m, UnitPrice: 1m)))).Errors.Keys);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PutAsJsonAsync($"{Lines}/{line.Id}", new SaveOpportunityLineRequest(opp.Id, "Değişti", Quantity: 2m, UnitPrice: 10m, Version: line.Version))).StatusCode);
        Assert.True((await client.DeleteAsync($"{Lines}/{line.Id}?version={line.Version}")).StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Another_tenant_cannot_see_or_change_opportunity_lines()
    {
        var (_, adminA) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var oppA = await OpportunityAsync(clientA, await CompanyIdAsync(clientA), "A fırsatı");
        var lineA = await PostAsync<OpportunityLineDto>(clientA, Lines, new SaveOpportunityLineRequest(oppA.Id, "Yalnız A", Quantity: 1m, UnitPrice: 10m));

        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Lines}/{lineA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"{Lines}/{lineA.Id}", new SaveOpportunityLineRequest(oppA.Id, "Ele geçti", Quantity: 1m, UnitPrice: 1m, Version: lineA.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"{Lines}/{lineA.Id}?version={lineA.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await clientB.PostAsJsonAsync(Lines, new SaveOpportunityLineRequest(oppA.Id, "B yazar", Quantity: 1m, UnitPrice: 1m))).StatusCode);
        Assert.Empty((await clientB.GetFromJsonAsync<CrmPage<OpportunityLineDto>>($"{Lines}?opportunityId={oppA.Id}"))!.Items);
        Assert.Single((await clientA.GetFromJsonAsync<CrmPage<OpportunityLineDto>>($"{Lines}?opportunityId={oppA.Id}"))!.Items);
    }

    [Fact]
    public async Task Lines_need_the_opportunity_permissions_and_prices_are_hidden_and_cannot_be_sent_without_the_amount_permission()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var opp = await OpportunityAsync(adminClient, await CompanyIdAsync(adminClient), "Yetkili", amountSource: "Lines");
        var seen = await PostAsync<OpportunityLineDto>(adminClient, Lines, new SaveOpportunityLineRequest(opp.Id, "Fiyatlı", Quantity: 2m, UnitPrice: 50m));

        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [OpportunitiesRead], Scope.All, reader);
        var blind = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [OpportunitiesRead, OpportunitiesWrite], Scope.All, blind);
        using var readerClient = await LoginAsync(reader);
        using var blindClient = await LoginAsync(blind);

        // Yalnız okuma izni: yazamaz, okur.
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"{Lines}?opportunityId={opp.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync(Lines, new SaveOpportunityLineRequest(opp.Id, "Yasak", Quantity: 1m, UnitPrice: 1m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PutAsJsonAsync($"{Lines}/{seen.Id}", new SaveOpportunityLineRequest(opp.Id, "Yasak", Quantity: 1m, Version: seen.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.DeleteAsync($"{Lines}/{seen.Id}?version={seen.Version}")).StatusCode);

        // Tutar izni yok: fiyat alanları boş döner; gönderilen fiyat ve indirim yok sayılır (fiyat listesi yoksa 0, indirim yok).
        var masked = (await blindClient.GetFromJsonAsync<OpportunityLineDto>($"{Lines}/{seen.Id}"))!;
        Assert.Equal("Fiyatlı", masked.Name);
        Assert.Null(masked.UnitPrice);
        Assert.Null(masked.LineTotal);
        Assert.Null(masked.DiscountKind);
        // Gizli alan göndermek reddedilir (403); gönderilmezse sunucu fiyatı fiyat listesinden çözer (liste yoksa 0), indirim yoktur.
        Assert.Equal(HttpStatusCode.Forbidden, (await blindClient.PostAsJsonAsync(Lines,
            new SaveOpportunityLineRequest(opp.Id, "Gizli fiyat", Quantity: 3m, UnitPrice: 9999m, DiscountKind: "Percent", DiscountValue: 50m))).StatusCode);
        var created = await PostAsync<OpportunityLineDto>(blindClient, Lines, new SaveOpportunityLineRequest(opp.Id, "Fiyatsız", Quantity: 3m));
        Assert.Null(created.UnitPrice);
        var stored = (await adminClient.GetFromJsonAsync<OpportunityLineDto>($"{Lines}/{created.Id}"))!;
        Assert.Equal((0m, "None", 0m), (stored.UnitPrice, stored.DiscountKind, stored.LineTotal));

        // Var olan satırın fiyatı, fiyatsız kullanıcının düzenlemesiyle bozulmaz.
        var edit = await blindClient.PutAsJsonAsync($"{Lines}/{seen.Id}", new SaveOpportunityLineRequest(opp.Id, "Fiyatlı", Quantity: 2m, Description: "not", Version: seen.Version));
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Equal(100m, (await adminClient.GetFromJsonAsync<OpportunityLineDto>($"{Lines}/{seen.Id}"))!.LineTotal);
    }

    [Fact]
    public async Task Importing_opportunity_lines_adds_quote_lines_and_is_refused_for_missing_amount_permission_non_draft_and_other_currency_quotes()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var companyId = await CompanyIdAsync(client);
        var opp = await OpportunityAsync(client, companyId, "Aktarım");
        await PostAsync<OpportunityLineDto>(client, Lines, new SaveOpportunityLineRequest(opp.Id, "Palet", Quantity: 2m, UnitPrice: 100m, DiscountKind: "Percent", DiscountValue: 10m));
        await PostAsync<OpportunityLineDto>(client, Lines, new SaveOpportunityLineRequest(opp.Id, "Montaj", Quantity: 1m, UnitPrice: 50m));

        var quote = await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Teklif", companyId, OpportunityId: opp.Id, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        await PostAsync<QuoteLineDto>(client, "/api/crm/quote-lines", new SaveQuoteLineRequest(quote.Id, "Mevcut", "Free", null, 1m, 10m));

        var import = await client.PostAsync($"/api/crm/quotes/{quote.Id}/import-opportunity-lines", null);
        Assert.True(import.IsSuccessStatusCode, await import.Content.ReadAsStringAsync());
        Assert.Equal(2, (await import.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>())!["imported"]!.GetValue<int>());
        var quoteLines = (await client.GetFromJsonAsync<CrmPage<QuoteLineDto>>($"/api/crm/quote-lines?quoteId={quote.Id}"))!.Items.OrderBy(l => l.Position).ToList();
        Assert.Equal(["Mevcut", "Palet", "Montaj"], quoteLines.Select(l => l.Name));
        Assert.Equal((2m, 100m, "Percent", 10m), (quoteLines[1].Quantity, quoteLines[1].UnitPrice, quoteLines[1].DiscountKind, quoteLines[1].DiscountValue));

        // Para birimi farklı teklif: reddedilir.
        var usdQuote = await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Dolar", companyId, OpportunityId: opp.Id, Currency: "USD", ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsync($"/api/crm/quotes/{usdQuote.Id}/import-opportunity-lines", null)).StatusCode);

        // Fırsata bağlı olmayan teklif: reddedilir.
        var loose = await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Bağsız", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsync($"/api/crm/quotes/{loose.Id}/import-opportunity-lines", null)).StatusCode);

        // Taslak olmayan teklif: reddedilir.
        var sent = await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Sunulan", companyId, OpportunityId: opp.Id, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        await PostAsync<QuoteLineDto>(client, "/api/crm/quote-lines", new SaveQuoteLineRequest(sent.Id, "K", "Free", null, 1m, 10m));
        var present = await client.PostAsJsonAsync($"/api/crm/quotes/{sent.Id}/present", new QuoteTransitionRequest((await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{sent.Id}"))!.Version));
        Assert.True(present.IsSuccessStatusCode, await present.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsync($"/api/crm/quotes/{sent.Id}/import-opportunity-lines", null)).StatusCode);

        // Tutar izni olmayan kullanıcı (teklif yazabilir) 403 alır; teklif yazma izni olmayan da 403.
        var noAmounts = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [OpportunitiesRead, QuotesRead, QuotesWrite, CompaniesRead], Scope.All, noAmounts);
        var readOnly = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [OpportunitiesRead, OpportunityAmountsRead, QuotesRead, CompaniesRead], Scope.All, readOnly);
        using var noAmountsClient = await LoginAsync(noAmounts);
        using var readOnlyClient = await LoginAsync(readOnly);
        var second = await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("İkinci", companyId, OpportunityId: opp.Id, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        Assert.Equal(HttpStatusCode.Forbidden, (await noAmountsClient.PostAsync($"/api/crm/quotes/{second.Id}/import-opportunity-lines", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnlyClient.PostAsync($"/api/crm/quotes/{second.Id}/import-opportunity-lines", null)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<CrmPage<QuoteLineDto>>($"/api/crm/quote-lines?quoteId={second.Id}"))!.Items);
    }

    [Fact]
    public async Task Importing_into_another_tenants_quote_is_not_found_and_an_opportunity_without_lines_gives_a_validation_error()
    {
        var (_, adminA) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var companyA = await CompanyIdAsync(clientA);
        var oppA = await OpportunityAsync(clientA, companyA, "Satırsız");
        var quoteA = await PostAsync<QuoteDto>(clientA, "/api/crm/quotes", new SaveQuoteRequest("A teklifi", companyA, OpportunityId: oppA.Id, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await clientA.PostAsync($"/api/crm/quotes/{quoteA.Id}/import-opportunity-lines", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PostAsync($"/api/crm/quotes/{quoteA.Id}/import-opportunity-lines", null)).StatusCode);
    }

    [Fact]
    public async Task Syncing_the_quote_amount_switches_a_lines_mode_opportunity_to_manual()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var companyId = await CompanyIdAsync(client);
        var opp = await OpportunityAsync(client, companyId, "Eşitleme", amountSource: "Lines");
        await PostAsync<OpportunityLineDto>(client, Lines, new SaveOpportunityLineRequest(opp.Id, "Kalem", Quantity: 1m, UnitPrice: 40m));
        Assert.Equal(40m, (await GetOpportunityAsync(client, opp.Id)).Amount);

        var settings = await client.PutAsJsonAsync("/api/settings", new Modulix.Shared.Settings.SaveSettingsRequest(
            new Dictionary<string, Modulix.Shared.Settings.SettingWriteDto> { ["crm.quote.sync-opportunity-amount"] = new("true", 0) }));
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);

        var quote = await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Teklif", companyId, OpportunityId: opp.Id, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        await PostAsync<QuoteLineDto>(client, "/api/crm/quote-lines", new SaveQuoteLineRequest(quote.Id, "Kalem", "Free", null, 1m, 1000m));
        var present = await client.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/present", new QuoteTransitionRequest((await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!.Version));
        Assert.True(present.IsSuccessStatusCode, await present.Content.ReadAsStringAsync());
        var presented = (await present.Content.ReadFromJsonAsync<QuoteDto>())!;

        var current = await GetOpportunityAsync(client, opp.Id);
        var set = await client.PostAsJsonAsync($"/api/crm/opportunities/{opp.Id}/primary-quote", new SetPrimaryQuoteRequest(current.Version, presented.Id));
        Assert.True(set.StatusCode == HttpStatusCode.OK, await set.Content.ReadAsStringAsync());
        var synced = (await set.Content.ReadFromJsonAsync<OpportunityDto>())!;
        Assert.Equal(("Manual", presented.NetTotal), (synced.AmountSource, synced.Amount));
    }

    [Fact]
    public async Task A_user_without_the_amount_permission_cannot_change_the_amount_source()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var opp = await OpportunityAsync(adminClient, await CompanyIdAsync(adminClient), "Kaynak yetkisi", amount: 10m);

        var blind = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [OpportunitiesRead, OpportunitiesWrite], Scope.All, blind);
        using var blindClient = await LoginAsync(blind);

        var current = await GetOpportunityAsync(adminClient, opp.Id);
        var denied = await blindClient.PutAsJsonAsync($"/api/crm/opportunities/{opp.Id}", Save(current) with { AmountSource = "Lines" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("Manual", (await GetOpportunityAsync(adminClient, opp.Id)).AmountSource);

        // Yetkili kullanıcı aynı değişikliği yapabilir.
        var allowed = await adminClient.PutAsJsonAsync($"/api/crm/opportunities/{opp.Id}", Save(current) with { AmountSource = "Lines" });
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Writing_a_line_in_lines_mode_bumps_the_opportunity_version()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var opp = await OpportunityAsync(client, await CompanyIdAsync(client), "Sürüm", amountSource: "Lines");
        var before = (await GetOpportunityAsync(client, opp.Id)).Version;

        await PostAsync<OpportunityLineDto>(client, Lines, new SaveOpportunityLineRequest(opp.Id, "Kalem", Quantity: 1m, UnitPrice: 5m));

        Assert.NotEqual(before, (await GetOpportunityAsync(client, opp.Id)).Version);
    }

    private static SaveOpportunityRequest Save(OpportunityDto o) =>
        new(o.Title, o.CompanyId, Amount: o.Amount, Currency: o.Currency, ExpectedCloseDate: o.ExpectedCloseDate, Version: o.Version,
            PriceListId: o.PriceListId, AmountSource: o.AmountSource);

    private static async Task<OpportunityDto> GetOpportunityAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<OpportunityDto>($"/api/crm/opportunities/{id}"))!;

    private static async Task<Guid> CompanyIdAsync(HttpClient client) =>
        (await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..14]))).Id;

    private static async Task<OpportunityDto> OpportunityAsync(HttpClient client, Guid companyId, string title, decimal? amount = null, string? amountSource = null) =>
        await PostAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest(title, companyId, Amount: amount ?? 0m, Currency: "TRY", AmountSource: amountSource));

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<ValidationProblemDetails> ProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, SalesPermissions, Scope.All, admin);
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
