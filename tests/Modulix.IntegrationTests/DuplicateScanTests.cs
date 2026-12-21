using System.Net;
using System.Net.Http.Json;
using System.Text;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Toplu mükerrer taraması uçları (ADR-0013 eki, PR-A2): tarama, grup sonucu, "mükerrer değil", CSV; yayınlı kural yokken 422, eşzamanlı tarama 409,
/// tenant izolasyonu, run/read yetkisi, dar kapsam, salt okunur lisans, taramanın kayıtları değiştirmemesi.
/// </summary>
public class DuplicateScanTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Scans = "/api/crm/duplicate-scans";
    private const string Dismissals = "/api/crm/duplicate-dismissals";

    private static readonly string[] AdminPermissions =
    [
        DuplicateRulesRead, DuplicateRulesManage, DuplicateScansRun, DuplicateScansRead, LeadsRead, LeadsCreate, LeadsUpdate,
    ];

    [Fact]
    public async Task A_scan_groups_duplicates_leaves_records_unchanged_and_exports_csv()
    {
        Setup s = await SetUpAsync();
        Guid a = await LeadAsync(s.Admin, "Aday A", "dup@x.test");
        Guid b = await LeadAsync(s.Admin, "Aday B", "dup@x.test");
        await LeadAsync(s.Admin, "Aday C", "tek@x.test");
        await PublishEmailRuleAsync(s.Admin);
        int before = await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Leads]");
        long versions = await factory.ScalarAsync<long>(s.Tenant.Id, "SELECT COALESCE(SUM(CAST([Version] AS bigint)),0) FROM [crm].[Leads]");

        DuplicateScanDto scan = await RunAsync(s.Admin);

        Assert.Equal("Completed", scan.Status);
        Assert.Equal(1, scan.GroupCount);
        DuplicateScanDetailDto detail = (await s.Admin.GetFromJsonAsync<DuplicateScanDetailDto>($"{Scans}/{scan.Id}"))!;
        DuplicateScanGroupDto group = Assert.Single(detail.Groups);
        Assert.Equal("Exact", group.Strength);
        Assert.Equal(new[] { a, b }.Order(), group.Members.Select(m => m.Id).Order());
        Assert.Contains(await ListAsync(s.Admin), x => x.Id == scan.Id);

        // Tarama kayıt değiştirmez.
        Assert.Equal(before, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Leads]"));
        Assert.Equal(versions, await factory.ScalarAsync<long>(s.Tenant.Id, "SELECT COALESCE(SUM(CAST([Version] AS bigint)),0) FROM [crm].[Leads]"));

        HttpResponseMessage csv = await s.Admin.GetAsync($"{Scans}/{scan.Id}/export.csv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        string text = Encoding.UTF8.GetString(await csv.Content.ReadAsByteArrayAsync());
        Assert.Contains("group,strength,rules,recordId,name", text);
        Assert.Contains(a.ToString(), text);
        Assert.Contains(b.ToString(), text);
    }

    [Fact]
    public async Task Without_a_published_rule_or_with_a_bad_type_the_scan_is_rejected_with_422()
    {
        Setup s = await SetUpAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Admin.PostAsJsonAsync(Scans, new RunDuplicateScanRequest("lead"))).StatusCode);
        await PublishEmailRuleAsync(s.Admin);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Admin.PostAsJsonAsync(Scans, new RunDuplicateScanRequest("order"))).StatusCode);
    }

    [Fact]
    public async Task A_second_scan_of_the_same_type_while_one_is_running_returns_409()
    {
        Setup s = await SetUpAsync();
        await PublishEmailRuleAsync(s.Admin);
        Guid membership = await factory.GetMembershipIdAsync(s.User.Id, s.Tenant.Id);
        await factory.ScalarAsync<int>(s.Tenant.Id, """
            INSERT INTO [crm].[DuplicateScans] ([Id],[EntityType],[Status],[StartedByMembershipId],[StartedAt],[ReadCount],[GroupCount],[IsPartial],[TenantId],[CreatedAt],[UpdatedAt],[Version])
            VALUES (NEWID(), N'lead', N'Running', @m, SYSDATETIMEOFFSET(), 0, 0, 0, @t, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1);
            SELECT 1;
            """, ("@m", membership), ("@t", s.Tenant.Id));

        Assert.Equal(HttpStatusCode.Conflict, (await s.Admin.PostAsJsonAsync(Scans, new RunDuplicateScanRequest("lead"))).StatusCode);
    }

    [Fact]
    public async Task Dismissing_a_group_hides_the_pair_in_later_scans_and_can_be_undone()
    {
        Setup s = await SetUpAsync();
        await LeadAsync(s.Admin, "Aday A", "dup@x.test");
        await LeadAsync(s.Admin, "Aday B", "dup@x.test");
        await PublishEmailRuleAsync(s.Admin);
        DuplicateScanDto first = await RunAsync(s.Admin);
        DuplicateScanDetailDto detail = (await s.Admin.GetFromJsonAsync<DuplicateScanDetailDto>($"{Scans}/{first.Id}"))!;
        int position = detail.Groups[0].Position;

        HttpResponseMessage dismiss = await s.Admin.PostAsync($"{Scans}/{first.Id}/groups/{position}/dismiss", null);
        Assert.Equal(HttpStatusCode.OK, dismiss.StatusCode);
        Assert.Equal(1, (await dismiss.Content.ReadFromJsonAsync<DuplicateDismissResultDto>())!.Dismissed);
        // Çift artık görünmediği için aynı grup yeniden işaretlenemez.
        Assert.Equal(HttpStatusCode.NotFound, (await s.Admin.PostAsync($"{Scans}/{first.Id}/groups/{position}/dismiss", null)).StatusCode);

        // Eski sonuçta da çift görünmez; yeni taramada grup yoktur.
        Assert.Empty((await s.Admin.GetFromJsonAsync<DuplicateScanDetailDto>($"{Scans}/{first.Id}"))!.Groups);
        DuplicateScanDto second = await RunAsync(s.Admin);
        Assert.Equal(0, second.GroupCount);

        List<DuplicateDismissalDto> marks = (await s.Admin.GetFromJsonAsync<List<DuplicateDismissalDto>>($"{Dismissals}?entityType=lead"))!;
        DuplicateDismissalDto mark = Assert.Single(marks);
        Assert.Equal(HttpStatusCode.NoContent, (await s.Admin.DeleteAsync($"{Dismissals}/{mark.Id}")).StatusCode);
        Assert.Equal(1, (await RunAsync(s.Admin)).GroupCount);
    }

    [Fact]
    public async Task A_scan_can_be_deleted_and_is_then_gone()
    {
        Setup s = await SetUpAsync();
        await LeadAsync(s.Admin, "Aday A", "dup@x.test");
        await LeadAsync(s.Admin, "Aday B", "dup@x.test");
        await PublishEmailRuleAsync(s.Admin);
        DuplicateScanDto scan = await RunAsync(s.Admin);

        Assert.Equal(HttpStatusCode.NoContent, (await s.Admin.DeleteAsync($"{Scans}/{scan.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Admin.GetAsync($"{Scans}/{scan.Id}")).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_gets_404_for_the_scan_and_its_endpoints()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        await LeadAsync(a.Admin, "Aday A", "dup@x.test");
        await LeadAsync(a.Admin, "Aday B", "dup@x.test");
        await PublishEmailRuleAsync(a.Admin);
        DuplicateScanDto scan = await RunAsync(a.Admin);

        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Scans}/{scan.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Scans}/{scan.Id}/export.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.DeleteAsync($"{Scans}/{scan.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"{Scans}/{scan.Id}/groups/0/dismiss", null)).StatusCode);
        Assert.DoesNotContain(await ListAsync(b.Admin), x => x.Id == scan.Id);
    }

    [Fact]
    public async Task Run_and_read_permissions_are_enforced_and_a_runner_without_read_sees_only_own_scans()
    {
        Setup s = await SetUpAsync();
        await LeadAsync(s.Admin, "Aday A", "dup@x.test");
        await LeadAsync(s.Admin, "Aday B", "dup@x.test");
        await PublishEmailRuleAsync(s.Admin);
        DuplicateScanDto adminScan = await RunAsync(s.Admin);

        HttpClient reader = await AddClientAsync(s.Tenant, [DuplicateScansRead, LeadsRead]);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Scans}/{adminScan.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Scans}/{adminScan.Id}/export.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Scans, new RunDuplicateScanRequest("lead"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Scans}/{adminScan.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{Scans}/{adminScan.Id}/groups/0/dismiss", null)).StatusCode);

        HttpClient nobody = await AddClientAsync(s.Tenant, [LeadsRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync(Scans)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync($"{Scans}/{adminScan.Id}/export.csv")).StatusCode);

        HttpClient runner = await AddClientAsync(s.Tenant, [DuplicateScansRun, LeadsRead]);
        Assert.DoesNotContain(await ListAsync(runner), x => x.Id == adminScan.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await runner.GetAsync($"{Scans}/{adminScan.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await runner.GetAsync($"{Scans}/{adminScan.Id}/export.csv")).StatusCode);
    }

    [Fact]
    public async Task A_user_with_own_scope_scans_only_the_records_in_their_scope()
    {
        Setup s = await SetUpAsync();
        await LeadAsync(s.Admin, "Yönetici A", "dup@x.test");
        await LeadAsync(s.Admin, "Yönetici B", "dup@x.test");
        await PublishEmailRuleAsync(s.Admin);

        HttpClient rep = await AddClientAsync(s.Tenant, [DuplicateScansRun, DuplicateScansRead, LeadsRead, LeadsCreate], RecordScope.Own);
        DuplicateScanDto none = await RunAsync(rep);
        Assert.Equal(0, none.GroupCount);

        await LeadAsync(rep, "Temsilci A", "dup@x.test");
        await LeadAsync(rep, "Temsilci B", "dup@x.test");
        DuplicateScanDto own = await RunAsync(rep);
        Assert.Equal(1, own.GroupCount);
        DuplicateScanDetailDto detail = (await rep.GetFromJsonAsync<DuplicateScanDetailDto>($"{Scans}/{own.Id}"))!;
        Assert.Equal(2, detail.Groups[0].Members.Count);

        // Yönetici bütün kayıtları görür: dört üyeli tek grup.
        DuplicateScanDto all = await RunAsync(s.Admin);
        DuplicateScanDetailDto adminDetail = (await s.Admin.GetFromJsonAsync<DuplicateScanDetailDto>($"{Scans}/{all.Id}"))!;
        Assert.Equal(4, adminDetail.Groups[0].Members.Count);
    }

    [Fact]
    public async Task A_read_only_license_blocks_run_but_keeps_reading()
    {
        Setup s = await SetUpAsync();
        await LeadAsync(s.Admin, "Aday A", "dup@x.test");
        await LeadAsync(s.Admin, "Aday B", "dup@x.test");
        await PublishEmailRuleAsync(s.Admin);
        DuplicateScanDto scan = await RunAsync(s.Admin);

        await factory.SetEntitlementEndAsync(s.Tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));

        Assert.Equal(HttpStatusCode.Forbidden, (await s.Admin.PostAsJsonAsync(Scans, new RunDuplicateScanRequest("lead"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Admin.GetAsync($"{Scans}/{scan.Id}")).StatusCode);
    }

    private sealed record Setup(Core.Platform.Tenant Tenant, ModulixUser User, HttpClient Admin);

    private async Task<Setup> SetUpAsync()
    {
        Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, AdminPermissions, admin);
        return new Setup(tenant, admin, await LoginAsync(admin.Email!));
    }

    private async Task<HttpClient> AddClientAsync(Core.Platform.Tenant tenant, string[] permissions, RecordScope scope = RecordScope.All)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, scope, user);
        return await LoginAsync(user.Email!);
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        HttpClient client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private static async Task PublishEmailRuleAsync(HttpClient client)
    {
        HttpResponseMessage rule = await client.PostAsJsonAsync("/api/crm/duplicate-rules", new SaveDuplicateRuleRequest("E-posta", "lead"));
        Assert.Equal(HttpStatusCode.Created, rule.StatusCode);
        DuplicateRuleDto created = (await rule.Content.ReadFromJsonAsync<DuplicateRuleDto>())!;
        HttpResponseMessage condition = await client.PostAsJsonAsync("/api/crm/duplicate-rule-conditions",
            new SaveDuplicateRuleConditionRequest(created.Id, "email", "Exact", null));
        Assert.Equal(HttpStatusCode.Created, condition.StatusCode);
        HttpResponseMessage publish = await client.PostAsJsonAsync($"/api/crm/duplicate-rules/{created.Id}/publish", new DuplicateRuleActionRequest(created.Version));
        Assert.True(publish.StatusCode == HttpStatusCode.OK, await publish.Content.ReadAsStringAsync());
    }

    private static async Task<Guid> LeadAsync(HttpClient client, string subject, string email)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest(subject, Email: email));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<LeadDto>())!.Id;
    }

    private static async Task<DuplicateScanDto> RunAsync(HttpClient client)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Scans, new RunDuplicateScanRequest("lead"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<DuplicateScanDto>())!;
    }

    private static async Task<List<DuplicateScanDto>> ListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<DuplicateScanDto>>(Scans))!;
}
