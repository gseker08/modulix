using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Zamanlı ve yinelenen toplu silme (ADR-0072 uzantısı, PR 3b): iş zamanlayıcıdan ModuleJobRunner ile çağrılır (Jobs:WorkerEnabled kapalı). Sahibin yetkisiyle
/// silme (denetim kaydında kim = sahip), yineleme, her çalışmada yetki yeniden denetimi (durma nedenleri + e-posta), vakti gelmemiş iş, çift çalışmama,
/// üst sınır ve devam, tenant izolasyonu, saklama süresi temizliği, oluşturma doğrulaması.
/// </summary>
public class BulkDeleteScheduledTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Jobs = "/api/crm/bulk-deletes";
    private const string JobKey = "crm.bulk-delete";
    private const string CleanupKey = "crm.bulk-delete-cleanup";
    private const string AllActivities = "createdBefore=2099-01-01T00:00:00Z;";

    private static readonly string[] AdminPermissions =
    [
        BulkDeletesRun, BulkDeletesRead, ActivitiesRead, ActivitiesWrite, LeadsRead, LeadsCreate, LeadsUpdate, LeadsDelete,
    ];

    private sealed record Setup(Core.Platform.Tenant Tenant, ModulixUser Owner, HttpClient Client);

    // ---------------------------------------------------------------- Mutlu yol

    [Fact]
    public async Task A_due_job_deletes_records_as_the_owner_and_completes()
    {
        Setup s = await SetUpAsync();
        Guid[] ids = [await ActivityAsync(s.Client, "A1"), await ActivityAsync(s.Client, "A2"), await ActivityAsync(s.Client, "A3")];
        BulkDeleteJobDto job = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10);
        Assert.Equal("Scheduled", job.Status);
        Assert.Equal("Scheduled", job.Mode);

        await MakeDueAsync(s.Tenant.Id, job.Id);
        ModuleJobRun run = await TickAsync(s.Tenant.Id);

        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        Assert.Equal(0, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
        BulkDeleteJobDto after = (await s.Client.GetFromJsonAsync<BulkDeleteJobDto>($"{Jobs}/{job.Id}"))!;
        Assert.Equal("Completed", after.Status);
        Assert.Equal(3, after.TotalDeleted);
        Assert.Null(after.NextRunAt);
        BulkDeleteRunDto only = Assert.Single((await s.Client.GetFromJsonAsync<List<BulkDeleteRunDto>>($"{Jobs}/{job.Id}/runs"))!);
        Assert.Equal("Job", only.Mode);
        Assert.Equal(3, only.Deleted);

        // Silmenin denetim kaydında "kim" sahiptir (sistem kimliği değil), kaynak arka plan işidir.
        foreach (Guid id in ids)
        {
            Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id,
                "SELECT COUNT(*) FROM [core].[AuditLog] WHERE [RecordId] = @i AND [Action] = 3 AND [UserId] = @u AND [Source] = 2", ("@i", id), ("@u", s.Owner.Id)));
        }

        // Sahibe "çalıştı" e-postası (NotifyOwner açık): iş adı var, kayıt verisi yok.
        string body = await MailAsync(job.Id, "completed");
        Assert.Contains("Zamanlı temizlik", body);
        Assert.DoesNotContain("A1", body);
    }

    [Fact]
    public async Task A_recurring_job_reschedules_the_next_slot_after_a_run()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeleteJobDto job = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10, recurrence: "Daily");
        DateTimeOffset planned = DateTimeOffset.UtcNow.AddHours(-1);
        await MakeDueAsync(s.Tenant.Id, job.Id, planned);

        await TickAsync(s.Tenant.Id);

        BulkDeleteJobDto after = (await s.Client.GetFromJsonAsync<BulkDeleteJobDto>($"{Jobs}/{job.Id}"))!;
        Assert.Equal("Scheduled", after.Status);
        Assert.Equal(1, after.TotalDeleted);
        Assert.NotNull(after.NextRunAt);
        Assert.True(after.NextRunAt > DateTimeOffset.UtcNow);
        Assert.True(after.NextRunAt <= DateTimeOffset.UtcNow.AddDays(1).AddMinutes(1));
        Assert.Equal(planned.TimeOfDay.TotalMinutes, after.NextRunAt!.Value.ToUniversalTime().TimeOfDay.TotalMinutes, 1.0);

        // Yeni kayıt gelince bir sonraki yuvada silinir; vakti gelmeden iş dokunmaz.
        await ActivityAsync(s.Client, "A2");
        await TickAsync(s.Tenant.Id);
        Assert.Equal(1, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
        await MakeDueAsync(s.Tenant.Id, job.Id);
        await TickAsync(s.Tenant.Id);
        Assert.Equal(0, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
        Assert.Equal(2, (await s.Client.GetFromJsonAsync<List<BulkDeleteRunDto>>($"{Jobs}/{job.Id}/runs"))!.Count);
    }

    [Fact]
    public async Task A_job_that_is_not_yet_due_is_left_untouched()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeleteJobDto job = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10);

        await TickAsync(s.Tenant.Id);

        Assert.Equal(1, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
        BulkDeleteJobDto after = (await s.Client.GetFromJsonAsync<BulkDeleteJobDto>($"{Jobs}/{job.Id}"))!;
        Assert.Equal("Scheduled", after.Status);
        Assert.Equal(job.NextRunAt, after.NextRunAt);
        Assert.Empty((await s.Client.GetFromJsonAsync<List<BulkDeleteRunDto>>($"{Jobs}/{job.Id}/runs"))!);
    }

    [Fact]
    public async Task The_cap_leaves_a_remainder_that_continues_on_the_next_ticks_and_a_finished_job_does_not_run_twice()
    {
        Setup s = await SetUpAsync();
        for (int i = 0; i < 5; i++)
        {
            await ActivityAsync(s.Client, $"A{i}");
        }

        BulkDeleteJobDto job = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 2);
        await MakeDueAsync(s.Tenant.Id, job.Id);

        ModuleJobRun first = await TickAsync(s.Tenant.Id);
        Assert.True(first.Result!.HasMoreWork);
        Assert.Equal(3, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
        BulkDeleteJobDto afterFirst = (await s.Client.GetFromJsonAsync<BulkDeleteJobDto>($"{Jobs}/{job.Id}"))!;
        Assert.Equal("Scheduled", afterFirst.Status);
        Assert.True(afterFirst.NextRunAt <= DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Equal(0, await MailCountAsync(job.Id, "completed"));

        await TickAsync(s.Tenant.Id);
        ModuleJobRun third = await TickAsync(s.Tenant.Id);
        Assert.False(third.Result!.HasMoreWork);
        Assert.Equal(0, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
        Assert.Equal("Completed", (await s.Client.GetFromJsonAsync<BulkDeleteJobDto>($"{Jobs}/{job.Id}"))!.Status);
        Assert.Equal(1, await MailCountAsync(job.Id, "completed"));

        // Biten iş bir daha çalışmaz.
        await TickAsync(s.Tenant.Id);
        Assert.Equal(3, (await s.Client.GetFromJsonAsync<List<BulkDeleteRunDto>>($"{Jobs}/{job.Id}/runs"))!.Count);
    }

    [Fact]
    public async Task A_running_run_blocks_other_jobs_and_a_stale_one_is_reaped_with_the_job_stopped()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeleteJobDto blocker = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10, name: "Engel");
        BulkDeleteJobDto due = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10, name: "Sıradaki");
        await MakeDueAsync(s.Tenant.Id, due.Id);
        await InsertRunningRunAsync(s.Tenant.Id, blocker.Id, heartbeat: DateTimeOffset.UtcNow);
        await SetJobStatusAsync(s.Tenant.Id, blocker.Id, "Running");

        await TickAsync(s.Tenant.Id);

        // Canlı bir çalışma varken ikinci iş çalışmaz (tenant başına tek Running).
        Assert.Equal(1, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
        Assert.Equal("Scheduled", (await s.Client.GetFromJsonAsync<BulkDeleteJobDto>($"{Jobs}/{due.Id}"))!.Status);

        // 15 dakikadır canlılık işareti yok: çalışma devralınır, iş "stale" ile durur, sıradaki iş çalışır.
        await factory.ScalarAsync<int>(s.Tenant.Id,
            "UPDATE [crm].[BulkDeleteRuns] SET [LastHeartbeatAt] = @t WHERE [JobId] = @j; SELECT @@ROWCOUNT", ("@t", DateTimeOffset.UtcNow.AddMinutes(-20)), ("@j", blocker.Id));
        await TickAsync(s.Tenant.Id);

        BulkDeleteJobDto reaped = (await s.Client.GetFromJsonAsync<BulkDeleteJobDto>($"{Jobs}/{blocker.Id}"))!;
        Assert.Equal("Stopped", reaped.Status);
        Assert.Equal("stale", reaped.StopReason);
        Assert.Equal(0, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
        Assert.Equal("Completed", (await s.Client.GetFromJsonAsync<BulkDeleteJobDto>($"{Jobs}/{due.Id}"))!.Status);
    }

    // ---------------------------------------------------------------- Yetki yeniden denetimi

    [Fact]
    public async Task Losing_the_run_permission_stops_the_job_without_deleting_and_mails_the_owner()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeleteJobDto job = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10);
        await MakeDueAsync(s.Tenant.Id, job.Id);

        // Sahibin rolü daraltılır: okuma izni kalır, çalıştırma izni gider.
        await factory.CreateRoleAsync(s.Tenant.Id, [BulkDeletesRead, ActivitiesRead, ActivitiesWrite], s.Owner);
        await TickAsync(s.Tenant.Id);

        await AssertStoppedAsync(s, job.Id, "permission-lost", mail: true);
    }

    [Fact]
    public async Task Losing_the_type_delete_permission_stops_the_job_without_deleting_and_mails_the_owner()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeleteJobDto job = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10);
        await MakeDueAsync(s.Tenant.Id, job.Id);

        await factory.CreateRoleAsync(s.Tenant.Id, [BulkDeletesRun, BulkDeletesRead, ActivitiesRead], s.Owner);
        await TickAsync(s.Tenant.Id);

        await AssertStoppedAsync(s, job.Id, "permission-lost", mail: true);
    }

    [Fact]
    public async Task A_deactivated_owner_membership_stops_the_job_and_nothing_is_deleted()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeleteJobDto job = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10);
        await MakeDueAsync(s.Tenant.Id, job.Id);

        await factory.DisableMembershipAsync(s.Owner.Id, s.Tenant.Id);
        await TickAsync(s.Tenant.Id);

        // Etkin üye olmayan sahibe e-posta gönderilmez (alıcı yardımcısı yalnızca etkin üyeyi bulur).
        await AssertStoppedAsync(s, job.Id, "owner-not-active-member", mail: false);
    }

    [Fact]
    public async Task A_support_membership_is_not_an_active_owner()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeleteJobDto job = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10);
        await MakeDueAsync(s.Tenant.Id, job.Id);

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Memberships
                .Where(m => m.UserId == s.Owner.Id && m.TenantId == s.Tenant.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, Core.Platform.MembershipStatus.Support));
        }

        await TickAsync(s.Tenant.Id);

        // Alıcı yardımcısı (INotificationRecipients) destek üyeliğini de bulur: sahibe durma e-postası gider (içerikte kayıt verisi yok).
        await AssertStoppedAsync(s, job.Id, "owner-not-active-member", mail: true);
    }

    [Fact]
    public async Task A_read_only_license_stops_the_job_and_mails_the_owner()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeleteJobDto job = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10);
        await MakeDueAsync(s.Tenant.Id, job.Id);

        await factory.SetEntitlementEndAsync(s.Tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));
        await TickAsync(s.Tenant.Id);

        await AssertStoppedAsync(s, job.Id, "module-not-writable", mail: true);
    }

    [Fact]
    public async Task A_non_operational_tenant_stops_the_job_without_deleting()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeleteJobDto job = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10);
        await MakeDueAsync(s.Tenant.Id, job.Id);

        await factory.CloseTenantAsync(s.Tenant.Id);
        await TickAsync(s.Tenant.Id);

        Assert.Equal(1, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
        string? reason = await factory.ScalarAsync<string>(s.Tenant.Id, "SELECT [StopReason] FROM [crm].[BulkDeleteJobs] WHERE [Id] = @j", ("@j", job.Id));
        Assert.Equal("tenant-not-operational", reason);
        Assert.Equal("Stopped", await factory.ScalarAsync<string>(s.Tenant.Id, "SELECT [Status] FROM [crm].[BulkDeleteJobs] WHERE [Id] = @j", ("@j", job.Id)));
    }

    // ---------------------------------------------------------------- Tenant izolasyonu

    [Fact]
    public async Task A_tenants_job_never_deletes_another_tenants_records_and_its_tick_does_not_touch_the_other_job()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        await ActivityAsync(a.Client, "A1");
        await ActivityAsync(b.Client, "B1");
        BulkDeleteJobDto jobA = await CreateScheduledAsync(a.Client, AllActivities, maxPerRun: 10);
        BulkDeleteJobDto jobB = await CreateScheduledAsync(b.Client, AllActivities, maxPerRun: 10);
        await MakeDueAsync(a.Tenant.Id, jobA.Id);
        await MakeDueAsync(b.Tenant.Id, jobB.Id);

        // Yalnız B'nin turu: A'nın vakti gelmiş işi ve kayıtları olduğu gibi kalır.
        await TickAsync(b.Tenant.Id);

        Assert.Equal(1, await CountAsync(a.Tenant.Id, "[crm].[Activities]"));
        Assert.Equal(0, await CountAsync(b.Tenant.Id, "[crm].[Activities]"));
        Assert.Equal("Scheduled", (await a.Client.GetFromJsonAsync<BulkDeleteJobDto>($"{Jobs}/{jobA.Id}"))!.Status);
        Assert.Equal("Completed", (await b.Client.GetFromJsonAsync<BulkDeleteJobDto>($"{Jobs}/{jobB.Id}"))!.Status);

        await TickAsync(a.Tenant.Id);
        Assert.Equal(0, await CountAsync(a.Tenant.Id, "[crm].[Activities]"));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"{Jobs}/{jobA.Id}")).StatusCode);
    }

    // ---------------------------------------------------------------- Saklama

    [Fact]
    public async Task Retention_removes_old_runs_and_finished_jobs_but_keeps_recent_and_running_ones()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeleteJobDto oldJob = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10, name: "Eski");
        BulkDeleteJobDto recentJob = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10, name: "Yeni");
        BulkDeleteJobDto recurring = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10, recurrence: "Weekly", name: "Yinelenen");
        await MakeDueAsync(s.Tenant.Id, oldJob.Id);
        await TickAsync(s.Tenant.Id);
        await ActivityAsync(s.Client, "A2");
        await MakeDueAsync(s.Tenant.Id, recentJob.Id);
        await TickAsync(s.Tenant.Id);
        await ActivityAsync(s.Client, "A3");
        await MakeDueAsync(s.Tenant.Id, recurring.Id);
        await TickAsync(s.Tenant.Id);

        // Eski işi ve çalışmasını 100 gün geriye al; yinelenenin çalışmasını da (iş Scheduled kalır).
        DateTimeOffset old = DateTimeOffset.UtcNow.AddDays(-100);
        await factory.ScalarAsync<int>(s.Tenant.Id,
            "UPDATE [crm].[BulkDeleteRuns] SET [StartedAt] = @t, [FinishedAt] = @t WHERE [JobId] IN (@a, @c); SELECT @@ROWCOUNT", ("@t", old), ("@a", oldJob.Id), ("@c", recurring.Id));
        await factory.ScalarAsync<int>(s.Tenant.Id,
            "UPDATE [crm].[BulkDeleteJobs] SET [LastRunAt] = @t WHERE [Id] = @a; SELECT @@ROWCOUNT", ("@t", old), ("@a", oldJob.Id));

        ModuleJobRun run = await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(CleanupKey, s.Tenant.Id, CancellationToken.None);

        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteRuns] WHERE [JobId] = @j", ("@j", oldJob.Id)));
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteJobs] WHERE [Id] = @j", ("@j", oldJob.Id)));
        // Yeni iş ve çalışması durur; yinelenen işin eski çalışması gider ama işin kendisi (Scheduled) kalır.
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteRuns] WHERE [JobId] = @j", ("@j", recentJob.Id)));
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteJobs] WHERE [Id] = @j", ("@j", recentJob.Id)));
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteRuns] WHERE [JobId] = @j", ("@j", recurring.Id)));
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteJobs] WHERE [Id] = @j", ("@j", recurring.Id)));
    }

    // ---------------------------------------------------------------- Oluşturma doğrulaması ve yetki

    [Fact]
    public async Task Schedule_validation_rejects_a_near_first_run_a_wrong_typed_cap_and_inconsistent_modes()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeletePreviewDto preview = await PreviewAsync(s.Client, AllActivities);

        // İlk çalışma en az 5 dakika sonra olmalı (iş durdurulabilsin).
        await AssertInvalidAsync(s.Client, preview, "firstRunAt", mode: "Scheduled", first: DateTimeOffset.UtcNow.AddMinutes(2));
        await AssertInvalidAsync(s.Client, preview, "firstRunAt", mode: "Scheduled", first: null);
        await AssertInvalidAsync(s.Client, preview, "firstRunAt", mode: "Scheduled", first: DateTimeOffset.UtcNow.AddDays(400));
        // Zamanlı işte sayı değil çalışma başına sınır yazılır.
        await AssertInvalidAsync(s.Client, preview, "confirmedCount", mode: "Scheduled", first: DateTimeOffset.UtcNow.AddHours(1), confirmed: 1, maxPerRun: 10);
        // Hemen çalışan işte yineleme ya da ilk çalışma zamanı olmaz; bilinmeyen kip/yineleme.
        await AssertInvalidAsync(s.Client, preview, "recurrence", mode: "Now", recurrence: "Daily", confirmed: 1);
        await AssertInvalidAsync(s.Client, preview, "firstRunAt", mode: "Now", first: DateTimeOffset.UtcNow.AddHours(1), confirmed: 1);
        await AssertInvalidAsync(s.Client, preview, "mode", mode: "Weekly", confirmed: 1);
        await AssertInvalidAsync(s.Client, preview, "recurrence", mode: "Scheduled", recurrence: "Hourly", first: DateTimeOffset.UtcNow.AddHours(1), maxPerRun: 10, confirmed: 10);

        // Doğru istek (5 dakikadan uzak, sınır yazılmış) kabul edilir ve hiçbir kayıt silinmez.
        BulkDeleteJobDto created = await CreateScheduledAsync(s.Client, AllActivities, maxPerRun: 10, recurrence: "Monthly");
        Assert.Equal("Monthly", created.Recurrence);
        Assert.Equal(10, created.ConfirmedCount);
        Assert.Equal(1, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
    }

    [Fact]
    public async Task A_user_without_the_run_permission_cannot_create_a_scheduled_job()
    {
        Setup s = await SetUpAsync();
        await ActivityAsync(s.Client, "A1");
        BulkDeletePreviewDto preview = await PreviewAsync(s.Client, AllActivities);
        HttpClient reader = await AddClientAsync(s.Tenant, [BulkDeletesRead, ActivitiesRead, ActivitiesWrite]);

        HttpResponseMessage response = await reader.PostAsJsonAsync(Jobs, Request(preview, 10, 10, "Scheduled", "None", DateTimeOffset.UtcNow.AddHours(1)));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---------------------------------------------------------------- Yardımcılar

    private async Task AssertStoppedAsync(Setup s, Guid jobId, string reason, bool mail)
    {
        Assert.Equal(1, await CountAsync(s.Tenant.Id, "[crm].[Activities]"));
        Assert.Equal("Stopped", await factory.ScalarAsync<string>(s.Tenant.Id, "SELECT [Status] FROM [crm].[BulkDeleteJobs] WHERE [Id] = @j", ("@j", jobId)));
        Assert.Equal(reason, await factory.ScalarAsync<string>(s.Tenant.Id, "SELECT [StopReason] FROM [crm].[BulkDeleteJobs] WHERE [Id] = @j", ("@j", jobId)));
        Assert.Null(await factory.ScalarAsync<DateTimeOffset?>(s.Tenant.Id, "SELECT [NextRunAt] FROM [crm].[BulkDeleteJobs] WHERE [Id] = @j", ("@j", jobId)));
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteRuns] WHERE [JobId] = @j", ("@j", jobId)));
        Assert.Equal(mail ? 1 : 0, await MailCountAsync(jobId, "stopped"));
        if (mail)
        {
            string body = await MailAsync(jobId, "stopped");
            Assert.Contains("Zamanlı temizlik", body);
            Assert.DoesNotContain("A1", body);
        }
    }

    private async Task<Setup> SetUpAsync()
    {
        Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, AdminPermissions, admin);
        return new Setup(tenant, admin, await LoginAsync(admin.Email!));
    }

    private async Task<HttpClient> AddClientAsync(Core.Platform.Tenant tenant, string[] permissions)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, user);
        return await LoginAsync(user.Email!);
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        HttpClient client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private Task<ModuleJobRun> TickAsync(Guid tenantId) =>
        factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(JobKey, tenantId, CancellationToken.None);

    private Task<int> CountAsync(Guid tenantId, string table) => factory.ScalarAsync<int>(tenantId, $"SELECT COUNT(*) FROM {table}");

    private async Task MakeDueAsync(Guid tenantId, Guid jobId, DateTimeOffset? at = null) =>
        Assert.Equal(1, await factory.ScalarAsync<int>(tenantId,
            "UPDATE [crm].[BulkDeleteJobs] SET [NextRunAt] = @t WHERE [Id] = @j; SELECT @@ROWCOUNT", ("@t", at ?? DateTimeOffset.UtcNow.AddMinutes(-1)), ("@j", jobId)));

    private async Task SetJobStatusAsync(Guid tenantId, Guid jobId, string status) =>
        Assert.Equal(1, await factory.ScalarAsync<int>(tenantId,
            "UPDATE [crm].[BulkDeleteJobs] SET [Status] = @s WHERE [Id] = @j; SELECT @@ROWCOUNT", ("@s", status), ("@j", jobId)));

    private async Task InsertRunningRunAsync(Guid tenantId, Guid jobId, DateTimeOffset heartbeat) =>
        Assert.Equal(1, await factory.ScalarAsync<int>(tenantId, """
            INSERT INTO [crm].[BulkDeleteRuns] ([Id], [JobId], [Slot], [Status], [StartedAt], [LastHeartbeatAt], [Matched], [Deleted], [Skipped], [Failed], [Remaining], [Mode],
                [TenantId], [CreatedAt], [UpdatedAt], [Version])
            VALUES (NEWID(), @j, @h, N'Running', @h, @h, 0, 0, 0, 0, 0, N'Job', @tenant, @h, @h, 1);
            SELECT @@ROWCOUNT
            """, ("@j", jobId), ("@h", heartbeat), ("@tenant", tenantId)));

    private async Task<int> MailCountAsync(Guid jobId, string kind)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        string reference = $"crm.bulk-delete:{jobId:N}:{kind}";
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking().CountAsync(e => e.Reference == reference);
    }

    private async Task<string> MailAsync(Guid jobId, string kind)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        string reference = $"crm.bulk-delete:{jobId:N}:{kind}";
        var mail = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking().SingleAsync(e => e.Reference == reference);
        return mail.Subject + "\n" + mail.HtmlBody + "\n" + mail.TextBody;
    }

    private static async Task<Guid> ActivityAsync(HttpClient client, string subject)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/activities", new SaveActivityRequest(subject));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ActivityDto>())!.Id;
    }

    private static async Task<BulkDeletePreviewDto> PreviewAsync(HttpClient client, string criteria)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"{Jobs}/preview", new BulkDeletePreviewRequest("activity", criteria, null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<BulkDeletePreviewDto>())!;
    }

    private static CreateBulkDeleteRequest Request(
        BulkDeletePreviewDto preview, int maxPerRun, int confirmed, string mode, string recurrence, DateTimeOffset? first, string name = "Zamanlı temizlik") =>
        new(name, preview.EntityType, preview.Criteria, preview.AgeMonths, maxPerRun, confirmed, preview.CriteriaHash, true, mode, recurrence, first);

    private static async Task<BulkDeleteJobDto> CreateScheduledAsync(
        HttpClient client, string criteria, int maxPerRun, string recurrence = "None", string name = "Zamanlı temizlik")
    {
        BulkDeletePreviewDto preview = await PreviewAsync(client, criteria);
        HttpResponseMessage response = await client.PostAsJsonAsync(Jobs, Request(preview, maxPerRun, maxPerRun, "Scheduled", recurrence, DateTimeOffset.UtcNow.AddMinutes(10), name));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<BulkDeleteJobDto>())!;
    }

    private static async Task AssertInvalidAsync(
        HttpClient client, BulkDeletePreviewDto preview, string field, string mode, string recurrence = "None", DateTimeOffset? first = null, int confirmed = 10, int maxPerRun = 10)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Jobs, Request(preview, maxPerRun, confirmed, mode, recurrence, first));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{field}: {response.StatusCode}: {body}");
        Assert.Contains($"\"{field}\"", body);
    }
}
