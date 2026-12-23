using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Müşteri adayı atama kuralları: sahipsiz yeni aday (web formu) kurala göre satıcıya atanır; koşullar, sıra, dağıtım (sırayla / en az yük),
/// kapasite, etkin üye havuzu, elle uygulama ucu, yetki, tenant izolasyonu ve doğrulama.
/// </summary>
public class LeadAssignmentRuleTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Rules = "/api/crm/lead-assignment-rules";
    private const string Members = "/api/crm/lead-assignment-rule-members";
    private const string Teams = "/api/crm/lead-assignment-rule-teams";
    private const string Site = "https://site.test";

    private static readonly string[] AdminPermissions =
    [
        LeadsRead, LeadsCreate, LeadsUpdate, LeadsAssign, LeadFormsManage, AssignmentRulesRead, AssignmentRulesManage,
    ];

    [Fact]
    public async Task Ownerless_web_form_leads_are_assigned_in_turn_and_carry_the_assignment_trace()
    {
        Setup s = await SetUpAsync();
        LeadAssignmentRuleDto rule = await RuleAsync(s.Admin, new("Web adayları", Source: "WebForm"));
        await MemberAsync(s.Admin, rule.Id, s.Seller1.Id);
        await MemberAsync(s.Admin, rule.Id, s.Seller2.Id);

        Guid[] owners = new Guid[4];
        for (int i = 0; i < 4; i++)
        {
            LeadDto lead = await SubmitAsync(s, $"sira-{i}");
            owners[i] = lead.OwnerId!.Value;
            Assert.NotNull(lead.AssignedAt);
            Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id,
                "SELECT COUNT(*) FROM [crm].[Leads] WHERE [Id] = @id AND [AssignedByRuleId] = @r", ("@id", lead.Id), ("@r", rule.Id)));
        }

        Assert.Equal([s.Seller1.Id, s.Seller2.Id, s.Seller1.Id, s.Seller2.Id], owners);
    }

    [Fact]
    public async Task Conditions_decide_inactive_rules_are_skipped_and_the_first_matching_rule_wins()
    {
        Setup s = await SetUpAsync();
        LeadAssignmentRuleDto izmir = await RuleAsync(s.Admin, new("İzmir", Position: 1, City: "Izmir"));
        await MemberAsync(s.Admin, izmir.Id, s.Seller1.Id);
        LeadAssignmentRuleDto passive = await RuleAsync(s.Admin, new("Pasif", Position: 0, IsActive: false));
        await MemberAsync(s.Admin, passive.Id, s.Seller2.Id);

        // Şehri tutmayan aday sahipsiz kalır; pasif kural değerlendirilmez.
        LeadDto ankara = await SubmitAsync(s, "kosul-1", "Ankara");
        Assert.Null(ankara.OwnerId);

        // Şehir büyük-küçük harf duyarsız eşleşir.
        LeadDto match = await SubmitAsync(s, "kosul-2", "IZMIR");
        Assert.Equal(s.Seller1.Id, match.OwnerId);

        // İlk eşleşen (küçük sıra) kural kazanır.
        LeadAssignmentRuleDto first = await RuleAsync(s.Admin, new("Bursa birinci", Position: 0, City: "Bursa"));
        await MemberAsync(s.Admin, first.Id, s.Seller2.Id);
        LeadAssignmentRuleDto second = await RuleAsync(s.Admin, new("Bursa ikinci", Position: 5, City: "Bursa"));
        await MemberAsync(s.Admin, second.Id, s.Seller1.Id);
        Assert.Equal(s.Seller2.Id, (await SubmitAsync(s, "kosul-3", "Bursa")).OwnerId);
    }

    [Fact]
    public async Task A_lead_that_already_has_an_owner_is_not_reassigned()
    {
        Setup s = await SetUpAsync();
        LeadAssignmentRuleDto rule = await RuleAsync(s.Admin, new("Hepsi"));
        await MemberAsync(s.Admin, rule.Id, s.Seller1.Id);

        // Elle açılan aday açanın üzerindedir; kural dokunmaz.
        HttpResponseMessage created = await s.Admin.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest("Elle açıldı", LastName: "Yılmaz"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        LeadDto lead = (await created.Content.ReadFromJsonAsync<LeadDto>())!;
        Assert.Equal(s.AdminUser.Id, lead.OwnerId);
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Leads] WHERE [Id] = @id AND [AssignedByRuleId] IS NOT NULL", ("@id", lead.Id)));
    }

    [Fact]
    public async Task Least_loaded_distribution_skips_full_sellers_and_leaves_the_lead_unassigned_when_everyone_is_full()
    {
        Setup s = await SetUpAsync();
        LeadAssignmentRuleDto rule = await RuleAsync(s.Admin, new("Kapasiteli", Distribution: "LeastLoaded", MaxOpenLeads: 1));
        await MemberAsync(s.Admin, rule.Id, s.Seller1.Id);
        await MemberAsync(s.Admin, rule.Id, s.Seller2.Id);

        Assert.Equal(s.Seller1.Id, (await SubmitAsync(s, "yuk-1")).OwnerId);
        Assert.Equal(s.Seller2.Id, (await SubmitAsync(s, "yuk-2")).OwnerId);
        Assert.Null((await SubmitAsync(s, "yuk-3")).OwnerId);
    }

    [Fact]
    public async Task Support_and_disabled_members_are_never_assigned_and_a_non_member_cannot_join_the_pool()
    {
        Setup s = await SetUpAsync();
        ModulixUser support = await AddSellerAsync(s.Tenant);
        LeadAssignmentRuleDto rule = await RuleAsync(s.Admin, new("Havuz"));
        await MemberAsync(s.Admin, rule.Id, s.Seller1.Id);
        await MemberAsync(s.Admin, rule.Id, s.Seller2.Id);
        await MemberAsync(s.Admin, rule.Id, support.Id);

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == support.Id && m.TenantId == s.Tenant.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        await factory.DisableMembershipAsync(s.Seller1.Id, s.Tenant.Id);

        Assert.Equal(s.Seller2.Id, (await SubmitAsync(s, "uye-1")).OwnerId);
        Assert.Equal(s.Seller2.Id, (await SubmitAsync(s, "uye-2")).OwnerId);

        // Tenant üyesi olmayan kullanıcı havuza eklenemez.
        ModulixUser outsider = await factory.CreateUserAsync(await factory.CreateTenantAsync());
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await s.Admin.PostAsJsonAsync(Members, new SaveLeadAssignmentRuleMemberRequest(rule.Id, outsider.Id))).StatusCode);
    }

    [Fact]
    public async Task Apply_endpoint_assigns_only_ownerless_leads_once_and_requires_the_assign_permission()
    {
        Setup s = await SetUpAsync();
        LeadDto a = await SubmitAsync(s, "uyg-1");
        LeadDto b = await SubmitAsync(s, "uyg-2");
        Assert.Null(a.OwnerId);
        Assert.Null(b.OwnerId);
        HttpResponseMessage manual = await s.Admin.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest("Sahipli", LastName: "Y"));
        LeadDto owned = (await manual.Content.ReadFromJsonAsync<LeadDto>())!;

        LeadAssignmentRuleDto rule = await RuleAsync(s.Admin, new("Sonradan"));
        await MemberAsync(s.Admin, rule.Id, s.Seller1.Id);
        await MemberAsync(s.Admin, rule.Id, s.Seller2.Id);

        HttpResponseMessage first = await s.Admin.PostAsJsonAsync("/api/crm/leads/apply-assignment-rules", new ApplyLeadAssignmentRulesRequest([a.Id, b.Id, owned.Id]));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        ApplyLeadAssignmentRulesResult result = (await first.Content.ReadFromJsonAsync<ApplyLeadAssignmentRulesResult>())!;
        Assert.Equal((2, 1), (result.Assigned, result.Skipped));
        Assert.Equal(2, await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Leads] WHERE [AssignedByRuleId] = @r AND [AssignedAt] IS NOT NULL", ("@r", rule.Id)));
        Assert.Equal(s.AdminUser.Id, (await s.Admin.GetFromJsonAsync<LeadDto>($"/api/crm/leads/{owned.Id}"))!.OwnerId);

        // Boş gövde: sahipsiz kalmadığı için ikinci çağrı hiçbir şey atamaz.
        ApplyLeadAssignmentRulesResult second = (await (await s.Admin.PostAsJsonAsync("/api/crm/leads/apply-assignment-rules", new ApplyLeadAssignmentRulesRequest()))
            .Content.ReadFromJsonAsync<ApplyLeadAssignmentRulesResult>())!;
        Assert.Equal(0, second.Assigned);

        // Atama izni olmayan kullanıcı uygulayamaz.
        HttpClient reader = await LoginAsync(s.Seller1.Email!);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await reader.PostAsJsonAsync("/api/crm/leads/apply-assignment-rules", new ApplyLeadAssignmentRulesRequest())).StatusCode);
    }

    [Fact]
    public async Task Apply_endpoint_counts_ids_over_the_batch_limit_as_skipped_and_never_processes_them()
    {
        Setup s = await SetUpAsync();
        LeadDto real = await SubmitAsync(s, "sinir-1");
        LeadAssignmentRuleDto rule = await RuleAsync(s.Admin, new("Sınır"));
        await MemberAsync(s.Admin, rule.Id, s.Seller1.Id);

        // Gerçek aday sınırın dışında kalır (201. sıra): atanmaz, atlananlara sayılır; ilk 200 var olmayan kimlik de atlanır.
        List<Guid> ids = [.. Enumerable.Range(0, 200).Select(_ => Guid.NewGuid()), real.Id];
        HttpResponseMessage response = await s.Admin.PostAsJsonAsync("/api/crm/leads/apply-assignment-rules", new ApplyLeadAssignmentRulesRequest(ids));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        ApplyLeadAssignmentRulesResult result = (await response.Content.ReadFromJsonAsync<ApplyLeadAssignmentRulesResult>())!;
        Assert.Equal((0, 201), (result.Assigned, result.Skipped));
        Assert.Null((await s.Admin.GetFromJsonAsync<LeadDto>($"/api/crm/leads/{real.Id}"))!.OwnerId);
    }

    [Fact]
    public async Task Rule_permissions_are_enforced_and_the_assignment_trace_cannot_be_written_from_the_public_lead_endpoint()
    {
        Setup s = await SetUpAsync();
        LeadAssignmentRuleDto rule = await RuleAsync(s.Admin, new("Yetki"));

        ModulixUser reader = await AddSellerAsync(s.Tenant, [AssignmentRulesRead]);
        HttpClient readerClient = await LoginAsync(reader.Email!);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync(Rules)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync(Rules, new SaveLeadAssignmentRuleRequest("Yeni"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.DeleteAsync($"{Rules}/{rule.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await readerClient.PostAsJsonAsync(Members, new SaveLeadAssignmentRuleMemberRequest(rule.Id, s.Seller1.Id))).StatusCode);

        // Okuma izni de olmayan kullanıcı listeyi göremez.
        HttpClient nobody = await LoginAsync(s.Seller1.Email!);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync(Rules)).StatusCode);

        // Genel aday ucu atama izini yazmaz: sistem alanı yok sayılır.
        JsonObject body = new() { ["subject"] = "İz yazma", ["lastName"] = "Y", ["assignedByRuleId"] = rule.Id.ToString() };
        HttpResponseMessage created = await s.Admin.PostAsJsonAsync("/api/crm/leads", body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        LeadDto lead = (await created.Content.ReadFromJsonAsync<LeadDto>())!;
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Leads] WHERE [Id] = @id AND [AssignedByRuleId] IS NOT NULL", ("@id", lead.Id)));
    }

    [Fact]
    public async Task Tenants_cannot_see_change_or_use_each_others_rules_and_pool_members_must_belong_to_the_tenant()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        LeadAssignmentRuleDto ruleA = await RuleAsync(a.Admin, new("A kuralı"));
        await MemberAsync(a.Admin, ruleA.Id, a.Seller1.Id);

        Assert.Empty((await b.Admin.GetFromJsonAsync<CrmPage<LeadAssignmentRuleDto>>(Rules))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Rules}/{ruleA.Id}")).StatusCode);
        Assert.False((await b.Admin.PutAsJsonAsync($"{Rules}/{ruleA.Id}", new SaveLeadAssignmentRuleRequest("Ele geçirildi", Version: ruleA.Version))).IsSuccessStatusCode);
        Assert.False((await b.Admin.DeleteAsync($"{Rules}/{ruleA.Id}")).IsSuccessStatusCode);
        Assert.Equal("A kuralı", (await a.Admin.GetFromJsonAsync<LeadAssignmentRuleDto>($"{Rules}/{ruleA.Id}"))!.Name);

        // A'nın kuralı B'nin adayına uygulanmaz.
        Assert.Null((await SubmitAsync(b, "izo-1")).OwnerId);

        // B, A'nın kuralına ya da A'nın kullanıcısını kendi kuralına ekleyemez.
        Assert.NotEqual(HttpStatusCode.Created,
            (await b.Admin.PostAsJsonAsync(Members, new SaveLeadAssignmentRuleMemberRequest(ruleA.Id, b.Seller1.Id))).StatusCode);
        LeadAssignmentRuleDto ruleB = await RuleAsync(b.Admin, new("B kuralı"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await b.Admin.PostAsJsonAsync(Members, new SaveLeadAssignmentRuleMemberRequest(ruleB.Id, a.Seller1.Id))).StatusCode);
    }

    [Fact]
    public async Task Invalid_rules_and_members_are_rejected()
    {
        Setup s = await SetUpAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Admin.PostAsJsonAsync(Rules, new SaveLeadAssignmentRuleRequest(" "))).StatusCode);
        LeadAssignmentRuleDto rule = await RuleAsync(s.Admin, new("Tek ad"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Admin.PostAsJsonAsync(Rules, new SaveLeadAssignmentRuleRequest("Tek ad"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await s.Admin.PostAsJsonAsync(Rules, new SaveLeadAssignmentRuleRequest("Bozuk", Distribution: "Rastgele"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await s.Admin.PostAsJsonAsync(Rules, new SaveLeadAssignmentRuleRequest("Sınır", MaxOpenLeads: 0))).StatusCode);

        await MemberAsync(s.Admin, rule.Id, s.Seller1.Id);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await s.Admin.PostAsJsonAsync(Members, new SaveLeadAssignmentRuleMemberRequest(rule.Id, s.Seller1.Id))).StatusCode);
    }

    [Fact]
    public async Task Team_pool_follows_current_membership_counts_each_person_once_and_skips_inactive_members()
    {
        Setup s = await SetUpAsync();
        ModulixUser support = await AddSellerAsync(s.Tenant);
        ModulixUser disabled = await AddSellerAsync(s.Tenant);
        Guid teamId = await CreateTeamAsync(s, "Saha", s.Seller1, support, disabled);
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == support.Id && m.TenantId == s.Tenant.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        await factory.DisableMembershipAsync(disabled.Id, s.Tenant.Id);
        LeadAssignmentRuleDto rule = await RuleAsync(s.Admin, new("Ekip havuzu"));
        await TeamAsync(s.Admin, rule.Id, teamId);

        // Seçenekler yalnızca atanabilir (etkin) üyeleri sayar.
        List<LeadAssignmentTeamOptionDto> options = (await s.Admin.GetFromJsonAsync<List<LeadAssignmentTeamOptionDto>>($"{Teams}/options"))!;
        Assert.Equal(1, Assert.Single(options, o => o.Id == teamId).AssignableMemberCount);

        Assert.Equal(s.Seller1.Id, (await SubmitAsync(s, "ekip-1")).OwnerId);
        Assert.Equal(s.Seller1.Id, (await SubmitAsync(s, "ekip-2")).OwnerId);

        // Ekibe sonradan giren kişi kural değişmeden aday alır; doğrudan havuzda da olan kişi bir kez sayılır.
        await SetTeamMembersAsync(s, teamId, s.Seller1, s.Seller2);
        await MemberAsync(s.Admin, rule.Id, s.Seller1.Id);
        Guid?[] owners = [(await SubmitAsync(s, "ekip-3")).OwnerId, (await SubmitAsync(s, "ekip-4")).OwnerId, (await SubmitAsync(s, "ekip-5")).OwnerId];
        Assert.Equal([s.Seller2.Id, s.Seller1.Id, s.Seller2.Id], owners);

        // Ekipten çıkarılan almaz.
        await SetTeamMembersAsync(s, teamId, s.Seller1);
        Assert.Equal(s.Seller1.Id, (await SubmitAsync(s, "ekip-6")).OwnerId);
        Assert.Equal(s.Seller1.Id, (await SubmitAsync(s, "ekip-7")).OwnerId);
    }

    [Fact]
    public async Task Deleted_team_rows_are_ignored_and_the_next_rule_is_used()
    {
        Setup s = await SetUpAsync();
        Guid teamId = await CreateTeamAsync(s, "Geçici", s.Seller1);
        LeadAssignmentRuleDto first = await RuleAsync(s.Admin, new("Birinci", Position: 1));
        await TeamAsync(s.Admin, first.Id, teamId);
        LeadAssignmentRuleDto second = await RuleAsync(s.Admin, new("İkinci", Position: 2));
        await MemberAsync(s.Admin, second.Id, s.Seller2.Id);

        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<ITeamService>().DeleteAsync(teamId, CancellationToken.None));
        }

        Assert.Equal(s.Seller2.Id, (await SubmitAsync(s, "silinen-1")).OwnerId);

        // Silinmiş ekibin satırı kaldırılabilir; ekip satırlı kural silinebilir.
        LeadAssignmentRuleTeamDto row = Assert.Single((await s.Admin.GetFromJsonAsync<CrmPage<LeadAssignmentRuleTeamDto>>($"{Teams}?ruleId={first.Id}"))!.Items);
        Assert.Equal(HttpStatusCode.NoContent, (await s.Admin.DeleteAsync($"{Teams}/{row.Id}?version={row.Version}")).StatusCode);
        await TeamAsync(s.Admin, first.Id, await CreateTeamAsync(s, "Kalıcı", s.Seller1));
        Assert.Equal(HttpStatusCode.NoContent, (await s.Admin.DeleteAsync($"{Rules}/{first.Id}?version={first.Version}")).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[LeadAssignmentRuleTeams] WHERE [RuleId] = @r", ("@r", first.Id)));
    }

    [Fact]
    public async Task Department_foreign_and_duplicate_teams_and_rows_over_the_limit_are_rejected()
    {
        Setup s = await SetUpAsync();
        Setup other = await SetUpAsync();
        LeadAssignmentRuleDto rule = await RuleAsync(s.Admin, new("Sınırlar"));
        Guid department;
        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            // Kök departmanın varsayılan ekibi kiracıyla birlikte oluşur.
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            department = await db.Teams.Where(t => t.TenantId == s.Tenant.Id && t.BusinessUnitId != null).Select(t => t.Id).SingleAsync();
        }

        Guid foreign = await CreateTeamAsync(other, "Yabancı", other.Seller1);
        foreach (Guid invalid in new[] { department, foreign, Guid.NewGuid() })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await s.Admin.PostAsJsonAsync(Teams, new SaveLeadAssignmentRuleTeamRequest(rule.Id, invalid))).StatusCode);
        }

        Guid team = await CreateTeamAsync(s, "Geçerli");
        await TeamAsync(s.Admin, rule.Id, team);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await s.Admin.PostAsJsonAsync(Teams, new SaveLeadAssignmentRuleTeamRequest(rule.Id, team))).StatusCode);

        // 50 sınırı kullanıcı ve ekip satırlarının toplamınadır.
        await MemberAsync(s.Admin, rule.Id, s.Seller1.Id);
        for (int i = 0; i < 48; i++)
        {
            await TeamAsync(s.Admin, rule.Id, await CreateTeamAsync(s, $"Dolgu {i}"));
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await s.Admin.PostAsJsonAsync(Teams, new SaveLeadAssignmentRuleTeamRequest(rule.Id, await CreateTeamAsync(s, "Fazla")))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await s.Admin.PostAsJsonAsync(Members, new SaveLeadAssignmentRuleMemberRequest(rule.Id, s.Seller2.Id))).StatusCode);
    }

    [Fact]
    public async Task Team_rows_are_tenant_isolated_permission_protected_and_read_only_after_license_expiry()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        Guid teamA = await CreateTeamAsync(a, "A ekibi", a.Seller1);
        Guid teamB = await CreateTeamAsync(b, "B ekibi", b.Seller1);
        LeadAssignmentRuleDto ruleA = await RuleAsync(a.Admin, new("A ekip kuralı"));
        await TeamAsync(a.Admin, ruleA.Id, teamA);
        LeadAssignmentRuleTeamDto row = Assert.Single((await a.Admin.GetFromJsonAsync<CrmPage<LeadAssignmentRuleTeamDto>>(Teams))!.Items);

        Assert.Empty((await b.Admin.GetFromJsonAsync<CrmPage<LeadAssignmentRuleTeamDto>>(Teams))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Teams}/{row.Id}")).StatusCode);
        Assert.False((await b.Admin.DeleteAsync($"{Teams}/{row.Id}")).IsSuccessStatusCode);
        Assert.False((await b.Admin.PostAsJsonAsync(Teams, new SaveLeadAssignmentRuleTeamRequest(ruleA.Id, teamB))).IsSuccessStatusCode);
        Assert.DoesNotContain((await b.Admin.GetFromJsonAsync<List<LeadAssignmentTeamOptionDto>>($"{Teams}/options"))!, o => o.Id == teamA);

        ModulixUser reader = await AddSellerAsync(a.Tenant, [AssignmentRulesRead]);
        HttpClient readerClient = await LoginAsync(reader.Email!);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await readerClient.PostAsJsonAsync(Teams, new SaveLeadAssignmentRuleTeamRequest(ruleA.Id, teamA))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.DeleteAsync($"{Teams}/{row.Id}")).StatusCode);
        HttpClient nobody = await LoginAsync(a.Seller1.Email!);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync($"{Teams}/options")).StatusCode);

        using (IServiceScope scope = factory.OpenScope(a.Tenant.Id))
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().ModuleEntitlements
                .Where(e => e.TenantId == a.Tenant.Id && e.ModuleKey == CrmModule.ModuleKey)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.ValidUntil, DateTimeOffset.UtcNow.AddDays(-400)));
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await a.Admin.DeleteAsync($"{Teams}/{row.Id}?version={row.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await a.Admin.PostAsJsonAsync(Teams, new SaveLeadAssignmentRuleTeamRequest(ruleA.Id, teamA))).StatusCode);
        // Salt okunur: modül kapalı değildir, okuma sürer.
        Assert.Single((await a.Admin.GetFromJsonAsync<CrmPage<LeadAssignmentRuleTeamDto>>(Teams))!.Items);
    }

    [Fact]
    public async Task Team_rows_are_included_in_tenant_export_and_removed_by_tenant_delete()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        LeadAssignmentRuleDto ruleA = await RuleAsync(a.Admin, new("A dışa aktarım"));
        LeadAssignmentRuleDto ruleB = await RuleAsync(b.Admin, new("B dışa aktarım"));
        Guid teamA = await CreateTeamAsync(a, "A ekibi", a.Seller1);
        Guid teamB = await CreateTeamAsync(b, "B ekibi", b.Seller1);
        await TeamAsync(a.Admin, ruleA.Id, teamA);
        await TeamAsync(b.Admin, ruleB.Id, teamB);
        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        const string count = "SELECT COUNT(*) FROM [crm].[LeadAssignmentRuleTeams] WHERE [TenantId] = @t";

        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            TenantExportResult export = await transfer.ExportAsync(a.Tenant.Id, directory, CancellationToken.None);
            Assert.Contains(export.Tables, t => t is { Schema: "crm", Table: "LeadAssignmentRuleTeams", Rows: 1 });
            string json = await File.ReadAllTextAsync(Path.Combine(directory, "crm.LeadAssignmentRuleTeams.json"));
            Assert.Contains(teamA.ToString(), json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(teamB.ToString(), json, StringComparison.OrdinalIgnoreCase);

            TenantDeleteResult deleted = await transfer.DeleteAsync(a.Tenant.Id, CancellationToken.None);
            Assert.Contains(deleted.Tables, t => t is { Schema: "crm", Table: "LeadAssignmentRuleTeams" });
            Assert.Equal(0, await factory.ScalarAsync<int>(a.Tenant.Id, count, ("@t", a.Tenant.Id)));
            Assert.Equal(1, await factory.ScalarAsync<int>(b.Tenant.Id, count, ("@t", b.Tenant.Id)));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    // ---- Yardımcılar

    private static async Task TeamAsync(HttpClient client, Guid ruleId, Guid teamId)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Teams, new SaveLeadAssignmentRuleTeamRequest(ruleId, teamId));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private async Task<Guid> CreateTeamAsync(Setup s, string name, params ModulixUser[] users)
    {
        Guid teamId;
        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            teamId = (await scope.ServiceProvider.GetRequiredService<ITeamService>().CreateAsync(name, null, CancellationToken.None)).Id;
        }

        await SetTeamMembersAsync(s, teamId, users);
        return teamId;
    }

    private async Task SetTeamMembersAsync(Setup s, Guid teamId, params ModulixUser[] users)
    {
        List<Guid> memberships = [];
        foreach (ModulixUser user in users)
        {
            memberships.Add(await factory.GetMembershipIdAsync(user.Id, s.Tenant.Id));
        }

        using IServiceScope scope = factory.OpenScope(s.Tenant.Id);
        Assert.NotNull(await scope.ServiceProvider.GetRequiredService<ITeamService>().SetMembersAsync(teamId, memberships, CancellationToken.None));
    }

    private sealed record Setup(Core.Platform.Tenant Tenant, ModulixUser AdminUser, HttpClient Admin, LeadFormDto Form, ModulixUser Seller1, ModulixUser Seller2);

    private async Task<Setup> SetUpAsync()
    {
        Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, AdminPermissions, admin);
        ModulixUser seller1 = await AddSellerAsync(tenant);
        ModulixUser seller2 = await AddSellerAsync(tenant);
        HttpClient client = await LoginAsync(admin.Email!);

        HttpResponseMessage created = await client.PostAsJsonAsync("/api/crm/lead-forms", new SaveLeadFormRequest("İletişim formu", AllowedOrigins: Site));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return new Setup(tenant, admin, client, (await created.Content.ReadFromJsonAsync<LeadFormDto>())!, seller1, seller2);
    }

    private async Task<ModulixUser> AddSellerAsync(Core.Platform.Tenant tenant, string[]? permissions = null)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions ?? [LeadsRead], user);
        return user;
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        HttpClient client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private static async Task<LeadAssignmentRuleDto> RuleAsync(HttpClient client, SaveLeadAssignmentRuleRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Rules, request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<LeadAssignmentRuleDto>())!;
    }

    private static async Task MemberAsync(HttpClient client, Guid ruleId, Guid userId, int position = 0)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Members, new SaveLeadAssignmentRuleMemberRequest(ruleId, userId, position));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>Web formundan sahipsiz aday açar ve oluşan adayı (gönderim kimliğiyle) okur.</summary>
    private async Task<LeadDto> SubmitAsync(Setup s, string submissionId, string? city = null)
    {
        JsonObject body = new()
        {
            ["submissionId"] = $"sub-assign-{submissionId}",
            ["firstName"] = "Mehmet",
            ["lastName"] = "Kaya",
            ["email"] = $"{submissionId}@musteri.test",
            ["message"] = "Teklif istiyoruz.",
        };
        if (city is not null)
        {
            body["city"] = city;
        }

        HttpRequestMessage request = new(HttpMethod.Post, $"/api/public/lead-forms/{s.Tenant.Slug}/{s.Form.FormKey}") { Content = JsonContent.Create(body) };
        request.Headers.Add("Origin", Site);
        HttpResponseMessage response = await factory.CreateBrowserClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        CrmPage<LeadDto> page = (await s.Admin.GetFromJsonAsync<CrmPage<LeadDto>>(
            $"/api/crm/leads?submission={Uri.EscapeDataString($"web-form:{s.Form.FormKey}|sub-assign-{submissionId}")}"))!;
        return Assert.Single(page.Items);
    }
}
