using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Platform;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;
using SharedScope = Modulix.Shared.Access.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// İşlem başına erişim düzeyi (hücre yazan uç yok; testler hücreyi doğrudan veritabanına ekler): okuma düzeyi rolün kapsamıdır,
/// güncelleme/silme/atama hücreleri okumayla kesilir. Okunamayan kayıt 404, okunabilir ama işlem kapsamı dışındaki kayıt 403 döner.
/// </summary>
public class OperationScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Company = "crm.company";
    private static readonly string[] Access = [CompaniesRead, CompaniesWrite, ContactsRead, ContactsWrite];

    [Fact]
    public async Task Role_without_cells_behaves_as_before()
    {
        var setup = await SetUpAsync(Scope.All);
        using var rep = await LoginAsync(setup.Rep);

        var other = await CreateCompanyAsync(setup.AdminClient, "Yönetici firması");
        var update = await rep.PutAsJsonAsync($"/api/crm/companies/{other.Id}", new SaveCompanyRequest("Güncel", Version: other.Version));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updated = (await update.Content.ReadFromJsonAsync<CompanyDto>())!;
        Assert.Equal(HttpStatusCode.NoContent, (await rep.DeleteAsync($"/api/crm/companies/{other.Id}?version={updated.Version}")).StatusCode);
    }

    [Fact]
    public async Task Update_cell_narrower_than_read_lists_others_but_forbids_updating_them()
    {
        var setup = await SetUpAsync(Scope.All);
        await AddCellAsync(setup.Tenant.Id, setup.Role.Id, RecordScopeOperation.Update, Scope.Own);
        using var rep = await LoginAsync(setup.Rep);

        var other = await CreateCompanyAsync(setup.AdminClient, "Başkasının");
        var own = await CreateCompanyAsync(rep, "Kendi");

        var list = (await rep.GetFromJsonAsync<CrmPage<CompanyDto>>("/api/crm/companies?pageSize=200"))!;
        Assert.Contains(list.Items, c => c.Id == other.Id);
        Assert.Equal(HttpStatusCode.OK, (await rep.GetAsync($"/api/crm/companies/{other.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await rep.PutAsJsonAsync($"/api/crm/companies/{other.Id}", new SaveCompanyRequest("Ele geçir", Version: other.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await rep.PutAsJsonAsync($"/api/crm/companies/{own.Id}", new SaveCompanyRequest("Kendi güncel", Version: own.Version, OwnerId: setup.Rep.Id))).StatusCode);
    }

    [Fact]
    public async Task Delete_cell_forbids_deleting_others_and_unreadable_records_stay_not_found()
    {
        var setup = await SetUpAsync(Scope.All);
        await AddCellAsync(setup.Tenant.Id, setup.Role.Id, RecordScopeOperation.Delete, Scope.Own);
        using var rep = await LoginAsync(setup.Rep);

        var other = await CreateCompanyAsync(setup.AdminClient, "Başkasının");
        var own = await CreateCompanyAsync(rep, "Kendi");

        Assert.Equal(HttpStatusCode.Forbidden, (await rep.DeleteAsync($"/api/crm/companies/{other.Id}?version={other.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await rep.DeleteAsync($"/api/crm/companies/{own.Id}?version={own.Version}")).StatusCode);

        // Okuma kapsamı yalnızca kendisi olan rolde başkasının kaydı okunamaz: 403 değil 404 (varlığı sızmaz).
        var narrow = await SetUpAsync(Scope.Own);
        await AddCellAsync(narrow.Tenant.Id, narrow.Role.Id, RecordScopeOperation.Delete, Scope.Own);
        using var narrowRep = await LoginAsync(narrow.Rep);
        var hidden = await CreateCompanyAsync(narrow.AdminClient, "Görünmeyen");
        Assert.Equal(HttpStatusCode.NotFound, (await narrowRep.DeleteAsync($"/api/crm/companies/{hidden.Id}?version={hidden.Version}")).StatusCode);
    }

    [Fact]
    public async Task Assign_cell_limits_new_owner_and_falls_back_to_the_update_cell()
    {
        var setup = await SetUpAsync(Scope.All);
        await AddCellAsync(setup.Tenant.Id, setup.Role.Id, RecordScopeOperation.Assign, Scope.Own);
        using var rep = await LoginAsync(setup.Rep);
        var own = await CreateCompanyAsync(rep, "Kendi");

        var assign = await rep.PutAsJsonAsync($"/api/crm/companies/{own.Id}",
            new SaveCompanyRequest("Kendi", Version: own.Version, OwnerId: setup.Colleague.Id));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, assign.StatusCode);
        Assert.Contains("ownerId", await assign.Content.ReadAsStringAsync());

        // Atama hücresi yok, güncelleme hücresi Own: atama güncelleme düzeyine düşer.
        var fallback = await SetUpAsync(Scope.All);
        await AddCellAsync(fallback.Tenant.Id, fallback.Role.Id, RecordScopeOperation.Update, Scope.Own);
        using var fallbackRep = await LoginAsync(fallback.Rep);
        var mine = await CreateCompanyAsync(fallbackRep, "Kendi");
        var moved = await fallbackRep.PutAsJsonAsync($"/api/crm/companies/{mine.Id}",
            new SaveCompanyRequest("Kendi", Version: mine.Version, OwnerId: fallback.Colleague.Id));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, moved.StatusCode);
        Assert.Contains("ownerId", await moved.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Roles_are_united_per_operation()
    {
        var setup = await SetUpAsync(Scope.All);
        await AddCellAsync(setup.Tenant.Id, setup.Role.Id, RecordScopeOperation.Delete, Scope.Own);
        using var rep = await LoginAsync(setup.Rep);
        var other = await CreateCompanyAsync(setup.AdminClient, "Başkasının");
        Assert.Equal(HttpStatusCode.Forbidden, (await rep.DeleteAsync($"/api/crm/companies/{other.Id}?version={other.Version}")).StatusCode);

        // İkinci rol silmeyi herkese açar: birleşim geçerlidir.
        var second = await factory.CreateRoleAsync(setup.Tenant.Id, Access, Scope.All);
        await AddCellAsync(setup.Tenant.Id, second.Id, RecordScopeOperation.Delete, Scope.All);
        using (var scope = factory.OpenScope(setup.Tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var membership = await factory.GetMembershipIdAsync(setup.Rep.Id, setup.Tenant.Id);
            Assert.True(await roles.SetMembershipRolesAsync(membership, [setup.Role.Id, second.Id], CancellationToken.None));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await rep.DeleteAsync($"/api/crm/companies/{other.Id}?version={other.Version}")).StatusCode);
    }

    [Fact]
    public async Task Write_cell_wider_than_read_is_intersected_with_read()
    {
        var setup = await SetUpAsync(Scope.Own);
        await AddCellAsync(setup.Tenant.Id, setup.Role.Id, RecordScopeOperation.Update, Scope.All);
        using var rep = await LoginAsync(setup.Rep);
        var other = await CreateCompanyAsync(setup.AdminClient, "Başkasının");
        var own = await CreateCompanyAsync(rep, "Kendi");

        Assert.Equal(HttpStatusCode.NotFound, (await rep.GetAsync($"/api/crm/companies/{other.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await rep.PutAsJsonAsync($"/api/crm/companies/{other.Id}", new SaveCompanyRequest("Ele geçir", Version: other.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await rep.PutAsJsonAsync($"/api/crm/companies/{own.Id}", new SaveCompanyRequest("Kendi güncel", Version: own.Version, OwnerId: setup.Rep.Id))).StatusCode);
    }

    [Fact]
    public async Task Platform_limit_narrows_cells()
    {
        var setup = await SetUpAsync(Scope.All);
        await AddCellAsync(setup.Tenant.Id, setup.Role.Id, RecordScopeOperation.Update, Scope.All);
        var membership = await factory.GetMembershipIdAsync(setup.Rep.Id, setup.Tenant.Id);
        var context = new TenantContext(setup.Tenant.Id, setup.Rep.Id, membership);

        using (var scope = factory.OpenScope(setup.Tenant.Id))
        {
            var dataScope = scope.ServiceProvider.GetRequiredService<IDataScopeService>();
            Assert.Null(await dataScope.GetOwnersAsync(context, Company, RecordScopeOperation.Update, CancellationToken.None));
        }

        using var platform = await LoginAsync(await CreatePlatformAdministratorAsync());
        Assert.Equal(HttpStatusCode.OK, (await platform.PutAsJsonAsync($"/api/platform/tenants/{setup.Tenant.Id}/scope-limits",
            new SetScopeLimitsRequest([new ScopeLimitDto(Company, SharedScope.Own)]))).StatusCode);

        using (var scope = factory.OpenScope(setup.Tenant.Id))
        {
            var dataScope = scope.ServiceProvider.GetRequiredService<IDataScopeService>();
            var owners = await dataScope.GetOwnersAsync(context, Company, RecordScopeOperation.Update, CancellationToken.None);
            Assert.NotNull(owners);
            Assert.Equal(setup.Rep.Id, Assert.Single(owners));
        }
    }

    [Fact]
    public async Task Cells_of_one_tenant_do_not_affect_another()
    {
        var a = await SetUpAsync(Scope.All);
        var b = await SetUpAsync(Scope.All);
        await AddCellAsync(a.Tenant.Id, a.Role.Id, RecordScopeOperation.Delete, Scope.Own);
        using var repA = await LoginAsync(a.Rep);
        using var repB = await LoginAsync(b.Rep);

        var inA = await CreateCompanyAsync(a.AdminClient, "A firması");
        var inB = await CreateCompanyAsync(b.AdminClient, "B firması");
        Assert.Equal(HttpStatusCode.Forbidden, (await repA.DeleteAsync($"/api/crm/companies/{inA.Id}?version={inA.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await repB.DeleteAsync($"/api/crm/companies/{inB.Id}?version={inB.Version}")).StatusCode);
    }

    [Fact]
    public async Task Child_record_cannot_be_added_to_a_parent_outside_the_update_scope()
    {
        var setup = await SetUpAsync(Scope.All);
        await AddCellAsync(setup.Tenant.Id, setup.Role.Id, RecordScopeOperation.Update, Scope.Own);
        using var rep = await LoginAsync(setup.Rep);

        var other = await CreateCompanyAsync(setup.AdminClient, "Başkasının");
        var own = await CreateCompanyAsync(rep, "Kendi");
        var contact = await rep.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest("Ayşe", "Yılmaz"));
        Assert.Equal(HttpStatusCode.Created, contact.StatusCode);
        var contactId = (await contact.Content.ReadFromJsonAsync<ContactDto>())!.Id;

        // Görülür ama güncelleme kapsamı dışındaki firmaya bağ eklenemez; kendi firmasına eklenir.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await rep.PostAsJsonAsync("/api/crm/company-contacts", new SaveCompanyContactRequest(other.Id, contactId))).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await rep.PostAsJsonAsync("/api/crm/company-contacts", new SaveCompanyContactRequest(own.Id, contactId))).StatusCode);
    }

    private async Task AddCellAsync(Guid tenantId, Guid roleId, RecordScopeOperation operation, Scope scope)
    {
        using var serviceScope = factory.OpenScope(tenantId);
        var db = serviceScope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        db.RoleScopeOperationOverrides.Add(new RoleScopeOperationOverride(roleId, Company, operation, scope));
        await db.SaveChangesAsync();
    }

    private async Task<(Core.Platform.Tenant Tenant, RoleSummary Role, ModulixUser Rep, ModulixUser Colleague, HttpClient AdminClient)> SetUpAsync(Scope readScope)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var rep = await factory.CreateUserAsync(tenant);
        var colleague = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        // Çalışma arkadaşı da aynı kapsamlı rolde: atanabilir sahip olması için okuma düzeyi yeterlidir.
        var role = await factory.CreateRoleAsync(tenant.Id, Access, readScope, rep, colleague);
        return (tenant, role, rep, colleague, await LoginAsync(admin));
    }

    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
    }

    private async Task<ModulixUser> CreatePlatformAdministratorAsync()
    {
        var user = await factory.CreateUserAsync();
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ModulixUser>>();
        var stored = (await users.FindByIdAsync(user.Id.ToString()))!;
        stored.IsPlatformAdministrator = true;
        Assert.True((await users.UpdateAsync(stored)).Succeeded);
        return user;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
