using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>Kampanya kopyalama: mutlu yol, atlanan kayıtlar, tek işlem, tenant izolasyonu, yetki ve veri kapsamı.</summary>
public class CampaignCopyTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Campaigns = "/api/marketing/campaigns";
    private const string Tasks = "/api/marketing/campaign-tasks";
    private const string Activities = "/api/marketing/campaign-activities";
    private const string Audience = "/api/marketing/campaign-audience";
    private const string Contents = "/api/marketing/campaign-contents";

    private static readonly string[] AllPermissions =
    [
        CampaignsRead, CampaignsWrite, CampaignsAudience, FinancialsRead, CampaignTasksRead, CampaignTasksWrite, CampaignActivitiesRead, CampaignActivitiesWrite,
        SegmentsRead, SegmentsWrite, SegmentsPublish,
        CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.CompaniesWrite,
        CrmModule.Permissions.ProductsRead, CrmModule.Permissions.ProductsWrite, CrmModule.Permissions.ProductCostsRead,
        CrmModule.Permissions.SalesDocumentsRead, CrmModule.Permissions.SalesDocumentsWrite,
        CrmModule.Permissions.PricesRead, CrmModule.Permissions.PricesWrite,
    ];

    [Fact]
    public async Task Copy_carries_definition_and_leaves_history_empty()
    {
        var (manager, tenant) = await ManagerAsync();
        var source = await SourceAsync(manager, "kaynak");
        var copier = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, AllPermissions, RecordScope.All, copier);
        var other = await LoginAsync(copier);
        var before = await GetAsync(manager, source.Campaign.Id);

        var result = await CopiedAsync(other, source.Campaign.Id, "kaynak-kopya");

        Assert.Empty(result.Skipped);
        var copy = await GetAsync(other, result.Id);
        Assert.Equal(
            (before.Description, before.Type, before.Offer, before.Message, before.Target, before.Channel, before.RecipientRule, before.MaxPerTarget),
            (copy.Description, copy.Type, copy.Offer, copy.Message, copy.Target, copy.Channel, copy.RecipientRule, copy.MaxPerTarget));
        Assert.Equal(
            (before.ExpectedResponsePercent, before.Budget, before.ExpectedRevenue, before.CostCurrency, before.UtmSource, before.UtmMedium, before.PriceListId),
            (copy.ExpectedResponsePercent, copy.Budget, copy.ExpectedRevenue, copy.CostCurrency, copy.UtmSource, copy.UtmMedium, copy.PriceListId));
        Assert.Equal(("Kopya", "kaynak-kopya", "Proposed", false), (copy.Name, copy.Code, copy.Status, copy.IsTemplate));
        Assert.Equal((source.Campaign.Id, (Guid?)copier.Id), (copy.SourceCampaignId!.Value, copy.OwnerId));
        Assert.Equal((null, null, null, null), (copy.StartsOn, copy.EndsOn, copy.ActualStartsOn, copy.ActualEndsOn));
        Assert.Equal((null, null, null), (copy.MiscCost, copy.PromotionCode, copy.UtmCampaign));

        var task = Assert.Single(await ListAsync<CampaignTaskDto>(other, Tasks, copy.Id));
        Assert.Equal(("Afiş", "Open", null, null), (task.Subject, task.Status, task.DueOn, task.CompletedAt));
        var activity = Assert.Single(await ListAsync<CampaignActivityDto>(other, Activities, copy.Id));
        Assert.Equal(("Arama", "Proposed", "Phone", (decimal?)50m), (activity.Subject, activity.Status, activity.Channel, activity.Budget));
        Assert.Equal((null, null, null, null), (activity.PlannedStart, activity.ActualStart, activity.ActualCost, activity.DistributedAt));
        var entry = Assert.Single(await ListAsync<CampaignAudienceEntryDto>(other, Audience, copy.Id));
        Assert.Equal(("Include", (Guid?)source.PartyId), (entry.Mode, entry.TargetId));
        var content = Assert.Single(await ListAsync<CampaignContentDto>(other, Contents, copy.Id));
        Assert.Equal("Son sürüm", content.Body);
        var references = (await other.GetFromJsonAsync<CampaignReferencesDto>($"{Campaigns}/{copy.Id}/references"))!;
        Assert.Equal((source.ProductId, source.DocumentId), (Assert.Single(references.Products).Id, Assert.Single(references.Documents).Id));

        Assert.Equal(before, await GetAsync(manager, source.Campaign.Id));
    }

    [Fact]
    public async Task Copy_of_a_template_is_a_normal_campaign_and_stays_independent()
    {
        var (client, _) = await ManagerAsync();
        var source = await SourceAsync(client, "sablon");
        var marked = await client.PostAsJsonAsync($"{Campaigns}/{source.Campaign.Id}/template", new CampaignTemplateRequest(source.Campaign.Version, true));
        await OkAsync(marked);

        var result = await CopiedAsync(client, source.Campaign.Id, "sablondan");
        await CreatedAsync<CampaignTaskDto>(client, Tasks, new SaveCampaignTaskRequest(CampaignId: source.Campaign.Id, Subject: "Sonradan"));

        Assert.False((await GetAsync(client, result.Id)).IsTemplate);
        Assert.True((await GetAsync(client, source.Campaign.Id)).IsTemplate);
        Assert.Single(await ListAsync<CampaignTaskDto>(client, Tasks, result.Id));
    }

    [Fact]
    public async Task Taken_code_and_a_rejected_child_leave_nothing_behind()
    {
        var (client, tenant) = await ManagerAsync();
        var source = await SourceAsync(client, "islem");
        var before = await CountsAsync(tenant.Id);

        Assert.Equal(HttpStatusCode.Conflict, (await CopyAsync(client, source.Campaign.Id, "islem")).StatusCode);
        Assert.Equal(before, await CountsAsync(tenant.Id));

        // Konusu boş (bozuk) görev kopyada reddedilir: kampanya ve diğer alt kayıtlar da oluşmaz.
        await factory.ScalarAsync<int>(tenant.Id, "UPDATE [marketing].[CampaignTasks] SET [Subject] = N'' WHERE [CampaignId] = @c; SELECT 1;",
            ("@c", source.Campaign.Id));
        var rejected = await CopyAsync(client, source.Campaign.Id, "islem-kopya");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal(before, await CountsAsync(tenant.Id));
    }

    [Fact]
    public async Task More_than_200_tasks_are_rejected()
    {
        var (client, tenant) = await ManagerAsync();
        var campaign = await CampaignAsync(client, "sinir");
        await factory.ScalarAsync<int>(tenant.Id,
            "INSERT INTO [marketing].[CampaignTasks] ([Id], [CampaignId], [Subject], [Status], [TenantId], [CreatedAt], [UpdatedAt], [Version]) "
            + "SELECT TOP (201) NEWID(), @c, N'Görev', N'Open', @t, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1 FROM sys.all_objects; SELECT 1;",
            ("@c", campaign.Id), ("@t", tenant.Id));
        var before = await CountsAsync(tenant.Id);

        Assert.Equal(HttpStatusCode.Conflict, (await CopyAsync(client, campaign.Id, "sinir-kopya")).StatusCode);
        Assert.Equal(before, await CountsAsync(tenant.Id));
    }

    [Fact]
    public async Task Another_tenant_and_a_user_without_write_permission_cannot_copy()
    {
        var (a, tenantA) = await ManagerAsync();
        var (b, tenantB) = await ManagerAsync();
        var campaign = await CampaignAsync(a, "a-kampanya");

        Assert.Equal(HttpStatusCode.NotFound, (await CopyAsync(b, campaign.Id, "calinti")).StatusCode);
        var reader = await UserClientAsync(tenantA, [CampaignsRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await CopyAsync(reader, campaign.Id, "okur-kopya")).StatusCode);
        Assert.Equal(0, (await CountsAsync(tenantB.Id)).Campaigns);
        Assert.Equal(1, (await CountsAsync(tenantA.Id)).Campaigns);
    }

    [Fact]
    public async Task Own_scoped_user_gets_the_same_answer_for_a_foreign_and_a_missing_campaign()
    {
        var (manager, tenant) = await ManagerAsync();
        var campaign = await CampaignAsync(manager, "baskasinin");
        var user = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = (IRoleService)scope.ServiceProvider.GetService(typeof(IRoleService))!;
            var role = await roles.CreateAsync("Kendi kampanyası", AllPermissions, CancellationToken.None,
                scopeOverrides: new Dictionary<string, RecordScope> { [MarketingModule.Entities.Campaign] = RecordScope.Own });
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(user.Id, tenant.Id), [role.Id], CancellationToken.None));
        }

        var scoped = await LoginAsync(user);

        var foreign = await CopyAsync(scoped, campaign.Id, "yabanci");
        var missing = await CopyAsync(scoped, Guid.NewGuid(), "yok");

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (foreign.StatusCode, missing.StatusCode));
        Assert.Equal(await DetailAsync(foreign), await DetailAsync(missing));

        static async Task<string> DetailAsync(HttpResponseMessage response)
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            return (body.TryGetProperty("detail", out var detail) ? detail : body.GetProperty("title")).GetString()!;
        }
    }

    [Fact]
    public async Task Missing_permissions_and_inactive_records_are_skipped_and_reported()
    {
        var (manager, tenant) = await ManagerAsync();
        var source = await SourceAsync(manager, "atlanan");
        var product = (await manager.GetFromJsonAsync<ProductDto>($"/api/crm/products/{source.ProductId}"))!;
        await OkAsync(await manager.PutAsJsonAsync($"/api/crm/products/{product.Id}",
            new SaveProductRequest(product.Code, product.Name, product.BaseUnitId, Status: "Inactive", Version: product.Version)));
        var limited = await UserClientAsync(tenant,
            [.. AllPermissions.Where(p => p != FinancialsRead && p != CampaignTasksWrite)]);

        var result = await CopiedAsync(limited, source.Campaign.Id, "atlanan-kopya");

        Assert.Contains(new CampaignCopySkip("tasks", 1, "no-permission"), result.Skipped);
        Assert.Contains(new CampaignCopySkip("products", 1, "inactive"), result.Skipped);
        Assert.Contains(new CampaignCopySkip("financials", 2, "no-permission"), result.Skipped);
        var copy = await GetAsync(manager, result.Id);
        Assert.Equal((null, null), (copy.Budget, copy.ExpectedRevenue));
        Assert.Null(Assert.Single(await ListAsync<CampaignActivityDto>(manager, Activities, result.Id)).Budget);
        Assert.Empty(await ListAsync<CampaignTaskDto>(manager, Tasks, result.Id));
        Assert.Empty((await manager.GetFromJsonAsync<CampaignReferencesDto>($"{Campaigns}/{result.Id}/references"))!.Products);
    }

    [Fact]
    public async Task Copy_does_not_carry_snapshot_runs_responses_or_crm_links()
    {
        var (_, tenant) = await ManagerAsync();
        // Kitle dondurma, çalıştırma, yanıt ve aday için bütün pazarlama ve CRM izinleri.
        string[] everything =
        [
            .. new[] { typeof(MarketingModule.Permissions), typeof(CrmModule.Permissions) }
                .SelectMany(t => t.GetFields())
                .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (string)f.GetRawConstantValue()!),
        ];
        var client = await UserClientAsync(tenant, everything);
        var source = await SourceAsync(client, "gecmisli");
        var id = source.Campaign.Id;
        await OkAsync(await client.PostAsync($"{Campaigns}/{id}/audience/snapshot", null));
        await CreatedAsync<CampaignRunDto>(client, "/api/marketing/campaign-runs", new SaveCampaignRunRequest(CampaignId: id));
        await OkAsync(await client.PostAsJsonAsync("/api/marketing/campaign-responses",
            new RegisterCampaignResponseRequest(null, "Interested", Channel: "Email", CampaignId: id, ResponderKind: "Company", ResponderId: source.PartyId)));
        await CreatedAsync<LeadDto>(client, "/api/crm/leads", new SaveLeadRequest("Konu", LastName: "Demir", CampaignId: id));
        string[] histories =
            ["/api/marketing/audience-snapshots", "/api/marketing/campaign-runs", "/api/marketing/campaign-responses", "/api/crm/leads"];
        foreach (var url in histories)
        {
            Assert.Single(await ListAsync<JsonElement>(client, url, id));
        }

        var result = await CopiedAsync(client, id, "gecmisli-kopya");

        foreach (var url in histories)
        {
            Assert.Empty(await ListAsync<JsonElement>(client, url, result.Id));
        }
    }

    [Fact]
    public async Task Archived_document_archived_price_list_disabled_assignee_and_missing_activity_write_are_skipped()
    {
        var (manager, tenant) = await ManagerAsync();
        var source = await SourceAsync(manager, "pasifli");
        var document = (await manager.GetFromJsonAsync<SalesDocumentDto>($"/api/crm/sales-documents/{source.DocumentId}"))!;
        await OkAsync(await manager.PutAsJsonAsync($"/api/crm/sales-documents/{document.Id}",
            new SaveSalesDocumentRequest(document.Name, Status: "Archived", Version: document.Version)));
        var list = (await manager.GetFromJsonAsync<PriceListDto>($"/api/crm/price-lists/{source.Campaign.PriceListId}"))!;
        await OkAsync(await manager.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}",
            new SavePriceListRequest(list.Name, list.Currency, list.Scope, Status: "Archived", TierMethod: list.TierMethod, Version: list.Version)));
        var leaver = await factory.CreateUserAsync(tenant);
        await CreatedAsync<CampaignTaskDto>(manager, Tasks,
            new SaveCampaignTaskRequest(CampaignId: source.Campaign.Id, Subject: "Ayrılan", AssigneeId: leaver.Id));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == leaver.Id && m.TenantId == tenant.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Disabled));
        }

        var limited = await UserClientAsync(tenant, [.. AllPermissions.Where(p => p != CampaignActivitiesWrite)]);

        var result = await CopiedAsync(limited, source.Campaign.Id, "pasifli-kopya");

        Assert.Contains(new CampaignCopySkip("documents", 1, "inactive"), result.Skipped);
        Assert.Contains(result.Skipped, s => s is { Kind: "price-list", Count: 1 });
        Assert.Contains(new CampaignCopySkip("task-assignee", 1, "inactive-member"), result.Skipped);
        Assert.Contains(new CampaignCopySkip("activities", 1, "no-permission"), result.Skipped);
        var copy = await GetAsync(manager, result.Id);
        Assert.Null(copy.PriceListId);
        Assert.Null(Assert.Single(await ListAsync<CampaignTaskDto>(manager, Tasks, result.Id), t => t.Subject == "Ayrılan").AssigneeId);
        Assert.Empty(await ListAsync<CampaignActivityDto>(manager, Activities, result.Id));
        Assert.Empty((await manager.GetFromJsonAsync<CampaignReferencesDto>($"{Campaigns}/{result.Id}/references"))!.Documents);
    }

    // ---- Yardımcılar ----

    private sealed record Page<T>(List<T> Items, int TotalCount);

    private sealed record Source(CampaignDto Campaign, Guid PartyId, Guid ProductId, Guid DocumentId);

    /// <summary>Kopyalanan ve kopyalanmayan her tür alanı dolu kampanya.</summary>
    private static async Task<Source> SourceAsync(HttpClient client, string code)
    {
        var company = await CreatedAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Kaya Lojistik"));
        var unit = await CreatedAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var product = await CreatedAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("P-1", "Ürün", unit.Id, Status: "Active"));
        var document = await CreatedAsync<SalesDocumentDto>(client, "/api/crm/sales-documents", new SaveSalesDocumentRequest("Broşür"));
        var list = await CreatedAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Liste"));
        await OkAsync(await client.PostAsJsonAsync("/api/crm/price-list-items", new SavePriceListItemRequest(list.Id, product.Id, 1m, 100m)));
        list = (await client.GetFromJsonAsync<PriceListDto>($"/api/crm/price-lists/{list.Id}"))!;
        await OkAsync(await client.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}",
            new SavePriceListRequest(list.Name, list.Currency, list.Scope, Status: "Published", TierMethod: list.TierMethod, Version: list.Version)));

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var campaign = await CreatedAsync<CampaignDto>(client, Campaigns, new SaveCampaignRequest(
            Code: code, Name: "Kaynak", Description: "Açıklama", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact", MaxPerTarget: 3,
            StartsOn: today, EndsOn: today.AddDays(30), UtmSource: "bulten", UtmMedium: "eposta", UtmCampaign: "yaz", Budget: 1000m, CostCurrency: "USD",
            Type: "Event", Offer: "Teklif", Message: "Mesaj", PromotionCode: "YAZ26", ActualStartsOn: today, ExpectedResponsePercent: 10,
            MiscCost: 5m, ExpectedRevenue: 5000m, PriceListId: list.Id));
        await CreatedAsync<CampaignTaskDto>(client, Tasks,
            new SaveCampaignTaskRequest(CampaignId: campaign.Id, Subject: "Afiş", DueOn: today, Status: "Done"));
        await CreatedAsync<CampaignActivityDto>(client, Activities, new SaveCampaignActivityRequest(
            CampaignId: campaign.Id, Subject: "Arama", Channel: "Phone", PlannedStart: DateTimeOffset.UtcNow, ActualStart: DateTimeOffset.UtcNow,
            Budget: 50m, ActualCost: 20m, Status: "Done"));
        await CreatedAsync<CampaignAudienceEntryDto>(client, Audience,
            new SaveCampaignAudienceEntryRequest(CampaignId: campaign.Id, Mode: "Include", TargetId: company.PartyId));
        await CreatedAsync<CampaignContentDto>(client, Contents, new SaveCampaignContentRequest(CampaignId: campaign.Id, Subject: "Konu", Body: "İlk sürüm"));
        await CreatedAsync<CampaignContentDto>(client, Contents, new SaveCampaignContentRequest(CampaignId: campaign.Id, Subject: "Konu", Body: "Son sürüm"));
        await CreatedAsync<CampaignProductDto>(client, "/api/marketing/campaign-products",
            new SaveCampaignProductRequest(CampaignId: campaign.Id, ProductId: product.Id));
        await CreatedAsync<CampaignDocumentDto>(client, "/api/marketing/campaign-documents",
            new SaveCampaignDocumentRequest(CampaignId: campaign.Id, SalesDocumentId: document.Id));
        return new Source(await GetAsync(client, campaign.Id), company.PartyId!.Value, product.Id, document.Id);
    }

    private static Task<HttpResponseMessage> CopyAsync(HttpClient client, Guid id, string code) =>
        client.PostAsJsonAsync($"{Campaigns}/{id}/copy", new CopyCampaignRequest("Kopya", code));

    private static async Task<CampaignCopyResult> CopiedAsync(HttpClient client, Guid id, string code)
    {
        var response = await CopyAsync(client, id, code);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CampaignCopyResult>())!;
    }

    private static async Task<List<T>> ListAsync<T>(HttpClient client, string url, Guid campaignId) =>
        (await client.GetFromJsonAsync<Page<T>>($"{url}?campaignId={campaignId}"))!.Items;

    private static async Task<CampaignDto> GetAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{id}"))!;

    private async Task<(int Campaigns, int Tasks, int Activities, int Entries)> CountsAsync(Guid tenantId)
    {
        Task<int> Count(string table) => factory.ScalarAsync<int>(tenantId, $"SELECT COUNT(*) FROM [marketing].[{table}] WHERE [TenantId] = @t", ("@t", tenantId));
        return (await Count("Campaigns"), await Count("CampaignTasks"), await Count("CampaignActivities"), await Count("CampaignAudienceEntries"));
    }

    private static async Task OkAsync(HttpResponseMessage response) =>
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage!.RequestUri}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");

    private static async Task<T> CreatedAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static Task<CampaignDto> CampaignAsync(HttpClient client, string code) =>
        CreatedAsync<CampaignDto>(client, Campaigns,
            new SaveCampaignRequest(Code: code, Name: $"Kampanya {code}", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact"));

    private async Task<(HttpClient Client, Modulix.Core.Platform.Tenant Tenant)> ManagerAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, MarketingModule.ModuleKey, enabled: true);
        return (await UserClientAsync(tenant, AllPermissions), tenant);
    }

    private async Task<HttpClient> UserClientAsync(Modulix.Core.Platform.Tenant tenant, string[] permissions)
    {
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, RecordScope.All, user);
        return await LoginAsync(user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
