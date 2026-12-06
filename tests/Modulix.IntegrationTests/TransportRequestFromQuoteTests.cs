using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0038 bölüm 31: kabul edilmiş tekliften taşıma talebi. Mutlu yol (önizleme ve talep tekliften doğru alanlarla "Yeni" açılır, fiyat hiçbir yanıta
/// ya da nota girmez, aynı tekliften ikinci talep farklı anahtarla açılır), doğrulama (istek anahtarı, zorunlu alanlar, kabul edilmemiş teklif 404, Teklifler
/// bölümü kapalıyken 403, aynı anahtar 409 ve tek kayıt), tenant izolasyonu (önizleme, aktarım ve quoteId süzgeci) ve yetki (yazma izni olmayan 403,
/// genel uçtan source=quote 422, CRM kapalıyken 404 ve elle talep çalışır).
/// </summary>
public class TransportRequestFromQuoteTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";

    [Fact]
    public async Task Accepted_quote_opens_a_new_request_with_prefilled_fields_and_without_any_price()
    {
        Setup s = await SetUpAsync();
        using HttpClient manager = await LoginAsync(s.Manager);
        QuoteDto quote = await AcceptedQuoteAsync(s.Admin, s.CompanyId, ("Tuz paleti", 3m, 7431.29m), ("Depolama", 1m, 5827.61m));

        HttpResponseMessage previewResponse = await manager.GetAsync($"/api/logistics/requests/from-quote/{quote.Id}/preview");
        string previewJson = await previewResponse.Content.ReadAsStringAsync();
        Assert.True(previewResponse.StatusCode == HttpStatusCode.OK, previewJson);
        TransportRequestFromQuotePreviewDto preview = (await previewResponse.Content.ReadFromJsonAsync<TransportRequestFromQuotePreviewDto>())!;
        Assert.Equal((quote.QuoteNumber, true, s.PartyId), (preview.QuoteNumber, preview.CustomerLinked, preview.CustomerPartyId));
        Assert.Equal(["Tuz paleti", "Depolama"], preview.LineNames);
        Assert.Contains("Tuz paleti", preview.CargoDescription);
        Assert.Empty(preview.ExistingRequests);
        AssertNoPrice(previewJson);

        HttpResponseMessage created = await manager.PostAsJsonAsync($"/api/logistics/requests/from-quote/{quote.Id}", FullRequest(NewKey()));
        string createdJson = await created.Content.ReadAsStringAsync();
        Assert.True(created.StatusCode == HttpStatusCode.Created, createdJson);
        AssertNoPrice(createdJson);
        RecordResponse request = (await created.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal(("new", "quote", s.PartyId.ToString(), "Ankara", "İzmir"),
            (Text(request, "status"), Text(request, "source"), Text(request, "customerPartyId"), Text(request, "pickupCity"), Text(request, "deliveryCity")));
        Assert.StartsWith(quote.Id.ToString("N") + "/", Text(request, "externalRef"));
        Assert.Contains("Tuz paleti", Text(request, "cargoDescription"));
        Assert.Equal($"Teklif {quote.QuoteNumber} V{quote.RevisionNo}", Text(request, "notes"));

        // Aynı tekliften ikinci talep farklı anahtarla açılır; önizleme ikisini de listeler ve quoteId süzgeci yalnızca bunları verir.
        HttpResponseMessage second = await manager.PostAsJsonAsync($"/api/logistics/requests/from-quote/{quote.Id}", FullRequest(NewKey()));
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        preview = (await manager.GetFromJsonAsync<TransportRequestFromQuotePreviewDto>($"/api/logistics/requests/from-quote/{quote.Id}/preview"))!;
        Assert.Equal(2, preview.ExistingRequests.Count);
        RecordPageResponse filtered = (await manager.GetFromJsonAsync<RecordPageResponse>($"{Requests}?quoteId={quote.Id}"))!;
        Assert.Equal(2, filtered.Items.Count);

        // Sevkiyat otomatik oluşmaz.
        Assert.All(filtered.Items, r => Assert.Equal("new", Text(r, "status")));
    }

    [Fact]
    public async Task Invalid_keys_missing_fields_unaccepted_quotes_closed_sections_and_repeated_keys_are_rejected()
    {
        Setup s = await SetUpAsync();
        using HttpClient manager = await LoginAsync(s.Manager);
        QuoteDto accepted = await AcceptedQuoteAsync(s.Admin, s.CompanyId, ("Makine", 1m, 500m));
        string url = $"/api/logistics/requests/from-quote/{accepted.Id}";

        // İstek anahtarı biçimi ve zorunlu alanlar 422.
        ValidationProblemDetails badKey = await ValidationProblemAsync(await manager.PostAsJsonAsync(url, FullRequest("kisa")));
        Assert.True(badKey.Errors.ContainsKey("requestKey"));
        ValidationProblemDetails missing = await ValidationProblemAsync(await manager.PostAsJsonAsync(url, new CreateTransportRequestFromQuoteRequest(RequestKey: NewKey())));
        Assert.True(missing.Errors.ContainsKey("pickupCity") && missing.Errors.ContainsKey("deliveryCity") && missing.Errors.ContainsKey("pickupDate"));

        // Aynı anahtar ikinci kez 409 verir ve tek kayıt kalır.
        string key = NewKey();
        Assert.Equal(HttpStatusCode.Created, (await manager.PostAsJsonAsync(url, FullRequest(key))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await manager.PostAsJsonAsync(url, FullRequest(key))).StatusCode);
        Assert.Single((await manager.GetFromJsonAsync<RecordPageResponse>($"{Requests}?quoteId={accepted.Id}"))!.Items);

        // Kabul edilmemiş (sunulmuş) teklif bulunamaz.
        QuoteDto presented = await PresentedQuoteAsync(s.Admin, s.CompanyId, ("Makine", 1m, 500m));
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/logistics/requests/from-quote/{presented.Id}/preview")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.PostAsJsonAsync($"/api/logistics/requests/from-quote/{presented.Id}", FullRequest(NewKey()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/logistics/requests/from-quote/{Guid.NewGuid()}/preview")).StatusCode);

        // Teklifler bölümü kapalıyken 403 (ADR-0062).
        await CloseQuotesSectionAsync(s.Admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync($"{url}/preview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync(url, FullRequest(NewKey()))).StatusCode);
    }

    [Fact]
    public async Task Another_tenants_quote_cannot_be_previewed_or_used_and_the_quote_filter_stays_inside_the_tenant()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient managerA = await LoginAsync(a.Manager);
        using HttpClient managerB = await LoginAsync(b.Manager);
        QuoteDto quoteA = await AcceptedQuoteAsync(a.Admin, a.CompanyId, ("Gizli kalem", 1m, 6194.37m));
        Assert.Equal(HttpStatusCode.Created, (await managerA.PostAsJsonAsync($"/api/logistics/requests/from-quote/{quoteA.Id}", FullRequest(NewKey()))).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await managerB.GetAsync($"/api/logistics/requests/from-quote/{quoteA.Id}/preview")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await managerB.PostAsJsonAsync($"/api/logistics/requests/from-quote/{quoteA.Id}", FullRequest(NewKey()))).StatusCode);
        Assert.Empty((await managerB.GetFromJsonAsync<RecordPageResponse>($"{Requests}?quoteId={quoteA.Id}"))!.Items);
        Assert.Single((await managerA.GetFromJsonAsync<RecordPageResponse>($"{Requests}?quoteId={quoteA.Id}"))!.Items);
    }

    [Fact]
    public async Task Without_the_write_permission_the_bridge_is_forbidden_the_general_endpoint_cannot_write_the_quote_source_and_crm_off_leaves_manual_requests_working()
    {
        Setup s = await SetUpAsync();
        using HttpClient manager = await LoginAsync(s.Manager);
        using HttpClient reader = await LoginAsync(s.Reader);
        QuoteDto quote = await AcceptedQuoteAsync(s.Admin, s.CompanyId, ("Makine", 1m, 500m));
        string url = $"/api/logistics/requests/from-quote/{quote.Id}";

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"{url}/preview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(url, FullRequest(NewKey()))).StatusCode);
        Assert.Empty((await manager.GetFromJsonAsync<RecordPageResponse>($"{Requests}?quoteId={quote.Id}"))!.Items);

        // source=quote genel uçtan yazılamaz; köprüsüz talep elle açılır.
        JsonObject direct = Manual(s.PartyId);
        direct["source"] = "quote";
        direct["externalRef"] = $"{quote.Id:N}/abcdefgh12345678";
        ValidationProblemDetails blocked = await ValidationProblemAsync(await manager.PostAsJsonAsync(Requests, new RecordWriteRequest(direct)));
        Assert.True(blocked.Errors.ContainsKey("source"));

        // CRM kapanınca köprü teklifi bulamaz (404); Lojistik'in elle talebi çalışmaya devam eder.
        await factory.SetModuleAsync(s.TenantId, "crm", enabled: false);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"{url}/preview")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.PostAsJsonAsync(url, FullRequest(NewKey()))).StatusCode);
        HttpResponseMessage manual = await manager.PostAsJsonAsync(Requests, new RecordWriteRequest(Manual(s.PartyId)));
        Assert.True(manual.StatusCode == HttpStatusCode.Created, await manual.Content.ReadAsStringAsync());
    }

    private static string NewKey() => Guid.NewGuid().ToString("N")[..16];

    private static string Text(RecordResponse record, string field) => record.Values[field]?.GetValue<string>() ?? string.Empty;

    private static void AssertNoPrice(string json)
    {
        foreach (string word in new[] { "price", "total", "gross", "net\"", "discount", "7431.29", "5827.61", "22293.87", "tax" })
        {
            Assert.DoesNotContain(word, json, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static DateOnly Tomorrow => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);

    private static CreateTransportRequestFromQuoteRequest FullRequest(string key) =>
        new(RequestKey: key, PickupCity: "Ankara", DeliveryCity: "İzmir", PickupDate: Tomorrow, DeliveryBy: Tomorrow.AddDays(2), WeightKg: 1200m);

    private static JsonObject Manual(Guid customer) => new()
    {
        ["customerPartyId"] = customer.ToString(),
        ["pickupCity"] = "Bursa",
        ["deliveryCity"] = "Konya",
        ["pickupDate"] = Tomorrow.ToString("yyyy-MM-dd"),
        ["cargoDescription"] = "Makine",
    };

    private static async Task CloseQuotesSectionAsync(HttpClient admin)
    {
        SettingDto setting = (await admin.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == "crm.features.disabled");
        HttpResponseMessage response = await admin.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { ["crm.features.disabled"] = new("crm.quotes", setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<QuoteDto> PresentedQuoteAsync(HttpClient client, Guid companyId, params (string Name, decimal Quantity, decimal Price)[] lines)
    {
        HttpResponseMessage create = await client.PostAsJsonAsync("/api/crm/quotes", new SaveQuoteRequest("Taşıma teklifi", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        QuoteDto quote = (await create.Content.ReadFromJsonAsync<QuoteDto>())!;
        foreach ((string name, decimal quantity, decimal price) in lines)
        {
            HttpResponseMessage added = await client.PostAsJsonAsync("/api/crm/quote-lines",
                new SaveQuoteLineRequest(quote.Id, name, "Free", null, quantity, price, null, "None", 0m, 20m, null, "Standard"));
            Assert.True(added.StatusCode == HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
        }

        return await TransitionAsync(client, quote.Id, "present");
    }

    private static async Task<QuoteDto> AcceptedQuoteAsync(HttpClient client, Guid companyId, params (string Name, decimal Quantity, decimal Price)[] lines) =>
        await TransitionAsync(client, (await PresentedQuoteAsync(client, companyId, lines)).Id, "record-accepted");

    private static async Task<QuoteDto> TransitionAsync(HttpClient client, Guid id, string action)
    {
        QuoteDto current = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{id}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/crm/quotes/{id}/{action}", new QuoteTransitionRequest(current.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }

    private sealed record Setup(Guid TenantId, HttpClient Admin, ModulixUser Manager, ModulixUser Reader, Guid CompanyId, Guid PartyId);

    private async Task<Setup> SetUpAsync()
    {
        Modulix.Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        ModulixUser manager = await factory.CreateUserAsync(tenant);
        ModulixUser reader = await factory.CreateUserAsync(tenant);
        using (IServiceScope scope = factory.OpenScope(tenant.Id))
        {
            IRoleService roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        string quotesRead = Modulix.Modules.Crm.CrmModule.Permissions.QuotesRead;
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite, quotesRead], Scope.All, manager);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, quotesRead], Scope.All, reader);

        // Admin istemcisi testin ömrü boyunca açık kalır (sınıf fixture'ı kapanınca işlem biter).
        HttpClient adminClient = await LoginAsync(admin);
        HttpResponseMessage company = await adminClient.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        Assert.Equal(HttpStatusCode.Created, company.StatusCode);
        CompanyDto dto = (await company.Content.ReadFromJsonAsync<CompanyDto>())!;
        Assert.NotNull(dto.PartyId);
        return new Setup(tenant.Id, adminClient, manager, reader, dto.Id, dto.PartyId!.Value);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
