using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Events;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Shared.Approvals;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0061 dilim 1: teklif genel onay sürecine bağlanır. Firma "Müşteriye sunma" işlemini kayda bağlı bir sürece bağlarsa onaylanmamış teklif sunulamaz;
/// onaydan sonra genel toplam değişirse onay geçersizleşir. Dört test türü: mutlu yol, hata (geçersizleşme), tenant izolasyonu, yetki.
/// </summary>
[Collection(EventTestCollection.Name)]
public class QuoteApprovalGateTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Quote = CrmModule.Entities.Quote;
    private const string Present = CrmModule.ApprovalCommands.Present;

    private static readonly string[] Seller =
    [
        CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.CompaniesWrite,
        CrmModule.Permissions.QuotesRead, CrmModule.Permissions.QuotesWrite, CrmModule.Permissions.QuotesPresent, CrmModule.Permissions.QuotesManualPrice,
    ];

    private sealed record Team(Tenant Tenant, ModulixUser Admin, ModulixUser Rep, ModulixUser Manager);

    [Fact]
    public async Task A_gated_quote_cannot_be_presented_until_its_approval_is_granted()
    {
        Team team = await SetUpAsync();
        using HttpClient rep = await LoginAsync(team.Rep);
        using HttpClient manager = await LoginAsync(team.Manager);
        ApprovalDefinitionDto process = await CreateProcessAsync(team, [Present]);
        Assert.Equal([Present], process.GatedCommands);
        QuoteDto quote = await CreateQuoteAsync(rep, 1_000m);

        RecordApprovalViewDto view = await GetAsync<RecordApprovalViewDto>(rep, $"/api/approvals/records/{Quote}/{quote.Id}");
        Assert.Equal(["Müşteriye sunma"], view.RequiredFor);
        Assert.Contains("onay gerekiyor", await RefusedPresentAsync(rep, quote.Id));

        ApprovalRequestDto opened = await ReadAsync<ApprovalRequestDto>(await rep.PostAsJsonAsync("/api/approvals/requests",
            new OpenApprovalRequest(process.Id, null, null, null, null, quote.Id)), HttpStatusCode.Created);
        Assert.Equal("TRY", opened.Currency);
        Assert.True(opened.Amount > 0);
        Assert.Contains("onay bekleniyor", await RefusedPresentAsync(rep, quote.Id));

        await ReadAsync<ApprovalRequestDto>(await manager.PostAsJsonAsync(
            $"/api/approvals/requests/{opened.Id}/approve", new DecideApprovalRequest(null, opened.Version)), HttpStatusCode.OK);

        QuoteDto current = await GetAsync<QuoteDto>(rep, $"/api/crm/quotes/{quote.Id}");
        HttpResponseMessage presented = await rep.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/present", new QuoteTransitionRequest(current.Version));
        Assert.True(presented.StatusCode == HttpStatusCode.OK, await presented.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Changing_the_quote_total_after_approval_invalidates_it_and_closes_the_gate_again()
    {
        Team team = await SetUpAsync();
        using HttpClient rep = await LoginAsync(team.Rep);
        using HttpClient manager = await LoginAsync(team.Manager);
        ApprovalDefinitionDto process = await CreateProcessAsync(team, [Present]);
        QuoteDto quote = await CreateQuoteAsync(rep, 1_000m);
        ApprovalRequestDto opened = await ReadAsync<ApprovalRequestDto>(await rep.PostAsJsonAsync("/api/approvals/requests",
            new OpenApprovalRequest(process.Id, null, null, null, null, quote.Id)), HttpStatusCode.Created);
        await ReadAsync<ApprovalRequestDto>(await manager.PostAsJsonAsync(
            $"/api/approvals/requests/{opened.Id}/approve", new DecideApprovalRequest(null, opened.Version)), HttpStatusCode.OK);

        // Onaylanan genel toplam değişir (yeni kalem): verilen onay geçersizleşir.
        await ReadAsync<QuoteLineDto>(await rep.PostAsJsonAsync("/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Ek hizmet", "Free", null, 1m, 5_000m)), HttpStatusCode.Created);
        Assert.Equal("Invalidated", (await WaitForStatusAsync(rep, team.Tenant.Id, opened.Id, "Invalidated")).Status);

        Assert.Contains("geçersizleşti", await RefusedPresentAsync(rep, quote.Id));
    }

    [Fact]
    public async Task The_gate_closes_at_once_when_the_total_changes_and_a_rename_never_invalidates_the_approval()
    {
        Team team = await SetUpAsync();
        using HttpClient rep = await LoginAsync(team.Rep);
        using HttpClient manager = await LoginAsync(team.Manager);
        ApprovalDefinitionDto process = await CreateProcessAsync(team, [Present]);
        QuoteDto quote = await CreateQuoteAsync(rep, 1_000m);
        ApprovalRequestDto opened = await ReadAsync<ApprovalRequestDto>(await rep.PostAsJsonAsync("/api/approvals/requests",
            new OpenApprovalRequest(process.Id, null, null, null, null, quote.Id)), HttpStatusCode.Created);
        await ReadAsync<ApprovalRequestDto>(await manager.PostAsJsonAsync(
            $"/api/approvals/requests/{opened.Id}/approve", new DecideApprovalRequest(null, opened.Version)), HttpStatusCode.OK);

        // Yalnızca kalem adı değişir: toplam aynı, onay bozulmaz.
        RecordPageResponse lines = await GetAsync<RecordPageResponse>(rep, $"/api/records/{CrmModule.Entities.QuoteLine}?quoteId={quote.Id}");
        RecordResponse line = Assert.Single(lines.Items);
        HttpResponseMessage renamed = await rep.PutAsJsonAsync($"/api/records/{CrmModule.Entities.QuoteLine}/{line.Id}",
            new RecordWriteRequest(new System.Text.Json.Nodes.JsonObject { ["name"] = "Yeni ad" }, line.Version));
        Assert.True(renamed.IsSuccessStatusCode, await renamed.Content.ReadAsStringAsync());
        Assert.Equal("Approved", (await WaitForStatusAsync(rep, team.Tenant.Id, opened.Id, "Invalidated")).Status);

        // Kalem eklenir ve olaylar işlenmeden sunulmak istenir: kapı tutar farkını görüp hemen kapanır.
        await ReadAsync<QuoteLineDto>(await rep.PostAsJsonAsync("/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Ek hizmet", "Free", null, 1m, 5_000m)), HttpStatusCode.Created);
        Assert.Contains("geçersizleşti", await RefusedPresentAsync(rep, quote.Id));
    }

    [Fact]
    public async Task One_tenants_gate_never_blocks_another_tenants_quotes()
    {
        Team first = await SetUpAsync();
        Team second = await SetUpAsync();
        await CreateProcessAsync(first, [Present]);

        using HttpClient firstRep = await LoginAsync(first.Rep);
        using HttpClient secondRep = await LoginAsync(second.Rep);
        Assert.Contains("onay gerekiyor", await RefusedPresentAsync(firstRep, (await CreateQuoteAsync(firstRep, 500m)).Id));

        QuoteDto other = await CreateQuoteAsync(secondRep, 500m);
        HttpResponseMessage presented = await secondRep.PostAsJsonAsync($"/api/crm/quotes/{other.Id}/present", new QuoteTransitionRequest(other.Version));
        Assert.True(presented.StatusCode == HttpStatusCode.OK, await presented.Content.ReadAsStringAsync());

        // Diğer firmanın teklifi için talep açılamaz: kayıt görünmez.
        HttpResponseMessage foreign = await secondRep.GetAsync($"/api/approvals/records/{Quote}/{(await CreateQuoteAsync(firstRep, 500m)).Id}");
        Assert.NotEqual(HttpStatusCode.OK, foreign.StatusCode);
    }

    [Fact]
    public async Task A_seller_without_the_request_permission_cannot_open_a_request_and_the_gate_stays_closed()
    {
        Team team = await SetUpAsync();
        ApprovalDefinitionDto process = await CreateProcessAsync(team, [Present]);
        ModulixUser plain = await factory.CreateUserAsync(team.Tenant);
        await factory.CreateRoleAsync(team.Tenant.Id, Seller, RecordScope.All, plain);
        using HttpClient seller = await LoginAsync(plain);
        QuoteDto quote = await CreateQuoteAsync(seller, 750m);

        HttpResponseMessage denied = await seller.PostAsJsonAsync("/api/approvals/requests", new OpenApprovalRequest(process.Id, null, null, null, null, quote.Id));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Contains("onay gerekiyor", await RefusedPresentAsync(seller, quote.Id));
    }

    // --- yardımcılar ---

    private static ApprovalStepDefinitionDto Step(Team team) => new("Satış müdürü", 1, team.Manager.Id, null, null, null);

    private async Task<Team> SetUpAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        ModulixUser rep = await factory.CreateUserAsync(tenant);
        ModulixUser manager = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(tenant.Id, [.. Seller, CoreModule.Permissions.RequestApprovals], RecordScope.All, rep);
        await factory.CreateRoleAsync(tenant.Id, [CoreModule.Permissions.DecideApprovals], manager);
        return new Team(tenant, admin, rep, manager);
    }

    private async Task<ApprovalDefinitionDto> CreateProcessAsync(Team team, IReadOnlyList<string> gated)
    {
        using HttpClient admin = await LoginAsync(team.Admin);
        return await ReadAsync<ApprovalDefinitionDto>(await admin.PostAsJsonAsync("/api/approvals/definitions", new SaveApprovalDefinitionRequest(
            $"Teklif onayı {Guid.NewGuid():N}"[..24], null, "TRY", [Step(team)], null, Quote, gated)), HttpStatusCode.Created);
    }

    private static async Task<QuoteDto> CreateQuoteAsync(HttpClient client, decimal unitPrice)
    {
        CompanyDto company = await ReadAsync<CompanyDto>(await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Müşteri {Guid.NewGuid():N}"[..20])), HttpStatusCode.Created);
        QuoteDto quote = await ReadAsync<QuoteDto>(await client.PostAsJsonAsync("/api/crm/quotes", new SaveQuoteRequest(
            "Depo hizmeti", company.Id, Currency: "TRY", ValidUntil: DateTimeOffset.UtcNow.AddDays(30))), HttpStatusCode.Created);
        await ReadAsync<QuoteLineDto>(await client.PostAsJsonAsync("/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Kalem", "Free", null, 1m, unitPrice)), HttpStatusCode.Created);
        return await GetAsync<QuoteDto>(client, $"/api/crm/quotes/{quote.Id}");
    }

    /// <summary>Sunum kapıya takılır: 422 ve kullanıcıya gösterilen neden.</summary>
    private static async Task<string> RefusedPresentAsync(HttpClient client, Guid quoteId)
    {
        QuoteDto current = await GetAsync<QuoteDto>(client, $"/api/crm/quotes/{quoteId}");
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/crm/quotes/{quoteId}/present", new QuoteTransitionRequest(current.Version));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {body}");
        return body;
    }

    // Paylaşımlı yerel veritabanında başka testlerin teslim kuyruğu birikebilir; dağıtıcı turları durum değişene kadar sürer.
    private async Task<ApprovalRequestDto> WaitForStatusAsync(HttpClient client, Guid tenantId, Guid requestId, string status)
    {
        ApprovalRequestDto current = await GetAsync<ApprovalRequestDto>(client, $"/api/approvals/requests/{requestId}");
        for (int i = 0; i < 10 && current.Status != status; i++)
        {
            for (int round = 0; round < 20; round++)
            {
                using IServiceScope scope = factory.OpenScope(tenantId);
                var result = await scope.ServiceProvider.GetRequiredService<EventDispatcher>().RunOnceAsync(CancellationToken.None);
                if (result.Dispatched == 0 && result.Delivered == 0)
                {
                    break;
                }
            }

            current = await GetAsync<ApprovalRequestDto>(client, $"/api/approvals/requests/{requestId}");
        }

        return current;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string url) => await ReadAsync<T>(await client.GetAsync(url), HttpStatusCode.OK);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
