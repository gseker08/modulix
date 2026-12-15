using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Hızlı kampanya: seçili hedeflerin her biri için aktivite açılır; doğrulama, kısmi başarı, kapsam, tenant izolasyonu, yetki,
/// sorumlu kipleri ve kampanya bağının yalnızca sunucuda yazılması.
/// </summary>
public class QuickCampaignTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Campaigns = "/api/crm/quick-campaigns";
    private const string Targets = "/api/crm/quick-campaign-targets";

    private static readonly string[] RunnerPermissions =
    [
        QuickCampaignsRead, QuickCampaignsRun, ActivitiesRead, ActivitiesWrite, ActivitiesAssign,
        CompaniesRead, CompaniesWrite, ContactsRead, ContactsWrite, LeadsRead, LeadsCreate, LeadsAssign,
    ];

    private sealed record Setup(Core.Platform.Tenant Tenant, ModulixUser User, HttpClient Client);

    private async Task<Setup> SetUpAsync(string[]? permissions = null, RecordScope scope = RecordScope.All)
    {
        Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions ?? RunnerPermissions, scope, user);
        return new Setup(tenant, user, await LoginAsync(user.Email!));
    }

    private async Task<(ModulixUser User, HttpClient Client)> AddUserAsync(Core.Platform.Tenant tenant, string[] permissions, RecordScope scope = RecordScope.All)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, scope, user);
        return (user, await LoginAsync(user.Email!));
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        HttpClient client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private static async Task<Guid> CompanyAsync(HttpClient client, string name, Guid? ownerId = null)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name, OwnerId: ownerId));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!.Id;
    }

    private static async Task<RunQuickCampaignRequest> Req(
        string type = "call", string ownerMode = "me", string targetType = "company", IReadOnlyList<Guid>? ids = null,
        string name = "Kampanya", string subject = "Arama", Guid? ownerId = null) =>
        await Task.FromResult(new RunQuickCampaignRequest(name, type, ownerMode, subject, targetType, ids ?? [], ownerId));

    private static async Task<QuickCampaignResultDto> RunAsync(HttpClient client, RunQuickCampaignRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Campaigns, request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<QuickCampaignResultDto>())!;
    }

    private Task<int> CountAsync(Guid tenantId, string table) =>
        factory.ScalarAsync<int>(tenantId, $"SELECT COUNT(*) FROM {table}");

    [Fact]
    public async Task Happy_path_creates_one_activity_per_company_and_records_the_campaign()
    {
        Setup s = await SetUpAsync();
        Guid[] companies = [await CompanyAsync(s.Client, "A"), await CompanyAsync(s.Client, "B"), await CompanyAsync(s.Client, "C")];

        QuickCampaignResultDto result = await RunAsync(s.Client, await Req(ids: companies));
        Assert.Equal("Completed", result.Status);
        Assert.Equal((3, 3, 0, 0), (result.Total, result.Created, result.Skipped, result.Failed));

        Assert.Equal(3, await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Activities] WHERE [QuickCampaignId] = @c AND [OwnerId] = @o AND [CompanyId] IN (@a, @b, @d)",
            ("@c", result.Id), ("@o", s.User.Id), ("@a", companies[0]), ("@b", companies[1]), ("@d", companies[2])));

        QuickCampaignDto detail = (await s.Client.GetFromJsonAsync<QuickCampaignDto>($"{Campaigns}/{result.Id}"))!;
        Assert.Equal((3, 3, 0, 0, "Completed", "call"), (detail.TotalCount, detail.CreatedCount, detail.SkippedCount, detail.FailedCount, detail.Status, detail.ActivityType));
        PagedResult<QuickCampaignDto> list = (await s.Client.GetFromJsonAsync<PagedResult<QuickCampaignDto>>(Campaigns))!;
        Assert.Contains(list.Items, c => c.Id == result.Id);
        PagedResult<QuickCampaignTargetDto> rows = (await s.Client.GetFromJsonAsync<PagedResult<QuickCampaignTargetDto>>($"{Targets}?quickCampaignId={result.Id}"))!;
        Assert.Equal(3, rows.TotalCount);
        Assert.All(rows.Items, r => Assert.Equal("Created", r.Status));
        Assert.All(rows.Items, r => Assert.NotNull(r.ActivityId));
    }

    [Fact]
    public async Task Invalid_requests_are_rejected_and_nothing_is_written()
    {
        Setup s = await SetUpAsync();
        Guid company = await CompanyAsync(s.Client, "A");
        Guid[] one = [company];

        RunQuickCampaignRequest[] bad =
        [
            await Req(ids: one, name: " "),
            await Req(ids: one, subject: ""),
            await Req(type: "sms", ids: one),
            await Req(ids: []),
            await Req(ids: [.. Enumerable.Range(0, 201).Select(_ => Guid.NewGuid())]),
            await Req(ownerMode: "user", ids: one),
        ];
        foreach (RunQuickCampaignRequest request in bad)
        {
            HttpResponseMessage response = await s.Client.PostAsJsonAsync(Campaigns, request);
            Assert.True((int)response.StatusCode is >= 400 and < 500, $"{request.Name}/{request.Type}: {response.StatusCode}");
        }

        Assert.Equal(0, await CountAsync(s.Tenant.Id, "[crm].[QuickCampaigns]"));
        Assert.Equal(0, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
    }

    [Fact]
    public async Task Another_tenants_target_is_skipped_and_its_campaigns_are_invisible()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        Guid mine = await CompanyAsync(a.Client, "Benim");
        Guid foreign = await CompanyAsync(b.Client, "Yabancı");

        QuickCampaignResultDto result = await RunAsync(a.Client, await Req(ids: [mine, foreign]));
        Assert.Equal("Partial", result.Status);
        Assert.Equal((2, 1, 1, 0), (result.Total, result.Created, result.Skipped, result.Failed));
        Assert.Equal(foreign, Assert.Single(result.SkippedItems).TargetId);
        Assert.Equal(0, await CountAsync(b.Tenant.Id, "[crm].[Activities]"));

        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"{Campaigns}/{result.Id}")).StatusCode);
        PagedResult<QuickCampaignDto> list = (await b.Client.GetFromJsonAsync<PagedResult<QuickCampaignDto>>(Campaigns))!;
        Assert.DoesNotContain(list.Items, c => c.Id == result.Id);
    }

    [Fact]
    public async Task Missing_permissions_are_forbidden()
    {
        Setup s = await SetUpAsync();
        Guid company = await CompanyAsync(s.Client, "A");
        RunQuickCampaignRequest meRequest = await Req(ids: [company]);
        RunQuickCampaignRequest userRequest = await Req(ownerMode: "user", ids: [company], ownerId: s.User.Id);

        (_, HttpClient noRun) = await AddUserAsync(s.Tenant, [QuickCampaignsRead, ActivitiesWrite, CompaniesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRun.PostAsJsonAsync(Campaigns, meRequest)).StatusCode);

        (_, HttpClient noWrite) = await AddUserAsync(s.Tenant, [QuickCampaignsRead, QuickCampaignsRun, CompaniesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noWrite.PostAsJsonAsync(Campaigns, meRequest)).StatusCode);

        (_, HttpClient noAssign) = await AddUserAsync(s.Tenant, [QuickCampaignsRead, QuickCampaignsRun, ActivitiesWrite, CompaniesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noAssign.PostAsJsonAsync(Campaigns, userRequest)).StatusCode);

        (_, HttpClient noRead) = await AddUserAsync(s.Tenant, [CompaniesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.GetAsync(Campaigns)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.GetAsync(Targets)).StatusCode);
        Assert.Equal(0, await CountAsync(s.Tenant.Id, "[crm].[QuickCampaigns]"));
    }

    [Fact]
    public async Task Record_scope_hides_targets_the_caller_cannot_see_and_counts_stay_consistent()
    {
        Setup admin = await SetUpAsync();
        (ModulixUser rep, HttpClient repClient) = await AddUserAsync(admin.Tenant, RunnerPermissions, RecordScope.Own);
        Guid own = await CompanyAsync(repClient, "Benim");
        Guid others = await CompanyAsync(admin.Client, "Başkasının");

        QuickCampaignResultDto result = await RunAsync(repClient, await Req(ids: [own, others]));
        Assert.Equal((2, 1, 1, 0), (result.Total, result.Created, result.Skipped, result.Failed));
        Assert.Equal("Partial", result.Status);
        Assert.Equal(others, Assert.Single(result.SkippedItems).TargetId);
        Assert.Equal(1, await factory.ScalarAsync<int>(admin.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Activities] WHERE [QuickCampaignId] = @c AND [OwnerId] = @o", ("@c", result.Id), ("@o", rep.Id)));
    }

    [Fact]
    public async Task Record_owner_mode_assigns_the_target_owner_and_falls_back_to_the_caller_for_inactive_owners()
    {
        Setup s = await SetUpAsync();
        (ModulixUser active, _) = await AddUserAsync(s.Tenant, [CompaniesRead]);
        (ModulixUser support, _) = await AddUserAsync(s.Tenant, [CompaniesRead]);
        Guid withOwner = await CompanyAsync(s.Client, "Sahipli", active.Id);
        Guid supportOwned = await CompanyAsync(s.Client, "Destek sahipli", support.Id);

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == support.Id && m.TenantId == s.Tenant.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        QuickCampaignResultDto result = await RunAsync(s.Client, await Req(ownerMode: "record-owner", ids: [withOwner, supportOwned]));
        Assert.Equal("Completed", result.Status);
        Assert.Equal(active.Id, await factory.ScalarAsync<Guid>(s.Tenant.Id,
            "SELECT [OwnerId] FROM [crm].[Activities] WHERE [QuickCampaignId] = @c AND [CompanyId] = @t", ("@c", result.Id), ("@t", withOwner)));
        Assert.Equal(s.User.Id, await factory.ScalarAsync<Guid>(s.Tenant.Id,
            "SELECT [OwnerId] FROM [crm].[Activities] WHERE [QuickCampaignId] = @c AND [CompanyId] = @t", ("@c", result.Id), ("@t", supportOwned)));
    }

    [Fact]
    public async Task Quick_campaign_id_cannot_be_written_through_the_generic_activity_endpoint()
    {
        Setup s = await SetUpAsync();
        Guid company = await CompanyAsync(s.Client, "A");
        QuickCampaignResultDto result = await RunAsync(s.Client, await Req(ids: [company]));

        JsonObject body = new() { ["subject"] = "Elle", ["type"] = "Call", ["companyId"] = company.ToString(), ["quickCampaignId"] = result.Id.ToString() };
        HttpResponseMessage response = await s.Client.PostAsJsonAsync("/api/crm/activities", body);
        if (response.StatusCode == HttpStatusCode.Created)
        {
            Guid id = (await response.Content.ReadFromJsonAsync<ActivityDto>())!.Id;
            Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities] WHERE [Id] = @i AND [QuickCampaignId] IS NOT NULL", ("@i", id)));
        }
        else
        {
            Assert.True((int)response.StatusCode is >= 400 and < 500);
        }

        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities] WHERE [QuickCampaignId] IS NOT NULL"));
    }

    [Fact]
    public async Task Limited_activity_scope_sees_only_own_campaigns_and_their_target_rows()
    {
        Setup admin = await SetUpAsync();
        (_, HttpClient rep) = await AddUserAsync(admin.Tenant, RunnerPermissions, RecordScope.Own);
        Guid adminCompany = await CompanyAsync(admin.Client, "Yönetici firması");
        Guid repCompany = await CompanyAsync(rep, "Temsilci firması");

        QuickCampaignResultDto others = await RunAsync(admin.Client, await Req(ids: [adminCompany], name: "Yönetici kampanyası"));
        QuickCampaignResultDto mine = await RunAsync(rep, await Req(ids: [repCompany], name: "Temsilci kampanyası"));

        PagedResult<QuickCampaignDto> list = (await rep.GetFromJsonAsync<PagedResult<QuickCampaignDto>>(Campaigns))!;
        Assert.Contains(list.Items, c => c.Id == mine.Id);
        Assert.DoesNotContain(list.Items, c => c.Id == others.Id);
        Assert.Equal(HttpStatusCode.OK, (await rep.GetAsync($"{Campaigns}/{mine.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rep.GetAsync($"{Campaigns}/{others.Id}")).StatusCode);

        PagedResult<QuickCampaignTargetDto> rows = (await rep.GetFromJsonAsync<PagedResult<QuickCampaignTargetDto>>(Targets))!;
        Assert.Equal(1, rows.TotalCount);
        PagedResult<QuickCampaignTargetDto> foreignRows = (await rep.GetFromJsonAsync<PagedResult<QuickCampaignTargetDto>>($"{Targets}?quickCampaignId={others.Id}"))!;
        Assert.Equal(0, foreignRows.TotalCount);

        PagedResult<QuickCampaignDto> adminList = (await admin.Client.GetFromJsonAsync<PagedResult<QuickCampaignDto>>(Campaigns))!;
        Assert.Contains(adminList.Items, c => c.Id == mine.Id);
        Assert.Contains(adminList.Items, c => c.Id == others.Id);
    }

    [Fact]
    public async Task Target_rows_are_hidden_when_the_reader_lacks_the_target_types_read_permission()
    {
        Setup s = await SetUpAsync();
        Guid company = await CompanyAsync(s.Client, "Firma");
        HttpResponseMessage contactResponse = await s.Client.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest("Ayşe", "Yılmaz", CompanyId: company));
        Assert.Equal(HttpStatusCode.Created, contactResponse.StatusCode);
        Guid contact = (await contactResponse.Content.ReadFromJsonAsync<ContactDto>())!.Id;
        QuickCampaignResultDto forCompany = await RunAsync(s.Client, await Req(ids: [company]));
        QuickCampaignResultDto forContact = await RunAsync(s.Client, await Req(targetType: "contact", ids: [contact]));

        (_, HttpClient companyOnly) = await AddUserAsync(s.Tenant, [QuickCampaignsRead, ActivitiesRead, CompaniesRead]);
        PagedResult<QuickCampaignTargetDto> rows = (await companyOnly.GetFromJsonAsync<PagedResult<QuickCampaignTargetDto>>(Targets))!;
        Assert.Equal(1, rows.TotalCount);
        Assert.All(rows.Items, r => Assert.Equal("company", r.TargetType));
        Assert.Equal(0, (await companyOnly.GetFromJsonAsync<PagedResult<QuickCampaignTargetDto>>($"{Targets}?quickCampaignId={forContact.Id}"))!.TotalCount);
        Assert.Equal(1, (await companyOnly.GetFromJsonAsync<PagedResult<QuickCampaignTargetDto>>($"{Targets}?quickCampaignId={forCompany.Id}"))!.TotalCount);

        (_, HttpClient none) = await AddUserAsync(s.Tenant, [QuickCampaignsRead, ActivitiesRead]);
        Assert.Equal(0, (await none.GetFromJsonAsync<PagedResult<QuickCampaignTargetDto>>(Targets))!.TotalCount);
    }

    [Fact]
    public async Task Campaigns_and_targets_cannot_be_written_or_deleted_through_generic_endpoints()
    {
        Setup s = await SetUpAsync();
        Guid company = await CompanyAsync(s.Client, "A");
        QuickCampaignResultDto result = await RunAsync(s.Client, await Req(ids: [company]));
        Guid targetId = (await s.Client.GetFromJsonAsync<PagedResult<QuickCampaignTargetDto>>($"{Targets}?quickCampaignId={result.Id}"))!.Items[0].Id;

        JsonObject campaign = new() { ["name"] = "Sahte", ["subject"] = "Sahte" };
        JsonObject target = new() { ["quickCampaignId"] = result.Id.ToString(), ["targetType"] = "company", ["targetId"] = company.ToString(), ["targetName"] = "Sahte" };
        HttpResponseMessage[] responses =
        [
            await s.Client.PostAsJsonAsync(Campaigns, campaign),
            await s.Client.PostAsJsonAsync(Targets, target),
            await s.Client.PutAsJsonAsync($"{Campaigns}/{result.Id}", campaign),
            await s.Client.PutAsJsonAsync($"{Targets}/{targetId}", target),
            await s.Client.DeleteAsync($"{Campaigns}/{result.Id}"),
            await s.Client.DeleteAsync($"{Targets}/{targetId}"),
        ];
        foreach (HttpResponseMessage response in responses)
        {
            Assert.True((int)response.StatusCode is >= 400 and < 500, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {response.StatusCode}");
        }

        Assert.Equal(1, await CountAsync(s.Tenant.Id, "[crm].[QuickCampaigns]"));
        Assert.Equal(1, await CountAsync(s.Tenant.Id, "[crm].[QuickCampaignTargets]"));
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[QuickCampaigns] WHERE [Name] = N'Kampanya'"));
    }

    [Fact]
    public async Task Contact_and_lead_targets_create_correctly_linked_activities()
    {
        Setup s = await SetUpAsync();
        Guid company = await CompanyAsync(s.Client, "Firma");
        HttpResponseMessage contactResponse = await s.Client.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest("Ayşe", "Yılmaz", CompanyId: company));
        Assert.Equal(HttpStatusCode.Created, contactResponse.StatusCode);
        Guid contact = (await contactResponse.Content.ReadFromJsonAsync<ContactDto>())!.Id;
        HttpResponseMessage leadResponse = await s.Client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest("Aday", LastName: "Demir"));
        Assert.Equal(HttpStatusCode.Created, leadResponse.StatusCode);
        Guid lead = (await leadResponse.Content.ReadFromJsonAsync<LeadDto>())!.Id;

        QuickCampaignResultDto forContact = await RunAsync(s.Client, await Req(type: "task", targetType: "contact", ids: [contact]));
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Activities] WHERE [QuickCampaignId] = @c AND [ContactId] = @t AND [CompanyId] = @f",
            ("@c", forContact.Id), ("@t", contact), ("@f", company)));

        QuickCampaignResultDto forLead = await RunAsync(s.Client, await Req(type: "email", targetType: "lead", ids: [lead]));
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Activities] WHERE [QuickCampaignId] = @c AND [LeadId] = @t", ("@c", forLead.Id), ("@t", lead)));
    }
}
