using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Platform;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Users;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kayıt paylaşımı uçları (ADR-0069, PR-3): mutlu yol, doğrulama (422), yetki (403), tenant izolasyonu (404) ve denetim kaydı.
/// Roller Own kapsamlıdır; paylaşım izinleri mevcut rollere otomatik eklenmediği için açıkça verilir.
/// </summary>
public class RecordShareEndpointTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Company = "crm.company";
    private const int User = RecordShareTargetKindDto.User;
    private const int TeamKind = RecordShareTargetKindDto.Team;
    private static readonly string[] OwnerAccess = [CompaniesRead, CompaniesWrite, CompaniesShare];
    private static readonly string[] PlainAccess = [CompaniesRead, CompaniesWrite];
    private static readonly string[] ViewerAccess = [CompaniesRead, CompaniesShare];

    [Fact]
    public async Task Share_list_change_rights_and_remove_happy_path()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var company = await CreateCompanyAsync(owner, "Paylaşılacak");
        Assert.Equal(HttpStatusCode.NotFound, (await target.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);

        var put = await PutShareAsync(owner, company.Id, User, env.Target.Id, RecordShareRightsDto.Read);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var share = (await put.Content.ReadFromJsonAsync<RecordShareDto>())!;
        Assert.Equal(RecordShareRightsDto.Read, share.Rights);
        Assert.Equal(env.Target.Id, share.TargetId);
        Assert.Equal(HttpStatusCode.OK, (await target.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);

        var list = (await owner.GetFromJsonAsync<List<RecordShareDto>>($"/api/crm/companies/{company.Id}/shares"))!;
        Assert.Single(list);

        // Aynı hedefe ikinci PUT haklarını değiştirir (upsert); Okuma örtük eklenir.
        var changed = (await (await PutShareAsync(owner, company.Id, User, env.Target.Id, RecordShareRightsDto.Update))
            .Content.ReadFromJsonAsync<RecordShareDto>())!;
        Assert.Equal(share.Id, changed.Id);
        Assert.Equal(RecordShareRightsDto.Read | RecordShareRightsDto.Update, changed.Rights);
        Assert.Single((await owner.GetFromJsonAsync<List<RecordShareDto>>($"/api/crm/companies/{company.Id}/shares"))!);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/crm/companies/{company.Id}/shares/{share.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await target.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<List<RecordShareDto>>($"/api/crm/companies/{company.Id}/shares"))!);
    }

    [Fact]
    public async Task Team_target_is_accepted_for_manual_team()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        var company = await CreateCompanyAsync(owner, "Ekibe");
        Guid teamId = await CreateTeamAsync(env.Tenant.Id, departmentBusinessUnit: false);
        var put = await PutShareAsync(owner, company.Id, TeamKind, teamId, RecordShareRightsDto.Read);
        Assert.True(put.StatusCode == HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Invalid_rights_and_targets_are_rejected_with_422()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        var company = await CreateCompanyAsync(owner, "Doğrulama");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutShareAsync(owner, company.Id, User, env.Target.Id, 0)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutShareAsync(owner, company.Id, User, env.Target.Id, 1 << 10)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutShareAsync(owner, company.Id, 9, env.Target.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutShareAsync(owner, company.Id, User, env.Owner.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutShareAsync(owner, company.Id, User, Guid.NewGuid(), 1)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutShareAsync(owner, company.Id, TeamKind, Guid.NewGuid(), 1)).StatusCode);

        // Departman varsayılan ekibi hedef olamaz.
        Guid departmentTeam = await CreateTeamAsync(env.Tenant.Id, departmentBusinessUnit: true);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutShareAsync(owner, company.Id, TeamKind, departmentTeam, 1)).StatusCode);

        // Destek üyeliği hedef olamaz.
        using (var scope = factory.OpenScope(env.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == env.Support.Id && m.TenantId == env.Tenant.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutShareAsync(owner, company.Id, User, env.Support.Id, 1)).StatusCode);

        // Başka tenant'ın kullanıcısı hedef olamaz.
        var otherTenant = await factory.CreateTenantAsync();
        var foreign = await factory.CreateUserAsync(otherTenant);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutShareAsync(owner, company.Id, User, foreign.Id, 1)).StatusCode);

        Assert.Empty((await owner.GetFromJsonAsync<List<RecordShareDto>>($"/api/crm/companies/{company.Id}/shares"))!);
    }

    [Fact]
    public async Task Share_permission_is_required()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var plain = await LoginAsync(env.Plain);
        var company = await CreateCompanyAsync(plain, "İzinsiz");

        Assert.Equal(HttpStatusCode.Forbidden, (await PutShareAsync(plain, company.Id, User, env.Target.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.GetAsync($"/api/crm/companies/{company.Id}/shares")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.DeleteAsync($"/api/crm/companies/{company.Id}/shares/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Read_only_share_cannot_be_reshared_and_rights_cannot_be_escalated()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var viewer = await LoginAsync(env.Viewer);
        var company = await CreateCompanyAsync(owner, "Yükseltme");

        // Yalnız Okuma paylaşımı: viewer kaydı görür ama paylaşamaz.
        Assert.Equal(HttpStatusCode.OK, (await PutShareAsync(owner, company.Id, User, env.Viewer.Id, RecordShareRightsDto.Read)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutShareAsync(viewer, company.Id, User, env.Target.Id, RecordShareRightsDto.Read)).StatusCode);

        // Güncelleme + Paylaş hakkı varsa paylaşabilir, ama kendinde olmayan hakkı (Silme; ayrıca Güncelleme izni yok) veremez.
        Assert.Equal(HttpStatusCode.OK, (await PutShareAsync(owner, company.Id, User, env.Viewer.Id,
            RecordShareRightsDto.Update | RecordShareRightsDto.Share | RecordShareRightsDto.Delete)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutShareAsync(viewer, company.Id, User, env.Target.Id, RecordShareRightsDto.Delete)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutShareAsync(viewer, company.Id, User, env.Target.Id, RecordShareRightsDto.Assign)).StatusCode);
    }

    [Fact]
    public async Task Sharing_needs_the_update_permission_of_the_type()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var viewer = await LoginAsync(env.Viewer);
        var company = await CreateCompanyAsync(owner, "Güncelleme izni");

        // Viewer paylaşım izni ve kayıtta Güncelleme + Paylaş hakkı taşır, ama tür Güncelleme izni yoktur.
        Assert.Equal(HttpStatusCode.OK, (await PutShareAsync(owner, company.Id, User, env.Viewer.Id,
            RecordShareRightsDto.Update | RecordShareRightsDto.Share)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutShareAsync(viewer, company.Id, User, env.Target.Id, RecordShareRightsDto.Read)).StatusCode);
    }

    [Fact]
    public async Task Sharer_cannot_overwrite_or_remove_a_share_wider_than_own_rights()
    {
        var env = await SetUpAsync();
        var sharer = await factory.CreateUserAsync(env.Tenant);
        await factory.CreateRoleAsync(env.Tenant.Id, [.. OwnerAccess], Scope.Own, sharer);
        using var owner = await LoginAsync(env.Owner);
        using var sharerClient = await LoginAsync(sharer);
        var company = await CreateCompanyAsync(owner, "Ezme koruması");

        // Paylaşan yalnız Güncelleme + Paylaş hakkı alır; Silme hakkı onda yoktur.
        Assert.Equal(HttpStatusCode.OK, (await PutShareAsync(owner, company.Id, User, sharer.Id,
            RecordShareRightsDto.Update | RecordShareRightsDto.Share)).StatusCode);
        var wide = (await (await PutShareAsync(owner, company.Id, User, env.Target.Id,
            RecordShareRightsDto.Read | RecordShareRightsDto.Delete)).Content.ReadFromJsonAsync<RecordShareDto>())!;

        // Sahibin verdiği daha geniş paylaşımı ne daraltabilir ne silebilir.
        Assert.Equal(HttpStatusCode.Forbidden, (await PutShareAsync(sharerClient, company.Id, User, env.Target.Id, RecordShareRightsDto.Read)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sharerClient.DeleteAsync($"/api/crm/companies/{company.Id}/shares/{wide.Id}")).StatusCode);
        Assert.Equal(RecordShareRightsDto.Read | RecordShareRightsDto.Delete,
            (await owner.GetFromJsonAsync<List<RecordShareDto>>($"/api/crm/companies/{company.Id}/shares"))!.Single(x => x.Id == wide.Id).Rights);
    }

    [Fact]
    public async Task Record_of_another_tenant_is_404()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);

        var other = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(other.Id, "crm", enabled: true);
        var foreignOwner = await factory.CreateUserAsync(other);
        await factory.CreateRoleAsync(other.Id, [.. OwnerAccess], Scope.All, foreignOwner);
        using var foreign = await LoginAsync(foreignOwner);
        var foreignCompany = await CreateCompanyAsync(foreign, "Yabancı");

        Assert.Equal(HttpStatusCode.NotFound, (await PutShareAsync(owner, foreignCompany.Id, User, env.Target.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/crm/companies/{foreignCompany.Id}/shares")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync($"/api/crm/companies/{foreignCompany.Id}/shares/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Unreadable_record_of_a_colleague_is_404_for_sharing()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var viewer = await LoginAsync(env.Viewer);
        var company = await CreateCompanyAsync(owner, "Görünmez");
        Assert.Equal(HttpStatusCode.NotFound, (await PutShareAsync(viewer, company.Id, User, env.Target.Id, 1)).StatusCode);
    }

    [Fact]
    public async Task Share_changes_are_audited_in_the_same_transaction()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        var company = await CreateCompanyAsync(owner, "Denetim");
        int before = await CountAuditAsync(env.Tenant.Id, company.Id);

        var share = (await (await PutShareAsync(owner, company.Id, User, env.Target.Id, 1)).Content.ReadFromJsonAsync<RecordShareDto>())!;
        Assert.Equal(before + 1, await CountAuditAsync(env.Tenant.Id, company.Id));
        await PutShareAsync(owner, company.Id, User, env.Target.Id, 3);
        Assert.Equal(before + 2, await CountAuditAsync(env.Tenant.Id, company.Id));
        await owner.DeleteAsync($"/api/crm/companies/{company.Id}/shares/{share.Id}");
        Assert.Equal(before + 3, await CountAuditAsync(env.Tenant.Id, company.Id));
    }

    [Fact]
    public async Task Child_record_types_are_not_shareable()
    {
        var env = await SetUpAsync();
        var membership = await factory.GetMembershipIdAsync(env.Owner.Id, env.Tenant.Id);
        using var scope = factory.OpenScope(env.Tenant.Id, (env.Owner.Id, membership));
        var service = scope.ServiceProvider.GetRequiredService<IRecordShareService>();

        var result = await service.SetAsync(
            "crm.opportunity-competitor", Guid.NewGuid(), RecordShareTargetKind.User, env.Target.Id, RecordShareRights.Read, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(RecordErrorCode.ValidationFailed, result.Error!.Code);
    }

    private async Task<int> CountAuditAsync(Guid tenantId, Guid recordId)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.AuditLog.AsNoTracking().CountAsync(a => a.RecordId == recordId && a.EntityKey == Company);
    }

    private async Task<Guid> CreateTeamAsync(Guid tenantId, bool departmentBusinessUnit)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        string name = "Ekip " + Guid.NewGuid().ToString("N")[..8];
        Team team;
        if (departmentBusinessUnit)
        {
            Guid unit = await db.BusinessUnits.AsNoTracking().Select(b => b.Id).FirstAsync();
            Team? existing = await db.Teams.FirstOrDefaultAsync(t => t.BusinessUnitId == unit);
            if (existing is not null)
            {
                return existing.Id;
            }

            team = Team.CreateDepartmentDefault(unit, name);
        }
        else
        {
            team = new Team(name, null);
        }

        db.Teams.Add(team);
        await db.SaveChangesAsync();
        return team.Id;
    }

    private static Task<HttpResponseMessage> PutShareAsync(HttpClient client, Guid recordId, int kind, Guid targetId, int rights) =>
        client.PutAsJsonAsync($"/api/crm/companies/{recordId}/shares", new SaveRecordShareRequest(kind, targetId, rights));

    private sealed record Env(Tenant Tenant, ModulixUser Owner, ModulixUser Target, ModulixUser Plain, ModulixUser Viewer, ModulixUser Support);

    private async Task<Env> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var owner = await factory.CreateUserAsync(tenant);
        var target = await factory.CreateUserAsync(tenant);
        var plain = await factory.CreateUserAsync(tenant);
        var viewer = await factory.CreateUserAsync(tenant);
        var support = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [.. OwnerAccess], Scope.Own, owner);
        await factory.CreateRoleAsync(tenant.Id, [.. PlainAccess], Scope.Own, target, plain, support);
        await factory.CreateRoleAsync(tenant.Id, [.. ViewerAccess], Scope.Own, viewer);
        return new Env(tenant, owner, target, plain, viewer, support);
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
