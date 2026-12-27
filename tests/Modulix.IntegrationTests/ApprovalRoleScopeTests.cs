using System.Data.SqlTypes;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Access;
using Modulix.Shared.Approvals;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Notifications;
using Modulix.Shared.Settings;
using Modulix.Shared.Users;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;
using SharedScope = Modulix.Shared.Access.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Onay talebinin kayıt kapsamı (ADR-0084): karar verme ya da onay yönetimi izni içeren rollerin okuma kapsamı talebi görünür kılar, karar hakkı vermez.
/// Mutlu yol, hata, tenant izolasyonu ve yetki.
/// </summary>
public class ApprovalRoleScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Opportunity = "crm.opportunity";
    private const string RequestType = "core.approval-request";

    private static readonly string[] Request = [CoreModule.Permissions.RequestApprovals];
    private static readonly string[] Decide = [CoreModule.Permissions.RequestApprovals, CoreModule.Permissions.DecideApprovals];
    private static readonly string[] Sales =
    [
        CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.CompaniesWrite,
        CrmModule.Permissions.OpportunitiesRead, CrmModule.Permissions.OpportunitiesWrite, CrmModule.Permissions.OpportunityAmountsRead,
        CoreModule.Permissions.RequestApprovals,
    ];

    [Fact]
    public async Task Team_scope_shows_a_teammates_request_read_only()
    {
        Setup s = await SetUpAsync();
        await factory.CreateRoleAsync(s.Tenant.Id, Decide, Scope.Team, s.Viewer);
        await JoinTeamAsync(s, s.Requester, s.Viewer);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient outsider = await LoginAsync(s.Outsider);
        using HttpClient viewer = await LoginAsync(s.Viewer);
        ApprovalDefinitionDto definition = await CreateDefinitionAsync(s);
        ApprovalRequestDto mate = await OpenAsync(requester, definition);
        ApprovalRequestDto other = await OpenAsync(outsider, definition);

        Assert.Equal(mate.Id, Assert.Single(await ListAsync(viewer, "all")).Id);
        ApprovalRequestDto seen = await GetAsync<ApprovalRequestDto>(viewer, $"/api/approvals/requests/{mate.Id}");
        Assert.False(seen.CanDecide);
        Assert.False(seen.CanWithdraw);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/approvals/requests/{other.Id}")).StatusCode);

        // Kapsamla görmek karar hakkı vermez.
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.PostAsJsonAsync(
            $"/api/approvals/requests/{mate.Id}/approve", new DecideApprovalRequest(null, seen.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.PostAsJsonAsync(
            $"/api/approvals/requests/{mate.Id}/reject", new DecideApprovalRequest("Gerekçe", seen.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.PostAsJsonAsync($"/api/approvals/requests/{mate.Id}/withdraw", new { })).StatusCode);
        Assert.Equal("Pending", (await GetAsync<ApprovalRequestDto>(requester, $"/api/approvals/requests/{mate.Id}")).Status);

        // Sayaçlar, "bekleyenlerim" ve "taleplerim" kapsamla gelenleri saymaz.
        Assert.Empty(await ListAsync(viewer, "waiting"));
        Assert.Empty(await ListAsync(viewer, "mine"));
        ApprovalOverviewDto overview = await GetAsync<ApprovalOverviewDto>(viewer, "/api/approvals/overview");
        Assert.Equal(0, overview.WaitingForMe);
        Assert.Equal(0, overview.MyOpen);
        Assert.Empty(overview.OpenByProcess);
    }

    [Fact]
    public async Task All_scope_shows_every_request_and_own_scope_only_participation()
    {
        Setup s = await SetUpAsync();
        await factory.CreateRoleAsync(s.Tenant.Id, Decide, Scope.All, s.Viewer);
        await factory.CreateRoleAsync(s.Tenant.Id, Decide, Scope.Own, s.Other);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient outsider = await LoginAsync(s.Outsider);
        using HttpClient viewer = await LoginAsync(s.Viewer);
        using HttpClient own = await LoginAsync(s.Other);
        ApprovalDefinitionDto definition = await CreateDefinitionAsync(s);
        ApprovalRequestDto first = await OpenAsync(requester, definition);
        await OpenAsync(outsider, definition);
        ApprovalRequestDto mine = await OpenAsync(own, definition);

        Assert.Equal(3, (await ListAsync(viewer, "all")).Count);
        Assert.Equal(mine.Id, Assert.Single(await ListAsync(own, "all")).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/approvals/requests/{first.Id}")).StatusCode);
    }

    [Fact]
    public async Task Request_only_role_with_all_scope_does_not_show_others_requests()
    {
        Setup s = await SetUpAsync();
        await factory.CreateRoleAsync(s.Tenant.Id, Request, Scope.All, s.Viewer);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient viewer = await LoginAsync(s.Viewer);
        ApprovalRequestDto opened = await OpenAsync(requester, await CreateDefinitionAsync(s));

        Assert.Empty(await ListAsync(viewer, "all"));
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/approvals/requests/{opened.Id}")).StatusCode);
    }

    [Fact]
    public async Task Role_without_approval_permission_does_not_open_requests()
    {
        Setup s = await SetUpAsync();
        Guid approvalRole = (await factory.CreateRoleAsync(s.Tenant.Id, Decide, Scope.Own)).Id;
        Guid wideRole = (await factory.CreateRoleAsync(s.Tenant.Id, [CrmModule.Permissions.CompaniesRead], Scope.All)).Id;
        await SetRolesAsync(s, s.Viewer, approvalRole, wideRole);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient viewer = await LoginAsync(s.Viewer);
        ApprovalRequestDto opened = await OpenAsync(requester, await CreateDefinitionAsync(s));

        Assert.Empty(await ListAsync(viewer, "all"));
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/approvals/requests/{opened.Id}")).StatusCode);

        // Hiç onay izni yoksa uçlar bugünkü gibi kapalıdır.
        await SetRolesAsync(s, s.Viewer, wideRole);
        using HttpClient again = await LoginAsync(s.Viewer);
        Assert.Equal(HttpStatusCode.Forbidden, (await again.GetAsync("/api/approvals/requests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await again.GetAsync($"/api/approvals/requests/{opened.Id}")).StatusCode);
    }

    [Fact]
    public async Task Record_type_override_narrows_or_widens_the_request_scope()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        List<RoleScopeTypeDto> types = await GetAsync<List<RoleScopeTypeDto>>(admin, "/api/roles/scope-types");
        Assert.Contains(types, t => t.EntityKey == RequestType);

        RoleDto narrowed = await CreateRoleWithOverrideAsync(admin, SharedScope.All, SharedScope.Own);
        RoleDto widened = await CreateRoleWithOverrideAsync(admin, SharedScope.Own, SharedScope.All);
        await SetRolesAsync(s, s.Viewer, narrowed.Id);
        await SetRolesAsync(s, s.Other, widened.Id);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient viewer = await LoginAsync(s.Viewer);
        using HttpClient other = await LoginAsync(s.Other);
        ApprovalRequestDto opened = await OpenAsync(requester, await CreateDefinitionAsync(s));

        Assert.Empty(await ListAsync(viewer, "all"));
        Assert.Equal(opened.Id, Assert.Single(await ListAsync(other, "all")).Id);
    }

    [Fact]
    public async Task Manager_hierarchy_widens_the_request_scope()
    {
        Setup s = await SetUpAsync();
        await factory.CreateRoleAsync(s.Tenant.Id, Decide, Scope.Own, s.Viewer);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        ApprovalRequestDto opened = await OpenAsync(requester, await CreateDefinitionAsync(s));
        using (HttpClient before = await LoginAsync(s.Viewer))
        {
            Assert.Empty(await ListAsync(before, "all"));
        }

        SettingDto setting = (await GetAsync<SettingsResponse>(admin, "/api/settings")).Settings.Single(x => x.Key == CoreModule.SettingKeys.HierarchyMode);
        HttpResponseMessage saved = await admin.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [CoreModule.SettingKeys.HierarchyMode] = new("manager", setting.Version) }));
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        HttpResponseMessage assigned = await admin.PutAsJsonAsync(
            $"/api/users/{await factory.GetMembershipIdAsync(s.Requester.Id, s.Tenant.Id)}/manager",
            new SetManagerRequest(await factory.GetMembershipIdAsync(s.Viewer.Id, s.Tenant.Id)));
        Assert.True(assigned.IsSuccessStatusCode, await assigned.Content.ReadAsStringAsync());

        using HttpClient viewer = await LoginAsync(s.Viewer);
        Assert.Equal(opened.Id, Assert.Single(await ListAsync(viewer, "all")).Id);
        Assert.False((await GetAsync<ApprovalRequestDto>(viewer, $"/api/approvals/requests/{opened.Id}")).CanDecide);
    }

    [Fact]
    public async Task Scope_only_viewer_without_record_access_gets_no_record_name_or_amount()
    {
        Setup s = await SetUpAsync();
        await factory.CreateRoleAsync(s.Tenant.Id, Sales, Scope.All, s.Requester);
        await factory.CreateRoleAsync(s.Tenant.Id, Decide, Scope.All, s.Viewer);
        await factory.CreateRoleAsync(s.Tenant.Id, [.. Sales, CoreModule.Permissions.DecideApprovals], Scope.All, s.Other);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient viewer = await LoginAsync(s.Viewer);
        using HttpClient reader = await LoginAsync(s.Other);
        ApprovalDefinitionDto process = await ReadAsync<ApprovalDefinitionDto>(await admin.PostAsJsonAsync(
            "/api/approvals/definitions", new SaveApprovalDefinitionRequest(
                "Fırsat onayı", null, "TRY", [new ApprovalStepDefinitionDto("Onay", 1, s.Approver.Id, null, null, null)], null, Opportunity)),
            HttpStatusCode.Created);
        CompanyDto company = await ReadAsync<CompanyDto>(
            await requester.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Deneme Müşterisi")), HttpStatusCode.Created);
        OpportunityDto opportunity = await ReadAsync<OpportunityDto>(await requester.PostAsJsonAsync(
            "/api/crm/opportunities", new SaveOpportunityRequest("Gizli depo projesi", company.Id, Amount: 250_000m)), HttpStatusCode.Created);
        ApprovalRequestDto opened = await ReadAsync<ApprovalRequestDto>(await requester.PostAsJsonAsync(
            "/api/approvals/requests", new OpenApprovalRequest(process.Id, null, null, null, null, opportunity.Id)), HttpStatusCode.Created);
        Assert.Equal("Gizli depo projesi", opened.Title);

        foreach (ApprovalRequestDto masked in new[]
                 {
                     await GetAsync<ApprovalRequestDto>(viewer, $"/api/approvals/requests/{opened.Id}"),
                     Assert.Single(await ListAsync(viewer, "all")),
                 })
        {
            Assert.Equal("Fırsat onayı", masked.Title);
            Assert.Null(masked.TargetLabel);
            Assert.Null(masked.TargetRecordId);
            Assert.Null(masked.TargetLink);
            Assert.Null(masked.Amount);
            Assert.Null(masked.Currency);
        }

        // Arama da kayıt adını açığa çıkarmaz.
        Assert.Empty((await GetAsync<ApprovalRequestPageDto>(viewer, "/api/approvals/requests?view=all&search=Gizli")).Items);

        // Kaydı okuyabilen kapsam izleyicisi ve onaycı tam görür.
        ApprovalRequestDto full = await GetAsync<ApprovalRequestDto>(reader, $"/api/approvals/requests/{opened.Id}");
        Assert.Equal(("Gizli depo projesi", 250_000m, opportunity.Id), (full.TargetLabel, full.Amount, full.TargetRecordId!.Value));
        using HttpClient approver = await LoginAsync(s.Approver);
        Assert.Single((await GetAsync<ApprovalRequestPageDto>(approver, "/api/approvals/requests?view=all&search=Gizli")).Items);
        // Bilinen sınır: arama sorgu seviyesindedir; kapsamla gören, kaydı okuyabilse de kayıt adından dolan başlıkta arayamaz.
        Assert.Empty((await GetAsync<ApprovalRequestPageDto>(reader, "/api/approvals/requests?view=all&search=Gizli")).Items);
        Assert.Equal(250_000m, (await GetAsync<ApprovalRequestDto>(approver, $"/api/approvals/requests/{opened.Id}")).Amount);
    }

    [Fact]
    public async Task Scope_only_viewer_without_the_amount_permission_sees_the_name_but_not_the_amount()
    {
        Setup s = await SetUpAsync();
        await factory.CreateRoleAsync(s.Tenant.Id, Sales, Scope.All, s.Requester);
        string[] noAmounts = [.. Sales.Where(p => p != CrmModule.Permissions.OpportunityAmountsRead), CoreModule.Permissions.DecideApprovals];
        await factory.CreateRoleAsync(s.Tenant.Id, noAmounts, Scope.All, s.Viewer);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient viewer = await LoginAsync(s.Viewer);
        ApprovalDefinitionDto process = await ReadAsync<ApprovalDefinitionDto>(await admin.PostAsJsonAsync(
            "/api/approvals/definitions", new SaveApprovalDefinitionRequest(
                "Fırsat onayı", null, "TRY", [new ApprovalStepDefinitionDto("Onay", 1, s.Approver.Id, null, null, null)], null, Opportunity)),
            HttpStatusCode.Created);
        CompanyDto company = await ReadAsync<CompanyDto>(
            await requester.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Deneme Müşterisi")), HttpStatusCode.Created);
        OpportunityDto opportunity = await ReadAsync<OpportunityDto>(await requester.PostAsJsonAsync(
            "/api/crm/opportunities", new SaveOpportunityRequest("Depo projesi", company.Id, Amount: 90_000m)), HttpStatusCode.Created);
        ApprovalRequestDto opened = await ReadAsync<ApprovalRequestDto>(await requester.PostAsJsonAsync(
            "/api/approvals/requests", new OpenApprovalRequest(process.Id, null, null, null, null, opportunity.Id)), HttpStatusCode.Created);

        ApprovalRequestDto seen = await GetAsync<ApprovalRequestDto>(viewer, $"/api/approvals/requests/{opened.Id}");
        Assert.Equal("Depo projesi", seen.TargetLabel);
        Assert.Null(seen.Amount);
        Assert.Null(seen.Currency);
    }

    [Fact]
    public async Task Another_tenants_requests_stay_invisible()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        await factory.CreateRoleAsync(b.Tenant.Id, Decide, Scope.All, b.Viewer);
        using HttpClient requesterA = await LoginAsync(a.Requester);
        using HttpClient viewerB = await LoginAsync(b.Viewer);
        ApprovalRequestDto opened = await OpenAsync(requesterA, await CreateDefinitionAsync(a));

        Assert.Empty(await ListAsync(viewerB, "all"));
        Assert.Equal(HttpStatusCode.NotFound, (await viewerB.GetAsync($"/api/approvals/requests/{opened.Id}")).StatusCode);
    }

    [Fact]
    public async Task Reassign_needs_the_requester_inside_the_managers_scope()
    {
        Setup s = await SetUpAsync();
        string[] manage = [CoreModule.Permissions.ManageApprovals];
        await factory.CreateRoleAsync(s.Tenant.Id, manage, Scope.Own, s.Viewer);
        await factory.CreateRoleAsync(s.Tenant.Id, manage, Scope.All, s.Other);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient narrow = await LoginAsync(s.Viewer);
        using HttpClient wide = await LoginAsync(s.Other);
        ApprovalRequestDto opened = await OpenAsync(requester, await CreateDefinitionAsync(s));

        // Yönetici izni hepsini göstermeye devam eder; yeniden atama ayrıca kapsam ister.
        ApprovalRequestDto seen = await GetAsync<ApprovalRequestDto>(narrow, $"/api/approvals/requests/{opened.Id}");
        ReassignApprovalStepRequest reassign = new(seen.Steps[0].Id, s.Outsider.Id, null, seen.Version);

        // Ayrıntıdaki CanReassign bayrağı yazma kararıyla aynıdır; yönetim izni olmayan talep sahibinde kapalıdır.
        Assert.False(seen.CanReassign);
        Assert.True((await GetAsync<ApprovalRequestDto>(wide, $"/api/approvals/requests/{opened.Id}")).CanReassign);
        Assert.False((await GetAsync<ApprovalRequestDto>(requester, $"/api/approvals/requests/{opened.Id}")).CanReassign);
        Assert.Equal(HttpStatusCode.Forbidden, (await narrow.PostAsJsonAsync($"/api/approvals/requests/{opened.Id}/reassign", reassign)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await wide.PostAsJsonAsync($"/api/approvals/requests/{opened.Id}/reassign", reassign)).StatusCode);
    }

    [Fact]
    public async Task Sorting_does_not_reveal_hidden_amounts_or_record_names()
    {
        Setup s = await SetUpAsync();
        await factory.CreateRoleAsync(s.Tenant.Id, Sales, Scope.All, s.Requester);
        await factory.CreateRoleAsync(s.Tenant.Id, Decide, Scope.All, s.Viewer);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient viewer = await LoginAsync(s.Viewer);
        CompanyDto company = await ReadAsync<CompanyDto>(
            await requester.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Deneme Müşterisi")), HttpStatusCode.Created);

        // Süreç adı sırası (B < Y) kayıt adı sırasının (Alfa < Zeta) tersidir.
        ApprovalRequestDto low = await OpenForOpportunityAsync(s, admin, requester, company, "B süreci", "Zeta projesi", 100m);
        ApprovalRequestDto high = await OpenForOpportunityAsync(s, admin, requester, company, "Y süreci", "Alfa projesi", 900m);
        ApprovalDefinitionDto plain = await ReadAsync<ApprovalDefinitionDto>(await admin.PostAsJsonAsync(
            "/api/approvals/definitions", new SaveApprovalDefinitionRequest(
                "Genel süreç", null, "TRY", [new ApprovalStepDefinitionDto("Onay", 1, s.Approver.Id, null, null, null)])),
            HttpStatusCode.Created);
        ApprovalRequestDto own = await ReadAsync<ApprovalRequestDto>(await viewer.PostAsJsonAsync(
            "/api/approvals/requests", new OpenApprovalRequest(plain.Id, "M talebi", null, 500m, "TRY")), HttpStatusCode.Created);

        // Nötr anahtar: gizli talepler iki yönde de Id sırasındadır (SQL Server uniqueidentifier sırası).
        Guid[] hidden = [.. new[] { low.Id, high.Id }.OrderBy(id => new SqlGuid(id))];
        IReadOnlyList<ApprovalRequestDto> ascending = await SortedAsync(viewer, "amount");
        IReadOnlyList<ApprovalRequestDto> descending = await SortedAsync(viewer, "-amount");
        Assert.Equal([hidden[0], hidden[1], own.Id], ascending.Select(r => r.Id));
        Assert.Equal([own.Id, hidden[0], hidden[1]], descending.Select(r => r.Id));
        Assert.All(ascending.Concat(descending).Where(r => r.Id != own.Id), r => Assert.Null(r.Amount));
        Assert.All(ascending.Concat(descending).Where(r => r.Id == own.Id), r => Assert.Equal(500m, r.Amount));

        // Başlık sıralaması gizli taleplerde süreç adına göredir.
        Assert.Equal([low.Id, own.Id, high.Id], (await SortedAsync(viewer, "title")).Select(r => r.Id));
        Assert.Equal([high.Id, own.Id, low.Id], (await SortedAsync(viewer, "-title")).Select(r => r.Id));

        // Katılan (talep sahibi) gerçek tutar ve başlığa göre sıralar.
        Assert.Equal([low.Id, high.Id], (await SortedAsync(requester, "amount")).Select(r => r.Id));
        Assert.Equal([high.Id, low.Id], (await SortedAsync(requester, "-amount")).Select(r => r.Id));
        Assert.Equal([high.Id, low.Id], (await SortedAsync(requester, "title")).Select(r => r.Id));
        Assert.Equal([low.Id, high.Id], (await SortedAsync(requester, "-title")).Select(r => r.Id));
    }

    [Fact]
    public async Task Support_membership_with_manage_permission_still_sees_all_and_reassigns()
    {
        Setup s = await SetUpAsync();
        await factory.CreateRoleAsync(s.Tenant.Id, [CoreModule.Permissions.ManageApprovals], Scope.All, s.Viewer);
        using HttpClient requester = await LoginAsync(s.Requester);
        using HttpClient outsider = await LoginAsync(s.Outsider);
        ApprovalDefinitionDto definition = await CreateDefinitionAsync(s);
        ApprovalRequestDto first = await OpenAsync(requester, definition);
        ApprovalRequestDto second = await OpenAsync(outsider, definition);

        Guid membershipId = await factory.GetMembershipIdAsync(s.Viewer.Id, s.Tenant.Id);
        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.SupportAccessGrants.Add(new SupportAccessGrant(
                s.Tenant.Id, s.Viewer.Id, membershipId, "Test erişimi", DateTimeOffset.UtcNow, 60));
            await db.SaveChangesAsync();
            await db.Memberships.Where(m => m.Id == membershipId)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.Status, MembershipStatus.Support));
        }

        using HttpClient support = await LoginAsync(s.Viewer);
        Assert.Equal(
            new[] { first.Id, second.Id }.Order(),
            (await ListAsync(support, "all")).Select(r => r.Id).Order());
        ApprovalRequestDto seen = await GetAsync<ApprovalRequestDto>(support, $"/api/approvals/requests/{first.Id}");
        Assert.False(seen.CanDecide);
        ApprovalRequestDto reassigned = await ReadAsync<ApprovalRequestDto>(await support.PostAsJsonAsync(
            $"/api/approvals/requests/{first.Id}/reassign",
            new ReassignApprovalStepRequest(seen.Steps[0].Id, s.Outsider.Id, null, seen.Version)), HttpStatusCode.OK);
        Assert.Equal(s.Outsider.Id, reassigned.Steps[0].ApproverUserId);
    }

    private async Task<ApprovalRequestDto> OpenForOpportunityAsync(
        Setup s, HttpClient admin, HttpClient requester, CompanyDto company, string processName, string recordName, decimal amount)
    {
        ApprovalDefinitionDto process = await ReadAsync<ApprovalDefinitionDto>(await admin.PostAsJsonAsync(
            "/api/approvals/definitions", new SaveApprovalDefinitionRequest(
                processName, null, "TRY", [new ApprovalStepDefinitionDto("Onay", 1, s.Approver.Id, null, null, null)], null, Opportunity)),
            HttpStatusCode.Created);
        OpportunityDto opportunity = await ReadAsync<OpportunityDto>(await requester.PostAsJsonAsync(
            "/api/crm/opportunities", new SaveOpportunityRequest(recordName, company.Id, Amount: amount)), HttpStatusCode.Created);
        return await ReadAsync<ApprovalRequestDto>(await requester.PostAsJsonAsync(
            "/api/approvals/requests", new OpenApprovalRequest(process.Id, null, null, null, null, opportunity.Id)), HttpStatusCode.Created);
    }

    private static async Task<IReadOnlyList<ApprovalRequestDto>> SortedAsync(HttpClient client, string sort) =>
        (await GetAsync<ApprovalRequestPageDto>(client, $"/api/approvals/requests?view=all&sort={sort}")).Items;

    private async Task<Setup> SetUpAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        ModulixUser requester = await factory.CreateUserAsync(tenant);
        ModulixUser outsider = await factory.CreateUserAsync(tenant);
        ModulixUser viewer = await factory.CreateUserAsync(tenant);
        ModulixUser other = await factory.CreateUserAsync(tenant);
        ModulixUser approver = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(tenant.Id, Request, Scope.Own, requester, outsider);
        await factory.CreateRoleAsync(tenant.Id, Decide, Scope.Own, approver);
        return new Setup(tenant, admin, requester, outsider, viewer, other, approver);
    }

    private async Task SetRolesAsync(Setup s, ModulixUser user, params Guid[] roleIds)
    {
        using IServiceScope scope = factory.OpenScope(s.Tenant.Id);
        IRoleService roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
        Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(user.Id, s.Tenant.Id), roleIds, CancellationToken.None));
    }

    private async Task JoinTeamAsync(Setup s, params ModulixUser[] users)
    {
        using HttpClient admin = await LoginAsync(s.Admin);
        TeamDetailDto team = await ReadAsync<TeamDetailDto>(
            await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Satış ekibi", null)), HttpStatusCode.Created);
        List<Guid> members = [];
        foreach (ModulixUser user in users)
        {
            members.Add(await factory.GetMembershipIdAsync(user.Id, s.Tenant.Id));
        }

        HttpResponseMessage response = await admin.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest(members));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<RoleDto> CreateRoleWithOverrideAsync(HttpClient admin, SharedScope scope, SharedScope requestScope) =>
        await ReadAsync<RoleDto>(await admin.PostAsJsonAsync("/api/roles", new SaveRoleRequest(
            $"İstisna {Guid.NewGuid():N}"[..20], Decide, scope, RoleAssignLevel.All,
            ScopeOverrides: new Dictionary<string, SharedScope> { [RequestType] = requestScope })), HttpStatusCode.Created);

    private async Task<ApprovalDefinitionDto> CreateDefinitionAsync(Setup s)
    {
        using HttpClient admin = await LoginAsync(s.Admin);
        return await ReadAsync<ApprovalDefinitionDto>(await admin.PostAsJsonAsync("/api/approvals/definitions", new SaveApprovalDefinitionRequest(
            $"Masraf {Guid.NewGuid():N}"[..20], null, null, [new ApprovalStepDefinitionDto("Onay", 1, s.Approver.Id, null, null, null)])),
            HttpStatusCode.Created);
    }

    private static async Task<ApprovalRequestDto> OpenAsync(HttpClient client, ApprovalDefinitionDto definition) =>
        await ReadAsync<ApprovalRequestDto>(await client.PostAsJsonAsync(
            "/api/approvals/requests", new OpenApprovalRequest(definition.Id, "Raf alımı", null, null, null)), HttpStatusCode.Created);

    private static async Task<IReadOnlyList<ApprovalRequestDto>> ListAsync(HttpClient client, string view) =>
        (await GetAsync<ApprovalRequestPageDto>(client, $"/api/approvals/requests?view={view}")).Items;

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
        ModulixUser Outsider,
        ModulixUser Viewer,
        ModulixUser Other,
        ModulixUser Approver);
}
