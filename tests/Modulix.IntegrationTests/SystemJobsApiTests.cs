using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Jobs;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Jobs;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Jobs;
using Modulix.Shared.Records;
using static Modulix.Core.Modules.CoreModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Sistem işleri API'si (/api/system-jobs): liste, duraklat/sürdür, şimdi çalıştır, çalışma geçmişi, CSV ve geçmişi temizleme.
/// Mutlu yol, doğrulama (404/409/429/400), tenant izolasyonu ve yetki (okuma / yönetim) ayrı sınanır.
/// </summary>
public sealed class SystemJobsApiTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Base = "/api/system-jobs";
    private const string PausableJob = "core.exchange-rates";
    private const string CleanupJob = JobHistoryCleanupJob.JobKey;
    private const string AuditKey = "core.system-job";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Env(Tenant Tenant, HttpClient Manager);

    // ---- Mutlu yol ----

    [Fact]
    public async Task Manager_lists_pauses_resumes_runs_exports_and_clears_history()
    {
        Env env = await NewEnvAsync();

        PagedResult<SystemJobDto> list = await GetAsync<PagedResult<SystemJobDto>>(env.Manager, $"{Base}?pageSize=100");
        SystemJobDto exchange = Assert.Single(list.Items, j => j.Key == PausableJob);
        Assert.Equal("sysjobs.job.core.exchange-rates", exchange.DisplayNameKey);
        Assert.Equal("core", exchange.ModuleKey);
        Assert.Equal(SystemJobStatuses.Active, exchange.Status);
        Assert.True(exchange.Pausable);
        Assert.True(exchange.IntervalSeconds >= 30);
        Assert.False(Assert.Single(list.Items, j => j.Key == CleanupJob).Pausable);

        // Duraklat -> liste durumu "paused", sürdür -> "active". Aynı isteği yinelemek hata değildir.
        var paused = await env.Manager.PostAsync($"{Base}/{PausableJob}/pause", null);
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        Assert.Equal(SystemJobStatuses.Paused, (await paused.Content.ReadFromJsonAsync<SystemJobDto>(Json))!.Status);
        Assert.Equal(HttpStatusCode.OK, (await env.Manager.PostAsync($"{Base}/{PausableJob}/pause", null)).StatusCode);
        Assert.Equal(SystemJobStatuses.Paused, await StatusOfAsync(env.Manager, PausableJob));
        Assert.Null(Assert.Single((await GetAsync<PagedResult<SystemJobDto>>(env.Manager, $"{Base}?status=paused")).Items).NextRunApprox);

        var resumed = await env.Manager.PostAsync($"{Base}/{PausableJob}/resume", null);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.Equal(SystemJobStatuses.Active, (await resumed.Content.ReadFromJsonAsync<SystemJobDto>(Json))!.Status);
        Assert.Equal(HttpStatusCode.OK, (await env.Manager.PostAsync($"{Base}/{PausableJob}/resume", null)).StatusCode);

        // Şimdi çalıştır: Manual satırı yazılır.
        var run = await env.Manager.PostAsync($"{Base}/{CleanupJob}/run", null);
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        SystemJobRunResultDto result = (await run.Content.ReadFromJsonAsync<SystemJobRunResultDto>(Json))!;
        Assert.Equal(SystemJobRunValues.Completed, result.Status);
        Assert.False(result.Accepted);

        PagedResult<SystemJobRunDto> runs = await GetAsync<PagedResult<SystemJobRunDto>>(env.Manager, $"{Base}/runs");
        SystemJobRunDto row = Assert.Single(runs.Items);
        Assert.Equal(CleanupJob, row.JobKey);
        Assert.Equal(SystemJobRunValues.Manual, row.Trigger);
        Assert.Equal(SystemJobRunValues.Completed, row.Status);
        Assert.Single((await GetAsync<PagedResult<SystemJobRunDto>>(env.Manager, $"{Base}/runs?job={CleanupJob}&result=completed")).Items);
        Assert.Empty((await GetAsync<PagedResult<SystemJobRunDto>>(env.Manager, $"{Base}/runs?result=failed")).Items);
        string future = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(1).ToString("O"));
        Assert.Empty((await GetAsync<PagedResult<SystemJobRunDto>>(env.Manager, $"{Base}/runs?from={future}")).Items);

        // CSV: BOM, noktalı virgül, iş anahtarı satırda.
        var csv = await env.Manager.GetAsync($"{Base}/runs.csv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        byte[] bytes = await csv.Content.ReadAsByteArrayAsync();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        string text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains(CleanupJob, text);
        Assert.Contains(';', text);

        // Geçmişi temizle: satırlar gider, duraklatma bayrağı kalır.
        await env.Manager.PostAsync($"{Base}/{PausableJob}/pause", null);
        var cleared = await env.Manager.DeleteAsync($"{Base}/runs");
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal(1, (await cleared.Content.ReadFromJsonAsync<ClearJobHistoryResultDto>(Json))!.Deleted);
        Assert.Empty((await GetAsync<PagedResult<SystemJobRunDto>>(env.Manager, $"{Base}/runs")).Items);
        Assert.Equal(SystemJobStatuses.Paused, await StatusOfAsync(env.Manager, PausableJob));

        // Denetim kaydı: duraklat, sürdür, çalıştır, dışa aktar ve temizle yazıldı (yinelenen duraklat/sürdür yazılmadı).
        using IServiceScope scope = factory.OpenScope(env.Tenant.Id);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var audit = await db.AuditLog.AsNoTracking().Where(a => a.EntityKey == AuditKey).ToListAsync();
        Assert.Equal(6, audit.Count);
    }

    // ---- Doğrulama ----

    [Fact]
    public async Task Unknown_job_returns_404_and_not_pausable_job_returns_409()
    {
        Env env = await NewEnvAsync();

        foreach (string action in new[] { "pause", "resume", "run" })
        {
            var missing = await env.Manager.PostAsync($"{Base}/no.such-job/{action}", null);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal("not-found", await CodeAsync(missing));
        }

        foreach (string action in new[] { "pause", "resume" })
        {
            var notPausable = await env.Manager.PostAsync($"{Base}/{CleanupJob}/{action}", null);
            Assert.Equal(HttpStatusCode.Conflict, notPausable.StatusCode);
            Assert.Equal("not-pausable", await CodeAsync(notPausable));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await env.Manager.GetAsync($"{Base}?status=bogus")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await env.Manager.GetAsync($"{Base}/runs?result=bogus")).StatusCode);
    }

    [Fact]
    public async Task Running_a_paused_job_returns_409_until_it_is_resumed()
    {
        Env env = await NewEnvAsync();
        await env.Manager.PostAsync($"{Base}/{PausableJob}/pause", null);

        var blocked = await env.Manager.PostAsync($"{Base}/{PausableJob}/run", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("paused", await CodeAsync(blocked));
        Assert.Empty((await GetAsync<PagedResult<SystemJobRunDto>>(env.Manager, $"{Base}/runs")).Items);
    }

    [Fact]
    public async Task Manual_runs_are_limited_per_job_and_per_tenant_from_the_database()
    {
        Env env = await NewEnvAsync();

        Assert.Equal(HttpStatusCode.OK, (await env.Manager.PostAsync($"{Base}/{CleanupJob}/run", null)).StatusCode);
        var again = await env.Manager.PostAsync($"{Base}/{CleanupJob}/run", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
        Assert.Equal("job-rate-limited", await CodeAsync(again));

        // Firma sınırı: son 5 dakikada 10 elle çalıştırma varsa başka iş de reddedilir.
        Env other = await NewEnvAsync();
        using (IServiceScope scope = factory.OpenScope(other.Tenant.Id))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            for (int i = 0; i < 10; i++)
            {
                db.JobRuns.Add(new JobRun
                {
                    Id = Guid.NewGuid(), JobKey = $"x.job{i}", StartedAt = DateTimeOffset.UtcNow.AddMinutes(-2), Status = JobRunStatus.Completed,
                    Trigger = ModuleJobTrigger.Manual,
                });
            }

            await db.SaveChangesAsync();
        }

        var limited = await other.Manager.PostAsync($"{Base}/{CleanupJob}/run", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("tenant-rate-limited", await CodeAsync(limited));
    }

    [Fact]
    public async Task A_job_turned_off_by_the_platform_cannot_be_paused_resumed_or_run()
    {
        Env env = await NewEnvAsync();
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting($"Jobs:{PausableJob}:Enabled", "false"));
        using HttpClient client = await LoginAsync(host, env.Tenant, [ManageJobs]);

        SystemJobDto job = Assert.Single((await GetAsync<PagedResult<SystemJobDto>>(client, $"{Base}?pageSize=100")).Items, j => j.Key == PausableJob);
        Assert.Equal(SystemJobStatuses.PlatformOff, job.Status);
        Assert.True(job.PlatformDisabled);
        Assert.Null(job.NextRunApprox);

        foreach (string action in new[] { "pause", "resume", "run" })
        {
            var response = await client.PostAsync($"{Base}/{PausableJob}/{action}", null);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("platform-disabled", await CodeAsync(response));
        }
    }

    [Fact]
    public async Task A_job_of_a_module_that_is_closed_for_the_tenant_is_hidden_and_returns_404()
    {
        Env env = await NewEnvAsync();
        await factory.SetModuleAsync(env.Tenant.Id, "crm", enabled: false);
        Assert.DoesNotContain((await GetAsync<PagedResult<SystemJobDto>>(env.Manager, $"{Base}?pageSize=100")).Items, j => j.ModuleKey == "crm");
        Assert.Equal(HttpStatusCode.NotFound, (await env.Manager.PostAsync($"{Base}/crm.quote-expiry/pause", null)).StatusCode);

        await factory.SetModuleAsync(env.Tenant.Id, "crm", enabled: true);
        Assert.Contains((await GetAsync<PagedResult<SystemJobDto>>(env.Manager, $"{Base}?pageSize=100")).Items, j => j.Key == "crm.quote-expiry");
        Assert.Equal(HttpStatusCode.OK, (await env.Manager.PostAsync($"{Base}/crm.quote-expiry/pause", null)).StatusCode);
    }

    // ---- Tenant izolasyonu ----

    [Fact]
    public async Task One_tenant_cannot_see_pause_or_clear_the_others_jobs_and_history()
    {
        Env a = await NewEnvAsync();
        Env b = await NewEnvAsync();

        // A duraklatır ve çalıştırır; tenant bilgisi başlık ve gövdeyle B'yi göstermeye çalışsa da oturum tenant'ı geçerlidir.
        using var pause = new HttpRequestMessage(HttpMethod.Post, $"{Base}/{PausableJob}/pause")
        {
            Content = JsonContent.Create(new { tenantId = b.Tenant.Id }),
        };
        pause.Headers.Add("X-Tenant-Id", b.Tenant.Id.ToString());
        Assert.Equal(HttpStatusCode.OK, (await a.Manager.SendAsync(pause)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.Manager.PostAsync($"{Base}/{CleanupJob}/run", null)).StatusCode);

        Assert.Equal(SystemJobStatuses.Paused, await StatusOfAsync(a.Manager, PausableJob));
        Assert.Equal(SystemJobStatuses.Active, await StatusOfAsync(b.Manager, PausableJob));
        Assert.Empty((await GetAsync<PagedResult<SystemJobRunDto>>(b.Manager, $"{Base}/runs")).Items);
        Assert.DoesNotContain(CleanupJob, await b.Manager.GetStringAsync($"{Base}/runs.csv"));

        // B'nin geçmişi temizlemesi A'nın satırlarına dokunmaz; B'nin çalıştırması A'nın sınırını harcamaz.
        var cleared = await b.Manager.DeleteAsync($"{Base}/runs");
        Assert.Equal(0, (await cleared.Content.ReadFromJsonAsync<ClearJobHistoryResultDto>(Json))!.Deleted);
        Assert.Single((await GetAsync<PagedResult<SystemJobRunDto>>(a.Manager, $"{Base}/runs")).Items);
        Assert.Equal(HttpStatusCode.OK, (await b.Manager.PostAsync($"{Base}/{CleanupJob}/run", null)).StatusCode);

        using IServiceScope scope = factory.OpenScope(b.Tenant.Id);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Empty(await db.JobStates.AsNoTracking().Where(s => s.IsPaused).ToListAsync());
    }

    // ---- Yetki ----

    [Fact]
    public async Task Without_permission_every_endpoint_returns_403()
    {
        Env env = await NewEnvAsync();
        using HttpClient none = await AddUserAsync(env.Tenant, ["core.settings.manage"]);

        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync(Base)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync($"{Base}/runs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync($"{Base}/runs.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.PostAsync($"{Base}/{PausableJob}/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.PostAsync($"{Base}/{PausableJob}/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.PostAsync($"{Base}/{PausableJob}/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.DeleteAsync($"{Base}/runs")).StatusCode);
    }

    [Fact]
    public async Task Read_only_user_can_read_but_cannot_pause_resume_run_or_clear()
    {
        Env env = await NewEnvAsync();
        using HttpClient reader = await AddUserAsync(env.Tenant, [ReadJobs]);

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(Base)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Base}/runs")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Base}/runs.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{Base}/{PausableJob}/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{Base}/{PausableJob}/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{Base}/{CleanupJob}/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Base}/runs")).StatusCode);
        Assert.Equal(SystemJobStatuses.Active, await StatusOfAsync(env.Manager, PausableJob));
    }

    [Fact]
    public async Task Manage_only_user_can_also_read()
    {
        Env env = await NewEnvAsync();
        using HttpClient manager = await AddUserAsync(env.Tenant, [ManageJobs]);

        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(Base)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"{Base}/runs")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"{Base}/runs.csv")).StatusCode);
    }

    // ---- Yardımcılar ----

    private async Task<Env> NewEnvAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        return new Env(tenant, await AddUserAsync(tenant, [ManageJobs]));
    }

    private async Task<HttpClient> AddUserAsync(Tenant tenant, string[] permissions) => await LoginAsync(factory, tenant, permissions);

    private async Task<HttpClient> LoginAsync(WebApplicationFactory<Program> host, Tenant tenant, string[] permissions)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, user);
        HttpClient client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static async Task<string> StatusOfAsync(HttpClient client, string key) =>
        Assert.Single((await GetAsync<PagedResult<SystemJobDto>>(client, $"{Base}?pageSize=100")).Items, j => j.Key == key).Status;

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonObject>())?["code"]?.GetValue<string>();
}
