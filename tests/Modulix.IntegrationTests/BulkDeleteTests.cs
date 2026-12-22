using System.Net;
using System.Net.Http.Json;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Toplu silme (ADR-0072 uzantısı, PR 3a): önizleme, oluşturma, hemen çalıştırma, durdurma, silme. Mutlu yol (kayıtlar, sonuç satırları, denetim, olay),
/// doğrulama (boş ölçüt, bilinmeyen süzgeç, yanlış sayı, özet uyuşmazlığı, sınır, sıfır eşleşme), bayat önizleme, eşzamanlı çalışma 409, kayıt başına yalıtım,
/// dönüştürülmüş müşteri adayı, tenant izolasyonu, yetki, kapsam, salt okunur lisans.
/// </summary>
public class BulkDeleteTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Jobs = "/api/crm/bulk-deletes";
    private const string AllActivities = "createdBefore=2099-01-01T00:00:00Z;";

    private static readonly string[] AdminPermissions =
    [
        BulkDeletesRun, BulkDeletesRead, ActivitiesRead, ActivitiesWrite, LeadsRead, LeadsCreate, LeadsUpdate, LeadsDelete,
    ];

    [Fact]
    public async Task Activities_and_leads_are_deleted_with_items_audit_and_outbox()
    {
        Setup s = await SetUpAsync();
        Guid[] activities = [await ActivityAsync(s.Admin, "A1"), await ActivityAsync(s.Admin, "A2"), await ActivityAsync(s.Admin, "A3")];
        Guid[] leads = [await LeadAsync(s.Admin, "Aday 1"), await LeadAsync(s.Admin, "Aday 2")];

        BulkDeleteJobDto job = await CreateJobAsync(s.Admin, "activity", AllActivities, 3);
        Assert.Equal("Draft", job.Status);
        BulkDeleteRunResultDto result = await RunAsync(s.Admin, job.Id);

        Assert.Equal("Completed", result.Job.Status);
        Assert.Equal(3, result.Run.Deleted);
        Assert.Equal(0, result.Run.Remaining);
        Assert.Equal(3, result.Job.TotalDeleted);
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Equal(2, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Leads]"));
        Assert.Equal(3, await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[BulkDeleteRunItems] WHERE [RunId] = @r AND [Outcome] = N'Deleted'", ("@r", result.Run.Id)));
        foreach (Guid id in activities)
        {
            Assert.True(await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [core].[AuditLog] WHERE [RecordId] = @i", ("@i", id)) >= 2);
            Assert.True(await factory.ScalarAsync<int>(null, "SELECT COUNT(*) FROM [platform].[OutboxMessages] WHERE [RecordId] = @i AND [EventType] LIKE N'%deleted%'",
                ("@i", id)) >= 1);
        }

        // Müşteri adayları ayrı işle silinir (silme izni lead türünün iznidir).
        BulkDeleteJobDto leadJob = await CreateJobAsync(s.Admin, "lead", "priority=Normal;", 2);
        BulkDeleteRunResultDto leadResult = await RunAsync(s.Admin, leadJob.Id);
        Assert.Equal(2, leadResult.Run.Deleted);
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Leads]"));
        Assert.All(leads, id => Assert.True(id != Guid.Empty));

        List<BulkDeleteRunDto> runs = (await s.Admin.GetFromJsonAsync<List<BulkDeleteRunDto>>($"{Jobs}/{job.Id}/runs"))!;
        Assert.Equal(result.Run.Id, Assert.Single(runs).Id);
        BulkDeleteListDto list = (await s.Admin.GetFromJsonAsync<BulkDeleteListDto>($"{Jobs}?tab=completed"))!;
        Assert.Equal(2, list.TotalCount);
    }

    [Fact]
    public async Task Preview_counts_samples_and_returns_a_hash()
    {
        Setup s = await SetUpAsync();
        for (int i = 0; i < 25; i++)
        {
            await ActivityAsync(s.Admin, $"Aktivite {i}");
        }

        BulkDeletePreviewDto preview = await PreviewAsync(s.Admin, "activity", AllActivities);

        Assert.Equal(25, preview.Count);
        Assert.Equal(20, preview.Samples.Count);
        Assert.Equal(64, preview.CriteriaHash.Length);
        Assert.Equal(25, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task Invalid_requests_are_rejected_with_422()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Admin, "A1");
        BulkDeletePreviewDto preview = await PreviewAsync(s.Admin, "activity", AllActivities);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Admin.PostAsJsonAsync($"{Jobs}/preview", new BulkDeletePreviewRequest("activity", null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Admin.PostAsJsonAsync($"{Jobs}/preview", new BulkDeletePreviewRequest("activity", "nope=1;", null))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Admin.PostAsJsonAsync($"{Jobs}/preview", new BulkDeletePreviewRequest("company", "status=New;", null))).StatusCode);

        // Yanlış yazılı sayı, uyuşmayan özet, sınır dışı çalışma başına kayıt, sıfır eşleşme, boş ad.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Create(s.Admin, "x", preview, confirmed: 2)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Create(s.Admin, "x", preview with { CriteriaHash = new string('a', 64) })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Create(s.Admin, "x", preview, maxPerRun: 5001)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Create(s.Admin, "x", preview, maxPerRun: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Create(s.Admin, " ", preview)).StatusCode);
        BulkDeletePreviewDto none = await PreviewAsync(s.Admin, "activity", "status=Cancelled;priority=High;");
        Assert.Equal(0, none.Count);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Create(s.Admin, "x", none, confirmed: 0)).StatusCode);
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteJobs]"));
    }

    [Fact]
    public async Task A_job_whose_criteria_grew_after_confirmation_stops_and_deletes_nothing()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Admin, "A1");
        await ActivityAsync(s.Admin, "A2");
        BulkDeleteJobDto job = await CreateJobAsync(s.Admin, "activity", AllActivities, 2);
        await ActivityAsync(s.Admin, "A3");

        BulkDeleteRunResultDto result = await RunAsync(s.Admin, job.Id);

        Assert.Equal("Stopped", result.Job.Status);
        Assert.Equal("criteria-grew", result.Job.StopReason);
        Assert.Equal("Stopped", result.Run.Status);
        Assert.Equal(0, result.Run.Deleted);
        Assert.Equal(3, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task A_run_while_another_is_running_returns_409_and_a_stale_one_is_taken_over()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Admin, "A1");
        BulkDeleteJobDto job = await CreateJobAsync(s.Admin, "activity", AllActivities, 1);
        BulkDeleteJobDto other = await CreateJobAsync(s.Admin, "activity", AllActivities, 1);
        Guid running = Guid.NewGuid();
        await factory.ScalarAsync<int>(s.Tenant.Id, """
            INSERT INTO [crm].[BulkDeleteRuns] ([Id],[JobId],[Slot],[Status],[StartedAt],[LastHeartbeatAt],[Matched],[Deleted],[Skipped],[Failed],[Remaining],[Mode],[TenantId],[CreatedAt],[UpdatedAt],[Version])
            VALUES (@r, @j, SYSDATETIMEOFFSET(), N'Running', SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 0,0,0,0,0, N'Api', @t, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1);
            SELECT 1;
            """, ("@r", running), ("@j", other.Id), ("@t", s.Tenant.Id));

        Assert.Equal(HttpStatusCode.Conflict, (await s.Admin.PostAsync($"{Jobs}/{job.Id}/run", null)).StatusCode);
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));

        // 15 dakikadır canlılık işareti yok: çalışma bayat sayılır, Failed olur ve yeni çalışma yürür.
        await factory.ScalarAsync<int>(s.Tenant.Id, "UPDATE [crm].[BulkDeleteRuns] SET [LastHeartbeatAt] = DATEADD(minute, -20, SYSDATETIMEOFFSET()) WHERE [Id] = @r; SELECT 1;",
            ("@r", running));
        BulkDeleteRunResultDto result = await RunAsync(s.Admin, job.Id);
        Assert.Equal(1, result.Run.Deleted);
        Assert.Equal("Failed", await factory.ScalarAsync<string>(s.Tenant.Id, "SELECT [Status] FROM [crm].[BulkDeleteRuns] WHERE [Id] = @r", ("@r", running)));
    }

    [Fact]
    public async Task One_record_that_cannot_be_deleted_is_skipped_and_the_others_are_deleted()
    {
        Setup s = await SetUpAsync();
        Guid withDependents = await LeadAsync(s.Admin, "Bağlı aday");
        await ActivityAsync(s.Admin, "Bağlı aktivite", leadId: withDependents);
        await LeadAsync(s.Admin, "Serbest 1");
        await LeadAsync(s.Admin, "Serbest 2");

        BulkDeleteJobDto job = await CreateJobAsync(s.Admin, "lead", "priority=Normal;", 3);
        BulkDeleteRunResultDto result = await RunAsync(s.Admin, job.Id);

        Assert.Equal(2, result.Run.Deleted);
        Assert.Equal(1, result.Run.Skipped);
        Assert.Equal(0, result.Run.Failed);
        Assert.Equal("has-dependents", await factory.ScalarAsync<string>(s.Tenant.Id,
            "SELECT [ReasonCode] FROM [crm].[BulkDeleteRunItems] WHERE [RunId] = @r AND [Outcome] = N'Skipped'", ("@r", result.Run.Id)));
        Assert.Equal(withDependents, await factory.ScalarAsync<Guid>(s.Tenant.Id, "SELECT [Id] FROM [crm].[Leads]"));
    }

    [Fact]
    public async Task Converted_leads_are_not_deleted_and_are_reported_in_the_preview()
    {
        Setup s = await SetUpAsync();
        Guid converted = await LeadAsync(s.Admin, "Dönüşmüş");
        await LeadAsync(s.Admin, "Açık");
        await factory.ScalarAsync<int>(s.Tenant.Id, "UPDATE [crm].[Leads] SET [Status] = N'Converted' WHERE [Id] = @i; SELECT 1;", ("@i", converted));

        BulkDeletePreviewDto preview = await PreviewAsync(s.Admin, "lead", "priority=Normal;");
        Assert.Equal(1, preview.Count);
        Assert.Equal(1, preview.ConvertedSkipCount);

        BulkDeleteJobDto job = await CreateJobAsync(s.Admin, "lead", "priority=Normal;", 1);
        BulkDeleteRunResultDto result = await RunAsync(s.Admin, job.Id);
        Assert.Equal(1, result.Run.Deleted);
        Assert.Equal(converted, await factory.ScalarAsync<Guid>(s.Tenant.Id, "SELECT [Id] FROM [crm].[Leads]"));
    }

    [Fact]
    public async Task Another_tenant_cannot_see_run_stop_or_delete_the_job_and_counts_exclude_its_data()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        await ActivityAsync(a.Admin, "A tenant");
        await ActivityAsync(b.Admin, "B tenant 1");
        await ActivityAsync(b.Admin, "B tenant 2");
        BulkDeleteJobDto job = await CreateJobAsync(a.Admin, "activity", AllActivities, 1);

        Assert.Equal(1, (await PreviewAsync(a.Admin, "activity", AllActivities)).Count);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Jobs}/{job.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Jobs}/{job.Id}/runs")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"{Jobs}/{job.Id}/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"{Jobs}/{job.Id}/stop", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.DeleteAsync($"{Jobs}/{job.Id}")).StatusCode);
        Assert.DoesNotContain((await b.Admin.GetFromJsonAsync<BulkDeleteListDto>(Jobs))!.Items, j => j.Id == job.Id);

        await RunAsync(a.Admin, job.Id);
        Assert.Equal(2, await factory.ScalarAsync<int>(b.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task Run_and_delete_permissions_are_enforced()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Admin, "A1");
        await LeadAsync(s.Admin, "Aday");
        BulkDeletePreviewDto preview = await PreviewAsync(s.Admin, "activity", AllActivities);
        BulkDeleteJobDto job = await CreateJobAsync(s.Admin, "activity", AllActivities, 1);

        HttpClient nobody = await AddClientAsync(s.Tenant, [ActivitiesRead, LeadsRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync(Jobs)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.PostAsJsonAsync($"{Jobs}/preview", new BulkDeletePreviewRequest("activity", AllActivities, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Create(nobody, "x", preview)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.PostAsync($"{Jobs}/{job.Id}/run", null)).StatusCode);

        HttpClient reader = await AddClientAsync(s.Tenant, [BulkDeletesRead]);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Jobs}/{job.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{Jobs}/{job.Id}/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{Jobs}/{job.Id}/stop", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Jobs}/{job.Id}")).StatusCode);

        // Çalıştırma izni var ama türün silme izni yok: önizleme, oluşturma 403; müşteri adayı türü crm.leads.delete ister.
        HttpClient runner = await AddClientAsync(s.Tenant, [BulkDeletesRun, ActivitiesRead, LeadsRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await runner.PostAsJsonAsync($"{Jobs}/preview", new BulkDeletePreviewRequest("activity", AllActivities, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await runner.PostAsJsonAsync($"{Jobs}/preview", new BulkDeletePreviewRequest("lead", "priority=Normal;", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Create(runner, "x", preview)).StatusCode);

        // Yalnızca çalıştırma izni olan, diğer kullanıcının işini görmez, çalıştıramaz.
        HttpClient leadRunner = await AddClientAsync(s.Tenant, [BulkDeletesRun, LeadsRead, LeadsDelete]);
        Assert.DoesNotContain((await leadRunner.GetFromJsonAsync<BulkDeleteListDto>(Jobs))!.Items, j => j.Id == job.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await leadRunner.GetAsync($"{Jobs}/{job.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await leadRunner.PostAsync($"{Jobs}/{job.Id}/run", null)).StatusCode);

        // Okuma izni olan görür ama sahibi değilse çalıştıramaz.
        HttpClient admin2 = await AddClientAsync(s.Tenant, AdminPermissions);
        Assert.Equal(HttpStatusCode.OK, (await admin2.GetAsync($"{Jobs}/{job.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin2.PostAsync($"{Jobs}/{job.Id}/run", null)).StatusCode);
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task Records_outside_the_callers_write_scope_are_skipped()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Admin, "Yönetici aktivitesi");
        HttpClient rep = await AddClientAsync(s.Tenant, [BulkDeletesRun, ActivitiesRead, ActivitiesWrite], RecordScope.Own);
        await ActivityAsync(rep, "Temsilci aktivitesi");

        BulkDeletePreviewDto preview = await PreviewAsync(rep, "activity", AllActivities);
        Assert.Equal(1, preview.Count);
        BulkDeleteJobDto job = await CreateJobAsync(rep, "activity", AllActivities, 1);
        BulkDeleteRunResultDto result = await RunAsync(rep, job.Id);

        Assert.Equal(1, result.Run.Deleted);
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task A_stopped_job_cannot_run_and_a_finished_job_can_be_deleted()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Admin, "A1");
        BulkDeleteJobDto job = await CreateJobAsync(s.Admin, "activity", AllActivities, 1);

        HttpResponseMessage stop = await s.Admin.PostAsync($"{Jobs}/{job.Id}/stop", null);
        Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        Assert.Equal("Stopped", (await stop.Content.ReadFromJsonAsync<BulkDeleteJobDto>())!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Admin.PostAsync($"{Jobs}/{job.Id}/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Admin.PostAsync($"{Jobs}/{job.Id}/stop", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await s.Admin.DeleteAsync($"{Jobs}/{job.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Admin.GetAsync($"{Jobs}/{job.Id}")).StatusCode);
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task A_read_only_license_blocks_create_and_run_but_keeps_preview_and_reading()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Admin, "A1");
        BulkDeletePreviewDto preview = await PreviewAsync(s.Admin, "activity", AllActivities);
        BulkDeleteJobDto job = await CreateJobAsync(s.Admin, "activity", AllActivities, 1);

        await factory.SetEntitlementEndAsync(s.Tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));

        Assert.Equal(HttpStatusCode.Forbidden, (await Create(s.Admin, "x", preview)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Admin.PostAsync($"{Jobs}/{job.Id}/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Admin.PostAsJsonAsync($"{Jobs}/preview", new BulkDeletePreviewRequest("activity", AllActivities, null))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Admin.GetAsync($"{Jobs}/{job.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Admin.GetAsync(Jobs)).StatusCode);
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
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

    private static async Task<Guid> ActivityAsync(HttpClient client, string subject, Guid? leadId = null)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/activities", new SaveActivityRequest(subject, LeadId: leadId));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ActivityDto>())!.Id;
    }

    private static async Task<Guid> LeadAsync(HttpClient client, string subject)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest(subject, LastName: "Silinecek"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<LeadDto>())!.Id;
    }

    private static async Task<BulkDeletePreviewDto> PreviewAsync(HttpClient client, string type, string criteria)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"{Jobs}/preview", new BulkDeletePreviewRequest(type, criteria, null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<BulkDeletePreviewDto>())!;
    }

    private static Task<HttpResponseMessage> Create(HttpClient client, string name, BulkDeletePreviewDto preview, int? confirmed = null, int maxPerRun = 1000) =>
        client.PostAsJsonAsync(Jobs, new CreateBulkDeleteRequest(
            name, preview.EntityType, preview.Criteria, preview.AgeMonths, maxPerRun, confirmed ?? preview.Count, preview.CriteriaHash));

    private static async Task<BulkDeleteJobDto> CreateJobAsync(HttpClient client, string type, string criteria, int confirmed)
    {
        BulkDeletePreviewDto preview = await PreviewAsync(client, type, criteria);
        Assert.Equal(confirmed, preview.Count);
        HttpResponseMessage response = await Create(client, "Temizlik", preview);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<BulkDeleteJobDto>())!;
    }

    private static async Task<BulkDeleteRunResultDto> RunAsync(HttpClient client, Guid id)
    {
        HttpResponseMessage response = await client.PostAsync($"{Jobs}/{id}/run", null);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<BulkDeleteRunResultDto>())!;
    }
}
