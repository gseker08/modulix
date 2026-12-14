using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Users;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kayıt paylaşımı kapıları (ADR-0069): paylaşım satırı kayıt kapsamını genişletir (liste, tek kayıt, yazma), izin anahtarını vermez,
/// ekip üyeliğini izler, tenant sınırını aşmaz, kayıt silinince temizlenir. Paylaşım uçları henüz yok; satırlar doğrudan eklenir.
/// </summary>
public class RecordShareAccessTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Company = "crm.company";
    private static readonly string[] CompanyAccess = [CompaniesRead, CompaniesWrite];
    private static readonly string[] ReadOnly = [CompaniesRead];
    private static readonly string[] OpportunityAccess = [CompaniesRead, CompaniesWrite, OpportunitiesRead, OpportunitiesWrite];

    [Fact]
    public async Task Read_share_makes_record_visible_in_list_and_detail_only_for_the_target()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var company = await CreateCompanyAsync(owner, "B firması");

        Assert.Equal(HttpStatusCode.NotFound, (await target.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
        Assert.Equal(0, (await target.GetFromJsonAsync<CrmPage<CompanyDto>>("/api/crm/companies"))!.TotalCount);

        await ShareAsync(env, company.Id, env.Target, RecordShareRights.Read);

        Assert.Equal(HttpStatusCode.OK, (await target.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
        var page = (await target.GetFromJsonAsync<CrmPage<CompanyDto>>("/api/crm/companies"))!;
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(company.Id, page.Items.Single().Id);

        // Paylaşılmayan üçüncü kullanıcı hâlâ göremez.
        using var other = await LoginAsync(env.Other);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
    }

    [Fact]
    public async Task Share_rights_gate_update_and_delete_separately()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var company = await CreateCompanyAsync(owner, "Hak firması");
        await ShareAsync(env, company.Id, env.Target, RecordShareRights.Read);

        // Yalnız okuma paylaşımı: görür ama güncelleyemez (403, 404 değil).
        Assert.Equal(HttpStatusCode.Forbidden, (await target.PutAsJsonAsync($"/api/crm/companies/{company.Id}", new SaveCompanyRequest("Yeni ad", Version: company.Version, OwnerId: company.OwnerId))).StatusCode);

        await ShareAsync(env, company.Id, env.Target, RecordShareRights.Update);
        var updated = await target.PutAsJsonAsync($"/api/crm/companies/{company.Id}", new SaveCompanyRequest("Yeni ad", Version: company.Version, OwnerId: company.OwnerId));
        Assert.True(HttpStatusCode.OK == updated.StatusCode, await updated.Content.ReadAsStringAsync());

        // Silme bayrağı yok: 403.
        Assert.Equal(HttpStatusCode.Forbidden, (await target.DeleteAsync($"/api/crm/companies/{company.Id}?version={company.Version}")).StatusCode);
    }

    [Fact]
    public async Task Share_does_not_grant_a_missing_permission()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var readOnly = await LoginAsync(env.ReadOnly);
        var company = await CreateCompanyAsync(owner, "İzin firması");
        await ShareAsync(env, company.Id, env.ReadOnly, RecordShareRights.Update | RecordShareRights.Delete);

        Assert.Equal(HttpStatusCode.OK, (await readOnly.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.PutAsJsonAsync($"/api/crm/companies/{company.Id}", new SaveCompanyRequest("X", Version: company.Version, OwnerId: company.OwnerId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.DeleteAsync($"/api/crm/companies/{company.Id}?version={company.Version}")).StatusCode);
    }

    [Fact]
    public async Task Team_share_follows_team_membership()
    {
        var env = await SetUpAsync();
        using var admin = await LoginAsync(env.Admin);
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        using var other = await LoginAsync(env.Other);
        var company = await CreateCompanyAsync(owner, "Ekip firması");

        var created = await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Paylaşım ekibi", null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var team = (await created.Content.ReadFromJsonAsync<TeamDetailDto>())!;
        var targetMembership = await factory.GetMembershipIdAsync(env.Target.Id, env.Tenant.Id);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([targetMembership]))).StatusCode);

        using (var scope = factory.OpenScope(env.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.RecordShares.Add(RecordShare.ForTeam(Company, company.Id, team.Id, RecordShareRights.Read, null));
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await target.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);

        // Ekipten çıkan bir sonraki istekte göremez.
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsJsonAsync($"/api/users/{targetMembership}/teams", new SetMembershipTeamsRequest([]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await target.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
    }

    [Fact]
    public async Task Share_works_for_opportunities_too()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var company = await CreateCompanyAsync(owner, "Fırsat firması");
        var created = await owner.PostAsJsonAsync("/api/crm/opportunities", new SaveOpportunityRequest("Fırsat", company.Id));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var opportunity = (await created.Content.ReadFromJsonAsync<OpportunityDto>())!;

        Assert.Equal(HttpStatusCode.NotFound, (await target.GetAsync($"/api/crm/opportunities/{opportunity.Id}")).StatusCode);
        await ShareAsync(env, opportunity.Id, env.Target, RecordShareRights.Read, "crm.opportunity");
        Assert.Equal(HttpStatusCode.OK, (await target.GetAsync($"/api/crm/opportunities/{opportunity.Id}")).StatusCode);
        Assert.Equal(1, (await target.GetFromJsonAsync<CrmPage<OpportunityDto>>("/api/crm/opportunities"))!.TotalCount);
    }

    [Fact]
    public async Task Share_row_of_another_tenant_grants_nothing()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var company = await CreateCompanyAsync(owner, "A firması");

        // B tenant'ında aynı kayıt kimliğiyle, hedefin B'deki üyeliğine paylaşım satırı.
        var other = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(other.Id, "crm", enabled: true);
        var foreignUser = await factory.CreateUserAsync(other);
        var foreignMembership = await factory.GetMembershipIdAsync(foreignUser.Id, other.Id);
        using (var scope = factory.OpenScope(other.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.RecordShares.Add(RecordShare.ForMembership(Company, company.Id, foreignMembership, RecordShareRights.Read, null));
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NotFound, (await target.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
        Assert.Equal(0, (await target.GetFromJsonAsync<CrmPage<CompanyDto>>("/api/crm/companies"))!.TotalCount);
    }

    [Fact]
    public async Task Deleting_a_record_removes_its_share_rows()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        var company = await CreateCompanyAsync(owner, "Silinecek");
        await ShareAsync(env, company.Id, env.Target, RecordShareRights.Read);
        await ShareAsync(env, company.Id, env.Other, RecordShareRights.Read);
        Assert.Equal(2, await CountSharesAsync(env.Tenant.Id, company.Id));

        var deleted = await owner.DeleteAsync($"/api/crm/companies/{company.Id}?version={company.Version}");
        Assert.True(deleted.IsSuccessStatusCode, $"{(int)deleted.StatusCode} {await deleted.Content.ReadAsStringAsync()}");

        Assert.Equal(0, await CountSharesAsync(env.Tenant.Id, company.Id));
    }

    [Fact]
    public async Task Changing_the_owner_needs_the_assign_right_and_stays_inside_own_assign_scope()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var company = await CreateCompanyAsync(owner, "Atama firması");
        string url = $"/api/crm/companies/{company.Id}";

        // Güncelleme hakkı sorumluyu değiştirmeye yetmez.
        await ShareAsync(env, company.Id, env.Target, RecordShareRights.Update);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await target.PutAsJsonAsync(url,
            new SaveCompanyRequest(company.Name, Version: company.Version, OwnerId: env.Target.Id))).StatusCode);

        // Atama hakkıyla bile yeni sorumlu kişinin kendi atama kapsamında olmalıdır: başkasına atayamaz.
        await ShareAsync(env, company.Id, env.Target, RecordShareRights.Update | RecordShareRights.Assign);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await target.PutAsJsonAsync(url,
            new SaveCompanyRequest(company.Name, Version: company.Version, OwnerId: env.Other.Id))).StatusCode);

        // Kendine atayabilir.
        var taken = await target.PutAsJsonAsync(url, new SaveCompanyRequest(company.Name, Version: company.Version, OwnerId: env.Target.Id));
        Assert.True(HttpStatusCode.OK == taken.StatusCode, await taken.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Total_and_paging_stay_consistent_and_do_not_duplicate_records()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var shared1 = await CreateCompanyAsync(owner, "Paylaşılan 1");
        var shared2 = await CreateCompanyAsync(owner, "Paylaşılan 2");
        await CreateCompanyAsync(owner, "Paylaşılmayan");
        var own1 = await CreateCompanyAsync(target, "Kendi 1");
        await CreateCompanyAsync(target, "Kendi 2");
        await ShareAsync(env, shared1.Id, env.Target, RecordShareRights.Read);
        await ShareAsync(env, shared2.Id, env.Target, RecordShareRights.Read);
        // Kendi kaydı da paylaşılınca iki yoldan gelir; bir kez görünmeli.
        await ShareAsync(env, own1.Id, env.Target, RecordShareRights.Read);

        var first = (await target.GetFromJsonAsync<CrmPage<CompanyDto>>("/api/crm/companies?page=1&pageSize=3"))!;
        var second = (await target.GetFromJsonAsync<CrmPage<CompanyDto>>("/api/crm/companies?page=2&pageSize=3"))!;

        Assert.Equal(4, first.TotalCount);
        Assert.Equal(4, second.TotalCount);
        Assert.Equal(3, first.Items.Count);
        Assert.Single(second.Items);
        var ids = first.Items.Concat(second.Items).Select(c => c.Id).ToList();
        Assert.Equal(4, ids.Distinct().Count());
    }

    [Fact]
    public async Task Child_records_follow_the_shared_parent_opportunity()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        using var outsider = await LoginAsync(env.Other);
        var company = await CreateCompanyAsync(owner, "Alt kayıt firması");
        var opportunity = await CreateOpportunityAsync(owner, "Alt kayıt fırsatı", company.Id);
        var created = await owner.PostAsJsonAsync("/api/crm/opportunity-competitors", new SaveOpportunityCompetitorRequest(opportunity.Id, "Rakip A"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        string list = $"/api/crm/opportunity-competitors?opportunityId={opportunity.Id}";

        // Paylaşımsız: ne hedef ne üçüncü kullanıcı alt kaydı görür.
        Assert.Equal(0, (await target.GetFromJsonAsync<CrmPage<OpportunityCompetitorDto>>(list))!.TotalCount);

        // Yalnız Read paylaşımı: alt kayıt hedefe görünür, üçüncü kullanıcıya görünmez; yazma 403.
        await ShareAsync(env, opportunity.Id, env.Target, RecordShareRights.Read, "crm.opportunity");
        Assert.Equal(1, (await target.GetFromJsonAsync<CrmPage<OpportunityCompetitorDto>>(list))!.TotalCount);
        Assert.Equal(0, (await outsider.GetFromJsonAsync<CrmPage<OpportunityCompetitorDto>>(list))!.TotalCount);
        var denied = await target.PostAsJsonAsync("/api/crm/opportunity-competitors", new SaveOpportunityCompetitorRequest(opportunity.Id, "Rakip B"));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        // Update paylaşımı alt kayıt eklemeye yeter.
        await ShareAsync(env, opportunity.Id, env.Target, RecordShareRights.Update, "crm.opportunity");
        var added = await target.PostAsJsonAsync("/api/crm/opportunity-competitors", new SaveOpportunityCompetitorRequest(opportunity.Id, "Rakip B"));
        Assert.True(added.StatusCode == HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
        Assert.Equal(2, (await target.GetFromJsonAsync<CrmPage<OpportunityCompetitorDto>>(list))!.TotalCount);
    }

    [Fact]
    public async Task Record_can_link_to_a_shared_company_but_not_to_an_unshared_one()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var shared = await CreateCompanyAsync(owner, "Paylaşılan bağ firması");
        var hidden = await CreateCompanyAsync(owner, "Paylaşılmayan bağ firması");
        await ShareAsync(env, shared.Id, env.Target, RecordShareRights.Read);

        // Hedef paylaşılan firmaya kendi sorumlusu olduğu fırsatı bağlayabilir; paylaşılmayana bağlayamaz.
        var linked = await target.PostAsJsonAsync("/api/crm/opportunities", new SaveOpportunityRequest("Paylaşılan firmaya fırsat", shared.Id));
        Assert.True(linked.StatusCode == HttpStatusCode.Created, await linked.Content.ReadAsStringAsync());
        var refused = await target.PostAsJsonAsync("/api/crm/opportunities", new SaveOpportunityRequest("Paylaşılmayan firmaya fırsat", hidden.Id));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
    }

    private static async Task<OpportunityDto> CreateOpportunityAsync(HttpClient client, string title, Guid companyId)
    {
        var response = await client.PostAsJsonAsync("/api/crm/opportunities", new SaveOpportunityRequest(title, companyId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OpportunityDto>())!;
    }

    private async Task<int> CountSharesAsync(Guid tenantId, Guid recordId)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.RecordShares.AsNoTracking().CountAsync(s => s.RecordId == recordId);
    }

    private async Task ShareAsync(Env env, Guid recordId, ModulixUser target, RecordShareRights rights, string entityKey = Company)
    {
        var membership = await factory.GetMembershipIdAsync(target.Id, env.Tenant.Id);
        using var scope = factory.OpenScope(env.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var existing = await db.RecordShares.Where(s => s.RecordId == recordId && s.TargetMembershipId == membership).ToListAsync();
        db.RecordShares.RemoveRange(existing);
        db.RecordShares.Add(RecordShare.ForMembership(entityKey, recordId, membership, rights, null));
        await db.SaveChangesAsync();
    }

    private sealed record Env(Core.Platform.Tenant Tenant, ModulixUser Admin, ModulixUser Owner, ModulixUser Target, ModulixUser Other, ModulixUser ReadOnly);

    private async Task<Env> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var owner = await factory.CreateUserAsync(tenant);
        var target = await factory.CreateUserAsync(tenant);
        var other = await factory.CreateUserAsync(tenant);
        var readOnly = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        // Herkes yalnızca kendi kayıtlarını görür (Own); paylaşım olmadan başkasının kaydı görünmez.
        await factory.CreateRoleAsync(tenant.Id, [.. OpportunityAccess], Scope.Own, owner, target, other);
        await factory.CreateRoleAsync(tenant.Id, ReadOnly, Scope.Own, readOnly);
        return new Env(tenant, admin, owner, target, other, readOnly);
    }

    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
