using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Settings;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Rakip kaydı (Dynamics "Competitor"): CRUD ve özet sayıları, doğrulama (422), ad benzersizliği (harf/boşluk farkı sayılmaz), pasif rakip, bağlı rakip
/// silinemez (409), aynı fırsata tekrar ekleme, eski API ad eşleştirme, tenant izolasyonu, yetki ve tutar alanı güvenliği.
/// </summary>
public class CompetitorTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Competitors = "/api/crm/competitors";
    private const string Rows = "/api/crm/opportunity-competitors";

    private static readonly string[] SalesPermissions =
    [
        CompaniesRead, CompaniesWrite, OpportunitiesRead, OpportunitiesWrite, OpportunityAmountsRead, OpportunitiesClose,
        CompetitorsRead, CompetitorsWrite, CompetitorsDelete,
    ];

    [Fact]
    public async Task Competitors_are_created_listed_updated_and_deleted_and_the_summary_counts_opportunities()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);

        var acme = await PostAsync<CompetitorDto>(client, Competitors, new SaveCompetitorRequest("Acme A.Ş.", "https://acme.example.com", "İstanbul", "Türkiye", Strengths: "Fiyat"));
        Assert.True(acme.IsActive);
        Assert.Equal("Acme A.Ş.", acme.Name);
        Assert.Equal("İstanbul", acme.City);

        var empty = (await client.GetFromJsonAsync<CompetitorSummaryDto>($"{Competitors}/{acme.Id}/summary"))!;
        Assert.Equal((0, 0, 0, 0), (empty.Encountered, empty.Won, empty.Lost, empty.Open));

        // Üç fırsat: biri açık, biri kazanıldı, biri bu rakibe kaybedildi.
        var company = await CompanyAsync(client);
        var open = await OpportunityAsync(client, company.Id, "Açık", 100m);
        var won = await OpportunityAsync(client, company.Id, "Kazanıldı", 200m);
        var lost = await OpportunityAsync(client, company.Id, "Kaybedildi", 300m);
        var rowOpen = await PostAsync<OpportunityCompetitorDto>(client, Rows, new SaveOpportunityCompetitorRequest(open.Id, CompetitorId: acme.Id));
        await PostAsync<OpportunityCompetitorDto>(client, Rows, new SaveOpportunityCompetitorRequest(won.Id, CompetitorId: acme.Id));
        var rowLost = await PostAsync<OpportunityCompetitorDto>(client, Rows, new SaveOpportunityCompetitorRequest(lost.Id, CompetitorId: acme.Id));
        Assert.Equal(acme.Id, rowOpen.CompetitorId);
        Assert.Equal("Acme A.Ş.", rowOpen.Name);

        await ActionAsync(client, won, "win", new WinOpportunityRequestDto(won.Version));
        await ActionAsync(client, lost, "lose", new LoseOpportunityRequestDto(lost.Version, "Competitor", Note: "Fiyat", WinningCompetitorId: rowLost.Id));

        var summary = (await client.GetFromJsonAsync<CompetitorSummaryDto>($"{Competitors}/{acme.Id}/summary"))!;
        Assert.Equal((3, 1, 1, 1), (summary.Encountered, summary.Won, summary.Lost, summary.Open));
        Assert.Equal(3, summary.Opportunities!.Count);
        Assert.Contains(summary.Opportunities, o => o.Id == lost.Id && o.LostToCompetitor && o.Amount == 300m);
        Assert.Contains(summary.Opportunities, o => o.Id == open.Id && !o.LostToCompetitor);

        // Güncelleme ve pasifleştirme; listede süzgeç.
        var updated = await client.PutAsJsonAsync($"{Competitors}/{acme.Id}", new SaveCompetitorRequest("Acme Yazılım", City: "Ankara", IsActive: false, Version: acme.Version));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var after = (await updated.Content.ReadFromJsonAsync<CompetitorDto>())!;
        Assert.Equal(("Acme Yazılım", "Ankara", false), (after.Name, after.City, after.IsActive));
        var activeOnly = await client.GetFromJsonAsync<CrmPage<CompetitorDto>>($"{Competitors}?active=true");
        Assert.DoesNotContain(activeOnly!.Items, c => c.Id == acme.Id);

        // Bağlı olmayan rakip silinir.
        var spare = await PostAsync<CompetitorDto>(client, Competitors, new SaveCompetitorRequest("Silinecek"));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Competitors}/{spare.Id}?version={spare.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Competitors}/{spare.Id}")).StatusCode);
    }

    [Fact]
    public async Task Invalid_competitors_are_rejected_and_names_are_unique_ignoring_case_and_spacing()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var first = await PostAsync<CompetitorDto>(client, Competitors, new SaveCompetitorRequest("Rakip Bir"));

        Assert.Contains("name", (await ProblemAsync(await client.PostAsJsonAsync(Competitors, new SaveCompetitorRequest("")))).Errors.Keys);
        Assert.Contains("name", (await ProblemAsync(await client.PostAsJsonAsync(Competitors, new SaveCompetitorRequest("   ")))).Errors.Keys);
        Assert.Contains("name", (await ProblemAsync(await client.PostAsJsonAsync(Competitors, new SaveCompetitorRequest(new string('x', 201))))).Errors.Keys);
        Assert.Contains("website", (await ProblemAsync(await client.PostAsJsonAsync(Competitors, new SaveCompetitorRequest("Geçersiz Site", Website: "bu bir adres degil")))).Errors.Keys);

        // Aynı ad farklı harf/boşlukla ikinci kez açılamaz; kendi kaydını aynı adla güncellemek serbesttir.
        Assert.Contains("name", (await ProblemAsync(await client.PostAsJsonAsync(Competitors, new SaveCompetitorRequest("RAKIP  bir")))).Errors.Keys);
        Assert.Contains("name", (await ProblemAsync(await client.PostAsJsonAsync(Competitors, new SaveCompetitorRequest("  rakip bir ")))).Errors.Keys);
        var other = await PostAsync<CompetitorDto>(client, Competitors, new SaveCompetitorRequest("Rakip İki"));
        Assert.Contains("name", (await ProblemAsync(await client.PutAsJsonAsync($"{Competitors}/{other.Id}", new SaveCompetitorRequest("rakip BİR".Replace("İ", "I"), Version: other.Version)))).Errors.Keys);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Competitors}/{first.Id}", new SaveCompetitorRequest("RAKIP BIR", Version: first.Version))).StatusCode);
    }

    [Fact]
    public async Task Linked_competitors_cannot_be_deleted_inactive_ones_cannot_be_added_and_duplicates_are_rejected()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var competitor = await PostAsync<CompetitorDto>(client, Competitors, new SaveCompetitorRequest("Bağlı Rakip"));
        var company = await CompanyAsync(client);
        var opp = await OpportunityAsync(client, company.Id, "Fırsat", 10m);
        var row = await PostAsync<OpportunityCompetitorDto>(client, Rows, new SaveOpportunityCompetitorRequest(opp.Id, CompetitorId: competitor.Id, Strengths: "Hızlı"));
        Assert.Equal("Hızlı", row.Strengths);

        // Aynı fırsata aynı rakip ikinci kez eklenemez (ad vererek de olmaz: ad etkin rakiple eşleşse bile bağ zaten var, bağsız kalır).
        Assert.Contains("competitorId", (await ProblemAsync(await client.PostAsJsonAsync(Rows, new SaveOpportunityCompetitorRequest(opp.Id, CompetitorId: competitor.Id)))).Errors.Keys);

        // Bağlı rakip silinemez (409), pasifleştirilebilir; pasif rakip yeni fırsata eklenemez, mevcut bağ durur.
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Competitors}/{competitor.Id}?version={competitor.Version}")).StatusCode);
        var current = (await client.GetFromJsonAsync<CompetitorDto>($"{Competitors}/{competitor.Id}"))!;
        var off = await client.PutAsJsonAsync($"{Competitors}/{competitor.Id}", new SaveCompetitorRequest("Bağlı Rakip", IsActive: false, Version: current.Version));
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        var second = await OpportunityAsync(client, company.Id, "İkinci", 20m);
        Assert.Contains("competitorId", (await ProblemAsync(await client.PostAsJsonAsync(Rows, new SaveOpportunityCompetitorRequest(second.Id, CompetitorId: competitor.Id)))).Errors.Keys);
        Assert.Equal(competitor.Id, (await client.GetFromJsonAsync<OpportunityCompetitorDto>($"{Rows}/{row.Id}"))!.CompetitorId);
    }

    [Fact]
    public async Task The_old_api_with_only_a_name_links_to_an_active_competitor_with_the_same_normalized_name()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var competitor = await PostAsync<CompetitorDto>(client, Competitors, new SaveCompetitorRequest("Eski Api Rakibi"));
        var company = await CompanyAsync(client);
        var opp = await OpportunityAsync(client, company.Id, "Eski", 10m);

        var linked = await PostAsync<OpportunityCompetitorDto>(client, Rows, new SaveOpportunityCompetitorRequest(opp.Id, "  eski   API rakibi "));
        Assert.Equal(competitor.Id, linked.CompetitorId);

        // Eşleşme yoksa bağsız kalır ve otomatik rakip açılmaz; ad da yoksa doğrulama hatası.
        var unlinked = await PostAsync<OpportunityCompetitorDto>(client, Rows, new SaveOpportunityCompetitorRequest(opp.Id, "Tanımsız Rakip"));
        Assert.Null(unlinked.CompetitorId);
        var all = await client.GetFromJsonAsync<CrmPage<CompetitorDto>>($"{Competitors}?pageSize=200");
        Assert.DoesNotContain(all!.Items, c => c.Name == "Tanımsız Rakip");
        Assert.Contains("name", (await ProblemAsync(await client.PostAsJsonAsync(Rows, new SaveOpportunityCompetitorRequest(opp.Id)))).Errors.Keys);
    }

    [Fact]
    public async Task Another_tenant_cannot_see_or_change_competitors_and_names_are_unique_per_tenant()
    {
        var (tenantA, adminA) = await SetUpAsync();
        var (tenantB, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var competitorA = await PostAsync<CompetitorDto>(clientA, Competitors, new SaveCompetitorRequest("Yalnızca A Rakibi"));

        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Competitors}/{competitorA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Competitors}/{competitorA.Id}/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"{Competitors}/{competitorA.Id}", new SaveCompetitorRequest("Ele geçirildi", Version: competitorA.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"{Competitors}/{competitorA.Id}?version={competitorA.Version}")).StatusCode);
        Assert.DoesNotContain((await clientB.GetFromJsonAsync<CrmPage<CompetitorDto>>(Competitors))!.Items, c => c.Id == competitorA.Id);

        // B, A'nın rakibini kendi fırsatına bağlayamaz (varlığı belli edilmez).
        var company = await CompanyAsync(clientB);
        var opp = await OpportunityAsync(clientB, company.Id, "B fırsatı", 5m);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await clientB.PostAsJsonAsync(Rows, new SaveOpportunityCompetitorRequest(opp.Id, CompetitorId: competitorA.Id))).StatusCode);

        // Aynı ad başka tenant'ta serbesttir; veritabanı katmanında oturum tenant'ı yalnızca kendi satırını görür.
        await PostAsync<CompetitorDto>(clientB, Competitors, new SaveCompetitorRequest("Yalnızca A Rakibi"));
        const string count = "SELECT COUNT(*) FROM [crm].[Competitors] WHERE [Name] = N'Yalnızca A Rakibi'";
        Assert.Equal(1, await factory.ScalarAsync<int>(tenantA.Id, count));
        Assert.Equal(1, await factory.ScalarAsync<int>(tenantB.Id, count));
        Assert.Equal(0, await factory.ScalarAsync<int>(null, count));
    }

    [Fact]
    public async Task Competitor_endpoints_need_their_permissions_and_amounts_are_hidden_without_the_amount_permission()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var competitor = await PostAsync<CompetitorDto>(adminClient, Competitors, new SaveCompetitorRequest("Yetki Rakibi"));
        var company = await CompanyAsync(adminClient);
        var opp = await OpportunityAsync(adminClient, company.Id, "Tutarlı", 777m);
        await PostAsync<OpportunityCompetitorDto>(adminClient, Rows, new SaveOpportunityCompetitorRequest(opp.Id, CompetitorId: competitor.Id));

        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompetitorsRead], Scope.All, reader);
        var writer = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompetitorsRead, CompetitorsWrite], Scope.All, writer);
        var noAmounts = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompetitorsRead, OpportunitiesRead], Scope.All, noAmounts);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead], Scope.All, outsider);
        using var readerClient = await LoginAsync(reader);
        using var writerClient = await LoginAsync(writer);
        using var noAmountsClient = await LoginAsync(noAmounts);
        using var outsiderClient = await LoginAsync(outsider);

        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync(Competitors)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"{Competitors}/{competitor.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync(Competitors, new SaveCompetitorRequest("Yasak"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PutAsJsonAsync($"{Competitors}/{competitor.Id}", new SaveCompetitorRequest("Yasak", Version: competitor.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.DeleteAsync($"{Competitors}/{competitor.Id}?version={competitor.Version}")).StatusCode);

        // Yazma izni silme izni değildir.
        var spare = await PostAsync<CompetitorDto>(writerClient, Competitors, new SaveCompetitorRequest("Yazarın rakibi"));
        Assert.Equal(HttpStatusCode.Forbidden, (await writerClient.DeleteAsync($"{Competitors}/{spare.Id}?version={spare.Version}")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync(Competitors)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"{Competitors}/{competitor.Id}/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.PostAsJsonAsync(Competitors, new SaveCompetitorRequest("Yasak"))).StatusCode);

        // Fırsat izni yoksa özet sayıları null (sıfır değil); tutar izni yoksa tutar ve para birimi hiç dönmez.
        var blind = (await readerClient.GetFromJsonAsync<CompetitorSummaryDto>($"{Competitors}/{competitor.Id}/summary"))!;
        Assert.Null(blind.Encountered);
        Assert.Null(blind.Opportunities);
        var masked = (await noAmountsClient.GetFromJsonAsync<CompetitorSummaryDto>($"{Competitors}/{competitor.Id}/summary"))!;
        Assert.Equal(1, masked.Encountered);
        var item = Assert.Single(masked.Opportunities!);
        Assert.Null(item.Amount);
        Assert.Null(item.Currency);
        var visible = (await adminClient.GetFromJsonAsync<CompetitorSummaryDto>($"{Competitors}/{competitor.Id}/summary"))!;
        Assert.Equal(777m, Assert.Single(visible.Opportunities!).Amount);
    }

    [Fact]
    public async Task Summary_counts_only_the_opportunities_inside_the_users_own_scope()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var competitor = await PostAsync<CompetitorDto>(adminClient, Competitors, new SaveCompetitorRequest("Kapsam Rakibi"));
        var adminOpp = await OpportunityAsync(adminClient, (await CompanyAsync(adminClient)).Id, "Yöneticinin", 100m);
        await PostAsync<OpportunityCompetitorDto>(adminClient, Rows, new SaveOpportunityCompetitorRequest(adminOpp.Id, CompetitorId: competitor.Id));

        var rep = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, SalesPermissions, Scope.Own, rep);
        using var repClient = await LoginAsync(rep);
        var repOpp = await OpportunityAsync(repClient, (await CompanyAsync(repClient)).Id, "Temsilcinin", 50m);
        await PostAsync<OpportunityCompetitorDto>(repClient, Rows, new SaveOpportunityCompetitorRequest(repOpp.Id, CompetitorId: competitor.Id));

        var own = (await repClient.GetFromJsonAsync<CompetitorSummaryDto>($"{Competitors}/{competitor.Id}/summary"))!;
        Assert.Equal(1, own.Encountered);
        Assert.Equal(repOpp.Id, Assert.Single(own.Opportunities!).Id);

        var all = (await adminClient.GetFromJsonAsync<CompetitorSummaryDto>($"{Competitors}/{competitor.Id}/summary"))!;
        Assert.Equal(2, all.Encountered);
    }

    [Fact]
    public async Task The_ids_filter_limits_the_lost_to_competitor_query_and_never_returns_another_tenants_opportunity()
    {
        var (_, adminA) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var competitor = await PostAsync<CompetitorDto>(clientA, Competitors, new SaveCompetitorRequest("Süzgeç Rakibi"));
        var company = await CompanyAsync(clientA);
        var first = await OpportunityAsync(clientA, company.Id, "Birinci kayıp", 1m);
        var second = await OpportunityAsync(clientA, company.Id, "İkinci kayıp", 2m);
        var open = await OpportunityAsync(clientA, company.Id, "Açık", 3m);
        foreach (var opportunity in new[] { first, second })
        {
            var row = await PostAsync<OpportunityCompetitorDto>(clientA, Rows, new SaveOpportunityCompetitorRequest(opportunity.Id, CompetitorId: competitor.Id));
            await ActionAsync(clientA, opportunity, "lose", new LoseOpportunityRequestDto(opportunity.Version, "Competitor", Note: "Fiyat", WinningCompetitorId: row.Id));
        }

        // Özetin kullandığı birleşim: yalnızca istenen kimlikler arasından bu rakibe kaybedilenler döner.
        async Task<Guid[]> IdsAsync(HttpClient client, string query) =>
            [.. (await client.GetFromJsonAsync<CrmPage<OpportunityDto>>($"/api/crm/opportunities?{query}"))!.Items.Select(o => o.Id).Order()];

        Assert.Equal([first.Id], await IdsAsync(clientA, $"lostToCompetitorId={competitor.Id}&ids={first.Id},{open.Id}"));
        Assert.Equal(new[] { second.Id, open.Id }.Order(), await IdsAsync(clientA, $"ids={second.Id},{open.Id}"));

        // Başka tenant kimlikleri bilse de fırsat dönmez.
        Assert.Empty(await IdsAsync(clientB, $"ids={first.Id},{open.Id}"));

        // Geçersiz ya da 50'den uzun liste süzgeçsiz sonuca dönüşmez, doğrulama hatasıdır.
        Assert.Contains("ids", (await ProblemAsync(await clientA.GetAsync("/api/crm/opportunities?ids=abc"))).Errors.Keys);
        var tooMany = string.Join(',', Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()));
        Assert.Contains("ids", (await ProblemAsync(await clientA.GetAsync($"/api/crm/opportunities?ids={tooMany}"))).Errors.Keys);
    }

    [Fact]
    public async Task Competitor_endpoints_return_403_when_the_opportunities_feature_is_closed()
    {
        var (tenant, admin) = await SetUpAsync();
        var manager = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [.. SalesPermissions, "core.settings.manage"], Scope.All, manager);
        using var client = await LoginAsync(manager);
        var competitor = await PostAsync<CompetitorDto>(client, Competitors, new SaveCompetitorRequest("Bölüm Rakibi"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Competitors)).StatusCode);

        const string key = "crm.features.disabled";
        var settings = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(s => s.Key == key);
        var save = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new("crm.opportunities", settings.Version) }));
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Competitors)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Competitors}/{competitor.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Competitors}/{competitor.Id}/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Competitors, new SaveCompetitorRequest("Kapalıyken"))).StatusCode);
    }

    private static async Task ActionAsync(HttpClient client, OpportunityDto opp, string action, object body)
    {
        var response = await client.PostAsJsonAsync($"/api/crm/opportunities/{opp.Id}/{action}", body);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<CompanyDto> CompanyAsync(HttpClient client) =>
        await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..14]));

    private static async Task<OpportunityDto> OpportunityAsync(HttpClient client, Guid companyId, string title, decimal amount) =>
        await PostAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest(title, companyId, Amount: amount, Currency: "TRY"));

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
