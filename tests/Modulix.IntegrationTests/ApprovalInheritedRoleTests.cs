using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Approvals;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Approvals;
using Modulix.Shared.Auth;
using Modulix.Shared.Notifications;
using Modulix.Shared.Users;
using SharedScope = Modulix.Shared.Access.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Rol onaycısı etkin rolle çözülür (ADR-0027): departmandan (üst departmandan devralınan dahil) ya da ekipten (departman ekibi
/// dahil) rol alan etkin üye onaycıdır. Mutlu yol, hata, tenant izolasyonu ve yetki.
/// </summary>
public class ApprovalInheritedRoleTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly string[] Requester = [CoreModule.Permissions.RequestApprovals];
    private static readonly string[] Decider = [CoreModule.Permissions.DecideApprovals];

    public enum Source
    {
        Department,
        ParentDepartment,
        Team,
        DepartmentTeam,
    }

    [Theory]
    [InlineData(Source.Department)]
    [InlineData(Source.ParentDepartment)]
    [InlineData(Source.Team)]
    [InlineData(Source.DepartmentTeam)]
    public async Task Inherited_role_holder_is_notified_sees_and_decides(Source source)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient member = await LoginAsync(s.Member);
        RoleDto role = await CreateRoleAsync(admin, Decider);

        switch (source)
        {
            case Source.Department:
                await MoveAsync(admin, s.MemberMembershipId, s.UnitA.Id);
                await SetUnitRolesAsync(admin, s.UnitA.Id, (role.Id, false));
                break;
            case Source.ParentDepartment:
                await MoveAsync(admin, s.MemberMembershipId, s.ChildOfA.Id);
                await SetUnitRolesAsync(admin, s.UnitA.Id, (role.Id, true));
                break;
            case Source.Team:
                TeamDetailDto team = await ReadAsync<TeamDetailDto>(
                    await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Onay ekibi", null)), HttpStatusCode.Created);
                await PutOkAsync(admin, $"/api/teams/{team.Id}/members", new SetTeamMembersRequest([s.MemberMembershipId]));
                await PutOkAsync(admin, $"/api/teams/{team.Id}/roles", new SetTeamRolesRequest([role.Id]));
                break;
            default:
                await MoveAsync(admin, s.MemberMembershipId, s.UnitA.Id);
                TeamDto unitTeam = (await GetAsync<List<TeamDto>>(admin, "/api/teams")).Single(t => t.BusinessUnitId == s.UnitA.Id);
                await PutOkAsync(admin, $"/api/teams/{unitTeam.Id}/roles", new SetTeamRolesRequest([role.Id]));
                break;
        }

        ApprovalRequestDto opened = await OpenAsync(requester, await CreateDefinitionAsync(admin, role.Id));
        Assert.False(opened.Steps[0].IsOrphaned);

        Assert.Single((await GetAsync<NotificationPageDto>(member, "/api/notifications")).Items, n => n.Kind == "approval.waiting");
        Assert.Equal(1, await EmailCountAsync(s, opened.Id));
        Assert.Equal(1, (await GetAsync<ApprovalOverviewDto>(member, "/api/approvals/overview")).WaitingForMe);
        Assert.Equal(opened.Id, Assert.Single((await GetAsync<ApprovalRequestPageDto>(member, "/api/approvals/requests?view=waiting")).Items).Id);
        ApprovalRequestDto seen = await GetAsync<ApprovalRequestDto>(member, $"/api/approvals/requests/{opened.Id}");
        Assert.True(seen.CanDecide);

        ApprovalRequestDto done = await ReadAsync<ApprovalRequestDto>(await DecideAsync(member, seen), HttpStatusCode.OK);
        Assert.Equal("Approved", done.Status);
    }

    [Fact]
    public async Task Pending_request_follows_department_membership()
    {
        Setup s = await SetUpAsync();
        // Karar izni doğrudan verilir: 404, iznin değil onaycılığın olmadığını gösterir. Kapsam "kendi": geniş kapsam salt okunur gösterirdi (ADR-0084).
        await factory.CreateRoleAsync(s.Tenant.Id, Decider, Modulix.Core.Contracts.Authorization.RecordScope.Own, s.Member);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient member = await LoginAsync(s.Member);
        using HttpClient other = await LoginAsync(s.Other);
        RoleDto role = await CreateRoleAsync(admin, Decider);
        await MoveAsync(admin, s.OtherMembershipId, s.UnitA.Id);
        await SetUnitRolesAsync(admin, s.UnitA.Id, (role.Id, false));
        ApprovalRequestDto opened = await OpenAsync(requester, await CreateDefinitionAsync(admin, role.Id));

        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/approvals/requests/{opened.Id}")).StatusCode);

        // Talep açıldıktan sonra departmana giren kişi hemen onaycıdır.
        await MoveAsync(admin, s.MemberMembershipId, s.UnitA.Id);
        Assert.True((await GetAsync<ApprovalRequestDto>(member, $"/api/approvals/requests/{opened.Id}")).CanDecide);
        Assert.Single((await GetAsync<ApprovalRequestPageDto>(member, "/api/approvals/requests?view=waiting")).Items);

        // Departmandan çıkan onaycı olmaktan çıkar.
        await MoveAsync(admin, s.MemberMembershipId, s.UnitB.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/approvals/requests/{opened.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(member, opened)).StatusCode);
        Assert.Empty((await GetAsync<ApprovalRequestPageDto>(member, "/api/approvals/requests?view=waiting")).Items);
        Assert.False((await GetAsync<ApprovalRequestDto>(admin, $"/api/approvals/requests/{opened.Id}")).Steps[0].IsOrphaned);
        Assert.True((await GetAsync<ApprovalRequestDto>(other, $"/api/approvals/requests/{opened.Id}")).CanDecide);
    }

    [Fact]
    public async Task Step_is_orphaned_or_rejected_only_when_nobody_holds_the_role()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        RoleDto role = await CreateRoleAsync(admin, Decider);
        ApprovalDefinitionDto definition = await CreateDefinitionAsync(admin, role.Id);

        // Rolün hiç etkin sahibi yokken talep açılmaz.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostOpenAsync(requester, definition)).StatusCode);

        // Yalnız talep sahibi devralmışsa dört göz sağlanamaz.
        await MoveAsync(admin, await factory.GetMembershipIdAsync(s.Requester.Id, s.Tenant.Id), s.UnitB.Id);
        await SetUnitRolesAsync(admin, s.UnitB.Id, (role.Id, false));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostOpenAsync(requester, definition)).StatusCode);

        await MoveAsync(admin, s.MemberMembershipId, s.UnitA.Id);
        await SetUnitRolesAsync(admin, s.UnitA.Id, (role.Id, false));
        await SetUnitRolesAsync(admin, s.UnitB.Id);
        ApprovalRequestDto opened = await OpenAsync(requester, definition);
        Assert.Equal(0, (await GetAsync<ApprovalOverviewDto>(admin, "/api/approvals/overview")).Orphaned);

        await SetUnitRolesAsync(admin, s.UnitA.Id);
        Assert.Equal(1, (await GetAsync<ApprovalOverviewDto>(admin, "/api/approvals/overview")).Orphaned);
        Assert.True((await GetAsync<ApprovalRequestDto>(admin, $"/api/approvals/requests/{opened.Id}")).Steps[0].IsOrphaned);
    }

    [Fact]
    public async Task Escalation_reaches_the_inherited_holders_of_the_escalation_role()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient member = await LoginAsync(s.Member);
        RoleDto role = await CreateRoleAsync(admin, Decider);
        await MoveAsync(admin, s.MemberMembershipId, s.UnitA.Id);
        await SetUnitRolesAsync(admin, s.UnitA.Id, (role.Id, false));
        ApprovalDefinitionDto definition = await ReadAsync<ApprovalDefinitionDto>(await admin.PostAsJsonAsync(
            "/api/approvals/definitions", new SaveApprovalDefinitionRequest(
                "Süreli süreç", null, null, [new ApprovalStepDefinitionDto("Yönetici", 1, s.Other.Id, null, null, 24, null, role.Id)])), HttpStatusCode.Created);
        ApprovalRequestDto opened = await OpenAsync(requester, definition);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(member, opened)).StatusCode);

        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            DateTimeOffset past = DateTimeOffset.UtcNow.AddHours(-1);
            await db.ApprovalRequestSteps.Where(x => x.RequestId == opened.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.DueAt, past));
        }

        Assert.Equal(1, await factory.Services.GetRequiredService<ApprovalEscalationRunner>().RunTenantAsync(s.Tenant.Id, CancellationToken.None));
        Assert.Single((await GetAsync<NotificationPageDto>(member, "/api/notifications")).Items, n => n.Kind == "approval.overdue");
        ApprovalRequestDto seen = await GetAsync<ApprovalRequestDto>(member, $"/api/approvals/requests/{opened.Id}");
        Assert.Equal("Approved", (await ReadAsync<ApprovalRequestDto>(await DecideAsync(member, seen), HttpStatusCode.OK)).Status);
    }

    [Fact]
    public async Task Same_named_role_and_department_in_another_tenant_do_not_make_an_approver()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        using HttpClient requesterA = await LoginAsync(a.Requester);
        using HttpClient memberB = await LoginAsync(b.Member);
        RoleDto roleA = await CreateRoleAsync(adminA, Decider);
        RoleDto roleB = await CreateRoleAsync(adminB, Decider);
        Assert.Equal((roleA.Name, a.UnitA.Name), (roleB.Name, b.UnitA.Name));
        await MoveAsync(adminB, b.MemberMembershipId, b.UnitA.Id);
        await SetUnitRolesAsync(adminB, b.UnitA.Id, (roleB.Id, false));
        ApprovalDefinitionDto definition = await CreateDefinitionAsync(adminA, roleA.Id);

        // B'deki rol sahibi A'nın sürecine onaycı sayılmaz.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostOpenAsync(requesterA, definition)).StatusCode);

        await MoveAsync(adminA, a.MemberMembershipId, a.UnitA.Id);
        await SetUnitRolesAsync(adminA, a.UnitA.Id, (roleA.Id, false));
        ApprovalRequestDto opened = await OpenAsync(requesterA, definition);
        Assert.Equal(HttpStatusCode.NotFound, (await memberB.GetAsync($"/api/approvals/requests/{opened.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(memberB, opened)).StatusCode);
        Assert.Empty((await GetAsync<NotificationPageDto>(memberB, "/api/notifications")).Items);
    }

    [Fact]
    public async Task Non_inherited_role_disabled_and_support_memberships_are_not_approvers()
    {
        Setup s = await SetUpAsync();
        // Karar izni doğrudan verilir: 404, iznin değil onaycılığın olmadığını gösterir. Kapsam "kendi": geniş kapsam salt okunur gösterirdi (ADR-0084).
        await factory.CreateRoleAsync(s.Tenant.Id, Decider, Modulix.Core.Contracts.Authorization.RecordScope.Own, s.Member);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient member = await LoginAsync(s.Member);
        RoleDto role = await CreateRoleAsync(admin, Decider);
        ApprovalDefinitionDto definition = await CreateDefinitionAsync(admin, role.Id);
        await MoveAsync(admin, s.MemberMembershipId, s.ChildOfA.Id);
        await MoveAsync(admin, s.OtherMembershipId, s.UnitA.Id);
        await SetUnitRolesAsync(admin, s.UnitA.Id, (role.Id, false));
        ApprovalRequestDto opened = await OpenAsync(requester, definition);

        // Alt departmana uygulanmayan rol alt departman üyesini onaycı yapmaz.
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/approvals/requests/{opened.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(member, opened)).StatusCode);

        // Tek sahip destek üyeliğiyse ya da pasifse adım sahipsizdir ve yeni talep açılmaz.
        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.Id == s.OtherMembershipId)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.Status, MembershipStatus.Support));
        }

        Assert.True((await GetAsync<ApprovalRequestDto>(admin, $"/api/approvals/requests/{opened.Id}")).Steps[0].IsOrphaned);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostOpenAsync(requester, definition)).StatusCode);

        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.Id == s.OtherMembershipId)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.Status, MembershipStatus.Active));
        }

        await factory.DisableMembershipAsync(s.Other.Id, s.Tenant.Id);
        Assert.True((await GetAsync<ApprovalRequestDto>(admin, $"/api/approvals/requests/{opened.Id}")).Steps[0].IsOrphaned);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostOpenAsync(requester, definition)).StatusCode);
    }

    [Fact]
    public async Task Inherited_approver_still_needs_the_decide_permission_and_others_cannot_decide()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient member = await LoginAsync(s.Member);
        using HttpClient other = await LoginAsync(s.Other);
        RoleDto approverRole = await CreateRoleAsync(admin, []);
        await MoveAsync(admin, s.MemberMembershipId, s.UnitA.Id);
        await SetUnitRolesAsync(admin, s.UnitA.Id, (approverRole.Id, false));
        await factory.CreateRoleAsync(s.Tenant.Id, Decider, s.Other);
        ApprovalRequestDto opened = await OpenAsync(requester, await CreateDefinitionAsync(admin, approverRole.Id));

        // Onaycı rolde karar izni yok: 403. Karar izni olup rolü taşımayan: talep yok (404).
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(member, opened)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(other, opened)).StatusCode);
    }

    [Fact]
    public async Task Support_membership_is_not_a_role_approver()
    {
        Setup s = await SetUpAsync();
        // Onay izni "kendi" kapsamlı rolle verilir: görünürlük yalnızca onaycılıktan gelebilir (ADR-0084).
        Guid direct = (await factory.CreateRoleAsync(s.Tenant.Id, Decider, Modulix.Core.Contracts.Authorization.RecordScope.Own, s.Member)).Id;
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient member = await LoginAsync(s.Member);
        RoleDto inherited = await CreateRoleAsync(admin, []);
        await MoveAsync(admin, s.MemberMembershipId, s.UnitA.Id);
        await MoveAsync(admin, s.OtherMembershipId, s.UnitA.Id);
        await SetUnitRolesAsync(admin, s.UnitA.Id, (inherited.Id, false));
        await factory.CreateRoleAsync(s.Tenant.Id, Decider, s.Other);
        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            // Doğrudan rolün de ikinci bir etkin sahibi olsun ki talep açılabilsin.
            IRoleService roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            Guid admins = await factory.GetMembershipIdAsync(s.Admin.Id, s.Tenant.Id);
            IReadOnlyList<Guid> current = await roles.GetEffectiveRoleIdsAsync(admins, CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(admins, [.. current, direct], CancellationToken.None));
        }

        ApprovalRequestDto viaDirect = await OpenAsync(requester, await CreateDefinitionAsync(admin, direct));
        ApprovalRequestDto viaUnit = await OpenAsync(requester, await CreateDefinitionAsync(admin, inherited.Id));
        Assert.Equal(2, (await GetAsync<ApprovalRequestPageDto>(member, "/api/approvals/requests?view=waiting")).Items.Count);

        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.SupportAccessGrants.Add(new SupportAccessGrant(
                s.Tenant.Id, s.Member.Id, s.MemberMembershipId, "Test erişimi", DateTimeOffset.UtcNow, 60));
            await db.SaveChangesAsync();
            await db.Memberships.Where(m => m.Id == s.MemberMembershipId)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.Status, MembershipStatus.Support));
        }

        using HttpClient support = await LoginAsync(s.Member);
        Assert.Empty((await GetAsync<ApprovalRequestPageDto>(support, "/api/approvals/requests?view=waiting")).Items);
        Assert.Equal(0, (await GetAsync<ApprovalOverviewDto>(support, "/api/approvals/overview")).WaitingForMe);
        foreach (ApprovalRequestDto request in new[] { viaDirect, viaUnit })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await support.GetAsync($"/api/approvals/requests/{request.Id}")).StatusCode);
            Assert.False((await DecideAsync(support, request)).IsSuccessStatusCode);
            Assert.Equal("Pending", (await GetAsync<ApprovalRequestDto>(admin, $"/api/approvals/requests/{request.Id}")).Status);
        }
    }

    [Fact]
    public async Task System_role_assigned_to_a_department_or_team_does_not_make_an_approver()
    {
        Setup s = await SetUpAsync();
        await factory.CreateRoleAsync(s.Tenant.Id, Decider, Modulix.Core.Contracts.Authorization.RecordScope.Own, s.Member);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient member = await LoginAsync(s.Member);
        await MoveAsync(admin, s.MemberMembershipId, s.UnitA.Id);
        TeamDetailDto team = await ReadAsync<TeamDetailDto>(
            await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Onay ekibi", null)), HttpStatusCode.Created);
        await PutOkAsync(admin, $"/api/teams/{team.Id}/members", new SetTeamMembersRequest([s.MemberMembershipId]));
        TeamDto unitTeam = (await GetAsync<List<TeamDto>>(admin, "/api/teams")).Single(t => t.BusinessUnitId == s.UnitA.Id);

        Guid systemRole;
        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            // Arayüz sistem rolünü departmana ve ekibe atamaz; bozuk veri doğrudan yazılır.
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            systemRole = (await db.Roles.SingleAsync(r => r.IsSystem)).Id;
            db.BusinessUnitRoles.Add(new BusinessUnitRole(s.UnitA.Id, systemRole, true));
            db.TeamRoles.Add(new TeamRole(team.Id, systemRole));
            db.TeamRoles.Add(new TeamRole(unitTeam.Id, systemRole));
            await db.SaveChangesAsync();
        }

        ApprovalRequestDto opened = await OpenAsync(requester, await CreateDefinitionAsync(admin, systemRole));

        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/approvals/requests/{opened.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(member, opened)).StatusCode);
        Assert.Empty((await GetAsync<ApprovalRequestPageDto>(member, "/api/approvals/requests?view=waiting")).Items);
        Assert.Empty((await GetAsync<NotificationPageDto>(member, "/api/notifications")).Items);
    }

    [Fact]
    public async Task Role_holder_resolver_filters_memberships_by_tenant()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        Guid roleB = (await factory.CreateRoleAsync(b.Tenant.Id, Decider, b.Member)).Id;

        // Üyelikler platform tablosudur (RLS dışı): B'nin atamaları görünürken A'nın kimliğiyle sorulunca yalnız TenantId süzgeci korur.
        Assert.Contains(b.Member.Id, await HoldersAsync(b.Tenant.Id, b.Tenant.Id, roleB));
        Assert.Empty(await HoldersAsync(b.Tenant.Id, a.Tenant.Id, roleB));
    }

    // Çözümleyici Infrastructure'a özeldir; test onu yansımayla çağırır.
    private async Task<List<Guid>> HoldersAsync(Guid scopeTenantId, Guid askedTenantId, Guid roleId)
    {
        using IServiceScope scope = factory.OpenScope(scopeTenantId);
        Type type = typeof(ApprovalEscalationRunner).Assembly.GetType("Modulix.Infrastructure.Authorization.MembershipPermissions", throwOnError: true)!;
        object resolver = scope.ServiceProvider.GetRequiredService(type);
        Task<ILookup<Guid, Guid>> task = (Task<ILookup<Guid, Guid>>)type.GetMethod("GetActiveRoleHolderUserIdsAsync")!
            .Invoke(resolver, [askedTenantId, new List<Guid> { roleId }, CancellationToken.None])!;
        return [.. (await task)[roleId]];
    }

    private async Task<Setup> SetUpAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        ModulixUser requester = await factory.CreateUserAsync(tenant);
        ModulixUser member = await factory.CreateUserAsync(tenant);
        ModulixUser other = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(tenant.Id, Requester, requester);

        using HttpClient client = await LoginAsync(admin);
        BusinessUnitDto root = (await GetAsync<List<BusinessUnitDto>>(client, "/api/business-units")).Single(u => u.ParentId is null);
        BusinessUnitDto unitA = await CreateUnitAsync(client, root.Id, "A Bayisi");
        BusinessUnitDto childOfA = await CreateUnitAsync(client, unitA.Id, "A Alt");
        BusinessUnitDto unitB = await CreateUnitAsync(client, root.Id, "B Bayisi");
        return new Setup(
            tenant, admin, requester, member, other,
            await factory.GetMembershipIdAsync(member.Id, tenant.Id), await factory.GetMembershipIdAsync(other.Id, tenant.Id),
            unitA, childOfA, unitB);
    }

    private static async Task<BusinessUnitDto> CreateUnitAsync(HttpClient client, Guid parentId, string name) =>
        (await ReadAsync<BusinessUnitDetailDto>(await client.PostAsJsonAsync(
            "/api/business-units", new CreateBusinessUnitRequest(parentId, name, null, BusinessUnitKindLabels.Dealer)), HttpStatusCode.Created)).Unit;

    private static async Task<RoleDto> CreateRoleAsync(HttpClient client, string[] permissions) =>
        await ReadAsync<RoleDto>(await client.PostAsJsonAsync(
            "/api/roles", new SaveRoleRequest("Onaycı rol", permissions, SharedScope.Own, RoleAssignLevel.All)), HttpStatusCode.Created);

    private static async Task MoveAsync(HttpClient client, Guid membershipId, Guid unitId)
    {
        HttpResponseMessage response = await client.PutAsJsonAsync(
            $"/api/users/{membershipId}/business-unit", new SetMembershipBusinessUnitRequest(unitId));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static Task SetUnitRolesAsync(HttpClient client, Guid unitId, params (Guid RoleId, bool Inherit)[] roles) =>
        PutOkAsync(client, $"/api/business-units/{unitId}/roles", new SetBusinessUnitRolesRequest([.. roles.Select(r => new BusinessUnitRoleItem(r.RoleId, r.Inherit))]));

    private static async Task PutOkAsync<T>(HttpClient client, string url, T body)
    {
        HttpResponseMessage response = await client.PutAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<ApprovalDefinitionDto> CreateDefinitionAsync(HttpClient admin, Guid roleId) =>
        await ReadAsync<ApprovalDefinitionDto>(await admin.PostAsJsonAsync("/api/approvals/definitions", new SaveApprovalDefinitionRequest(
            $"Masraf {Guid.NewGuid():N}"[..20], null, null, [new ApprovalStepDefinitionDto("Onay", 1, null, roleId, null, null)])), HttpStatusCode.Created);

    private static Task<HttpResponseMessage> PostOpenAsync(HttpClient client, ApprovalDefinitionDto definition) =>
        client.PostAsJsonAsync("/api/approvals/requests", new OpenApprovalRequest(definition.Id, "Raf alımı", null, null, null));

    private static async Task<ApprovalRequestDto> OpenAsync(HttpClient client, ApprovalDefinitionDto definition) =>
        await ReadAsync<ApprovalRequestDto>(await PostOpenAsync(client, definition), HttpStatusCode.Created);

    private static Task<HttpResponseMessage> DecideAsync(HttpClient client, ApprovalRequestDto request) =>
        client.PostAsJsonAsync($"/api/approvals/requests/{request.Id}/approve", new DecideApprovalRequest(null, request.Version));

    private async Task<int> EmailCountAsync(Setup s, Guid requestId)
    {
        using IServiceScope scope = factory.OpenScope(s.Tenant.Id);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.EmailMessages.CountAsync(m => m.Reference == $"core.approval:{requestId}");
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

    private sealed record Setup(
        Tenant Tenant,
        ModulixUser Admin,
        ModulixUser Requester,
        ModulixUser Member,
        ModulixUser Other,
        Guid MemberMembershipId,
        Guid OtherMembershipId,
        BusinessUnitDto UnitA,
        BusinessUnitDto ChildOfA,
        BusinessUnitDto UnitB);
}
