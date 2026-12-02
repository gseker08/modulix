using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Automation;
using Modulix.Infrastructure.Events;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Approvals;
using Modulix.Shared.Auth;
using Modulix.Shared.Automation;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0061 dilim 2: teklifin kalıcı indirim yüzdesi ve "teklif toplamı değişti" olayıyla "indirim % &gt; X ise onaya gönder" kuralı.
/// Kalem değişikliği teklif kaydının olayına girmez; CRM aboneliği iş olayını yayınlar, kural altyapısı onu tetikleyici olarak kullanır.
/// Dört test türü: mutlu yol, hata (sütun istemciden yazılamaz, onaydan sonraki indirim eski onayı bozar ve yeni talep açar), tenant izolasyonu, yetki.
/// </summary>
[Collection(EventTestCollection.Name)]
public class QuoteDiscountApprovalTests(CrmAutomationFixture fixture) : IClassFixture<CrmAutomationFixture>
{
    private const string Quote = CrmModule.Entities.Quote;

    private static readonly string[] Seller =
    [
        CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.CompaniesWrite,
        CrmModule.Permissions.QuotesRead, CrmModule.Permissions.QuotesWrite, CrmModule.Permissions.QuotesManualPrice, CrmModule.Permissions.QuotesDiscount,
        CoreModule.Permissions.RequestApprovals,
    ];

    private sealed record Team(Tenant Tenant, ModulixUser Admin, ModulixUser Rep, ModulixUser Manager);

    [Fact]
    public async Task A_discount_above_the_threshold_opens_one_request_and_a_small_discount_opens_none()
    {
        Team team = await SetUpAsync();
        using HttpClient admin = await LoginAsync(team.Admin);
        using HttpClient rep = await LoginAsync(team.Rep);
        ApprovalDefinitionDto process = await CreateProcessAsync(admin, team);
        await PublishAsync(admin, DiscountRule(process.Name, threshold: 10m));

        // %5 indirim eşiğin altında: kural çalışır ama koşul tutmaz.
        QuoteDto small = await CreateQuoteAsync(rep, 1_000m, discountPercent: 5m);
        Assert.Equal(5m, await DiscountPercentAsync(rep, small.Id));

        // %20 indirim: tek talep, tutar kayıttan, talep sahibi teklifin sorumlusu.
        QuoteDto large = await CreateQuoteAsync(rep, 1_000m, discountPercent: 20m);
        Assert.Equal(20m, await DiscountPercentAsync(rep, large.Id));
        Assert.Equal(20m, await StoredDiscountPercentAsync(team.Tenant.Id, large.Id));
        await PumpAsync(team.Tenant.Id);

        ApprovalRequestDto request = Assert.Single((await ListRequestsAsync(admin)).Items);
        Assert.Equal((Quote, large.Id), (request.TargetEntityKey, request.TargetRecordId));
        Assert.Equal(team.Rep.Id, request.RequesterId);
        Assert.Equal(("TRY", 800m), (request.Currency, request.Amount));
        Assert.Equal("Pending", request.Status);

        // Aynı teklifte eşik üstünde kalan ikinci değişiklik bekleyen talep varken ikincisini açmaz.
        await UpdateLineDiscountAsync(rep, large.Id, 25m);
        await PumpAsync(team.Tenant.Id);
        Assert.Single((await ListRequestsAsync(admin)).Items, r => r.Status == "Pending");
    }

    [Fact]
    public async Task The_percent_is_server_computed_and_a_bigger_discount_after_approval_invalidates_it_and_opens_a_new_request()
    {
        Team team = await SetUpAsync();
        using HttpClient admin = await LoginAsync(team.Admin);
        using HttpClient rep = await LoginAsync(team.Rep);
        using HttpClient manager = await LoginAsync(team.Manager);
        ApprovalDefinitionDto process = await CreateProcessAsync(admin, team);
        await PublishAsync(admin, DiscountRule(process.Name, threshold: 10m));
        QuoteDto quote = await CreateQuoteAsync(rep, 2_000m, discountPercent: 15m);

        // İstemci indirim yüzdesini yazamaz: alan sunucu hesabıdır.
        QuoteDto current = await GetAsync<QuoteDto>(rep, $"/api/crm/quotes/{quote.Id}");
        HttpResponseMessage write = await rep.PutAsJsonAsync($"/api/records/{Quote}/{quote.Id}",
            new RecordWriteRequest(new JsonObject { ["discountPercent"] = 0 }, current.Version));
        Assert.True(write.IsSuccessStatusCode, await write.Content.ReadAsStringAsync()); // sistem alanı yok sayılır
        Assert.Equal(15m, await DiscountPercentAsync(rep, quote.Id));

        await PumpAsync(team.Tenant.Id);
        ApprovalRequestDto first = Assert.Single((await ListRequestsAsync(admin)).Items);
        await ReadAsync<ApprovalRequestDto>(await manager.PostAsJsonAsync(
            $"/api/approvals/requests/{first.Id}/approve", new DecideApprovalRequest(null, first.Version)), HttpStatusCode.OK);

        // Onaydan sonra indirim büyür: verilen onay geçersizleşir, kural yeni talebi açar.
        await UpdateLineDiscountAsync(rep, quote.Id, 30m);
        Assert.Equal(30m, await DiscountPercentAsync(rep, quote.Id));
        await PumpAsync(team.Tenant.Id);

        IReadOnlyList<ApprovalRequestDto> all = (await ListRequestsAsync(admin)).Items;
        Assert.Equal("Invalidated", Assert.Single(all, r => r.Id == first.Id).Status);
        ApprovalRequestDto second = Assert.Single(all, r => r.Status == "Pending");
        Assert.Equal(1_400m, second.Amount);
    }

    [Fact]
    public async Task One_tenants_discount_rule_never_opens_requests_for_another_tenants_quotes()
    {
        Team first = await SetUpAsync();
        Team second = await SetUpAsync();
        using HttpClient firstAdmin = await LoginAsync(first.Admin);
        using HttpClient secondAdmin = await LoginAsync(second.Admin);
        using HttpClient secondRep = await LoginAsync(second.Rep);
        await PublishAsync(firstAdmin, DiscountRule((await CreateProcessAsync(firstAdmin, first)).Name, threshold: 10m));

        QuoteDto foreign = await CreateQuoteAsync(secondRep, 1_000m, discountPercent: 50m);
        await PumpAsync(second.Tenant.Id);
        await PumpAsync(first.Tenant.Id);

        Assert.Empty((await ListRequestsAsync(firstAdmin)).Items);
        Assert.Empty((await ListRequestsAsync(secondAdmin)).Items);
        Assert.NotEqual(HttpStatusCode.OK, (await firstAdmin.GetAsync($"/api/records/{Quote}/{foreign.Id}")).StatusCode);
    }

    [Fact]
    public async Task A_user_without_the_quote_read_permission_cannot_publish_a_discount_rule()
    {
        Team team = await SetUpAsync();
        using HttpClient admin = await LoginAsync(team.Admin);
        ApprovalDefinitionDto process = await CreateProcessAsync(admin, team);
        ModulixUser builder = await fixture.Factory.CreateUserAsync(team.Tenant);
        await fixture.Factory.CreateRoleAsync(team.Tenant.Id,
            [CoreModule.Permissions.ReadAutomation, CoreModule.Permissions.ManageAutomation, CoreModule.Permissions.PublishAutomation, CoreModule.Permissions.RequestApprovals, CrmModule.Permissions.OpportunitiesRead], builder);
        using HttpClient client = await LoginAsync(builder);

        HttpResponseMessage refused = await TryPublishAsync(client, DiscountRule(process.Name, threshold: 10m));
        Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
        Assert.NotEqual(HttpStatusCode.Created, refused.StatusCode);
    }

    // --- yardımcılar ---

    private static AutomationDefinition DiscountRule(string process, decimal threshold) =>
        new(
            new DomainEventTrigger(CrmModule.Events.QuoteTotalsChanged),
            new ConditionLeaf($"{Quote}.discountPercent", AutomationOperator.Gt, [threshold.ToString(System.Globalization.CultureInfo.InvariantCulture)]),
            [new AutomationActionStep("onay", "core.approval.request", new JsonObject { ["process"] = process })]);

    private async Task<Team> SetUpAsync()
    {
        Tenant tenant = await fixture.Factory.CreateTenantAsync();
        await fixture.Factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await fixture.Factory.CreateUserAsync(tenant);
        ModulixUser rep = await fixture.Factory.CreateUserAsync(tenant);
        ModulixUser manager = await fixture.Factory.CreateUserAsync(tenant);
        await fixture.Factory.MakeAdministratorAsync(tenant.Id, admin);
        await fixture.Factory.CreateRoleAsync(tenant.Id, Seller, RecordScope.All, rep);
        await fixture.Factory.CreateRoleAsync(tenant.Id, [CoreModule.Permissions.DecideApprovals], manager);
        return new Team(tenant, admin, rep, manager);
    }

    private static async Task<ApprovalDefinitionDto> CreateProcessAsync(HttpClient admin, Team team) =>
        await ReadAsync<ApprovalDefinitionDto>(await admin.PostAsJsonAsync("/api/approvals/definitions", new SaveApprovalDefinitionRequest(
            $"İndirim {Guid.NewGuid():N}"[..24], null, "TRY", [new ApprovalStepDefinitionDto("Satış müdürü", 1, team.Manager.Id, null, null, null)], null, Quote)),
            HttpStatusCode.Created);

    private static async Task<QuoteDto> CreateQuoteAsync(HttpClient client, decimal unitPrice, decimal discountPercent)
    {
        CompanyDto company = await ReadAsync<CompanyDto>(await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Müşteri {Guid.NewGuid():N}"[..20])), HttpStatusCode.Created);
        QuoteDto quote = await ReadAsync<QuoteDto>(await client.PostAsJsonAsync("/api/crm/quotes", new SaveQuoteRequest(
            "Depo hizmeti", company.Id, Currency: "TRY", ValidUntil: DateTimeOffset.UtcNow.AddDays(30))), HttpStatusCode.Created);
        await ReadAsync<QuoteLineDto>(await client.PostAsJsonAsync("/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Kalem", "Free", null, 1m, unitPrice, DiscountKind: "Percent", DiscountValue: discountPercent)), HttpStatusCode.Created);
        return await GetAsync<QuoteDto>(client, $"/api/crm/quotes/{quote.Id}");
    }

    private static async Task UpdateLineDiscountAsync(HttpClient client, Guid quoteId, decimal discountPercent)
    {
        RecordPageResponse lines = await GetAsync<RecordPageResponse>(client, $"/api/records/{CrmModule.Entities.QuoteLine}?quoteId={quoteId}");
        RecordResponse line = Assert.Single(lines.Items);
        HttpResponseMessage response = await client.PutAsJsonAsync($"/api/records/{CrmModule.Entities.QuoteLine}/{line.Id}", new RecordWriteRequest(
            new JsonObject { ["discountKind"] = "Percent", ["discountValue"] = discountPercent }, line.Version));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<decimal> DiscountPercentAsync(HttpClient client, Guid quoteId)
    {
        RecordResponse record = await GetAsync<RecordResponse>(client, $"/api/records/{Quote}/{quoteId}");
        return record.Values["discountPercent"]!.GetValue<decimal>();
    }

    /// <summary>Veritabanının hesapladığı sütun bellekteki hesapla aynı değeri taşır.</summary>
    private async Task<decimal> StoredDiscountPercentAsync(Guid tenantId, Guid quoteId)
    {
        using IServiceScope scope = fixture.Factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Set<Modulix.Modules.Crm.Domain.Quote>().AsNoTracking().Where(q => q.Id == quoteId).Select(q => q.DiscountPercent).SingleAsync();
    }

    /// <summary>Olayları dağıtır (kalem olayı → iş olayı → kural çalışması) ve kural turunu çalıştırır.</summary>
    private async Task PumpAsync(Guid tenantId)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            for (int round = 0; round < 20; round++)
            {
                using IServiceScope scope = fixture.Factory.OpenScope(tenantId);
                var result = await scope.ServiceProvider.GetRequiredService<EventDispatcher>().RunOnceAsync(CancellationToken.None);
                if (result.Dispatched == 0 && result.Delivered == 0)
                {
                    break;
                }
            }

            await fixture.Factory.Services.GetRequiredService<AutomationRunner>().RunTenantAsync(tenantId, CancellationToken.None);
        }
    }

    private static async Task<HttpResponseMessage> TryPublishAsync(HttpClient client, AutomationDefinition definition)
    {
        HttpResponseMessage create = await client.PostAsJsonAsync("/api/automation/rules", new CreateAutomationRuleRequest(
            CrmModule.ModuleKey, Quote, $"Kural {Guid.NewGuid():N}"[..20], null, 100, false, null, null,
            JsonSerializer.SerializeToElement(definition, AutomationJson.Options)));
        if (create.StatusCode != HttpStatusCode.Created)
        {
            return create;
        }

        AutomationRuleDetailDto created = (await create.Content.ReadFromJsonAsync<AutomationRuleDetailDto>())!;
        return await client.PostAsJsonAsync($"/api/automation/rules/{created.Rule.Id}/publish", new PublishAutomationRuleRequest(true, null));
    }

    private static async Task PublishAsync(HttpClient client, AutomationDefinition definition)
    {
        HttpResponseMessage response = await TryPublishAsync(client, definition);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<ApprovalRequestPageDto> ListRequestsAsync(HttpClient client) =>
        await GetAsync<ApprovalRequestPageDto>(client, "/api/approvals/requests?view=All&pageSize=50");

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = fixture.CreateBrowserClient();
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
