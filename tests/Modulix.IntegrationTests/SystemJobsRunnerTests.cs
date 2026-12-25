using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modulix.Api;
using Modulix.Api.Jobs;
using Modulix.Core.Contracts.Currency;
using Modulix.Core.Currency;
using Modulix.Core.Jobs;
using Modulix.Infrastructure.Jobs;
using Modulix.Infrastructure.Persistence;

namespace Modulix.IntegrationTests;

/// <summary>
/// Sistem işleri çalıştırıcısı: duraklatma (firma bazında, duraklatılamaz iş hariç), geçmiş sıkıştırma (boş tur satır yazmaz, hata/iş/elle yazar),
/// hata metninin güvenli saklanması, geçmiş yazımı hatasının işi bozmaması ve geçmiş temizleme. Sayaçlı sahte kur beslemesi gerçek bir işi (core.exchange-rates) sürer.
/// </summary>
public class SystemJobsRunnerTests : IClassFixture<ModulixApiFactory>
{
    private const string JobKey = "core.exchange-rates";
    private const string CleanupKey = JobHistoryCleanupJob.JobKey;

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;
    // Sunucu sınıf başına bir kez kurulur (SharedHost); sahte kur kaynağı bu yüzden sınıf düzeyindedir ve her testin başında sıfırlanır.
    private static readonly CountingFeed SharedFeed = new();

    private readonly CountingFeed feed = SharedFeed.Reset();

    public SystemJobsRunnerTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("system-jobs-runner", builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ICentralBankFeed>();
            services.AddSingleton<ICentralBankFeed>(SharedFeed);
        }));
    }

    [Fact]
    public async Task A_paused_job_is_skipped_and_runs_again_after_resume()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        await SetPausedAsync(tenant, JobKey, true);

        var run = await RunAsync(tenant);
        Assert.Equal(ModuleJobRunStatus.Paused, run.Status);
        Assert.Equal(0, feed.Calls);

        await SetPausedAsync(tenant, JobKey, false);
        run = await RunAsync(tenant);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        Assert.Equal(1, feed.Calls);
    }

    [Fact]
    public async Task Pause_is_per_tenant_and_also_blocks_a_manual_run()
    {
        Guid a = (await factory.CreateTenantAsync()).Id;
        Guid b = (await factory.CreateTenantAsync()).Id;
        await SetPausedAsync(a, JobKey, true);

        Assert.Equal(ModuleJobRunStatus.Paused, (await RunAsync(a, ModuleJobTrigger.Manual)).Status);
        Assert.Equal(ModuleJobRunStatus.Completed, (await RunAsync(b)).Status);
        Assert.Equal(1, feed.Calls);
    }

    [Fact]
    public async Task A_not_pausable_job_ignores_the_pause_flag()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        await SetPausedAsync(tenant, CleanupKey, true);

        var run = await host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(CleanupKey, tenant, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
    }

    [Fact]
    public async Task A_failed_run_records_a_code_without_the_exception_text_and_rethrows()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;
        feed.Failure = new InvalidOperationException("GIZLI-ISTISNA-METNI");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(tenant));
        Assert.Equal("GIZLI-ISTISNA-METNI", thrown.Message);

        var rows = await RunsAsync(tenant);
        var row = Assert.Single(rows);
        Assert.Equal(JobRunStatus.Failed, row.Status);
        Assert.Equal(JobErrorCodes.Unknown, row.ErrorCode);
        Assert.DoesNotContain("GIZLI", row.Message);
        Assert.True(row.Message!.Length <= 300);

        var state = await StateAsync(tenant, JobKey);
        Assert.Equal(JobRunStatus.Failed, state!.LastStatus);
        Assert.DoesNotContain("GIZLI", state.LastMessage);

        // Aynı hata hemen yeniden: ikinci satır yazılmaz.
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(tenant));
        Assert.Single(await RunsAsync(tenant));
    }

    [Fact]
    public async Task An_idle_success_updates_the_state_but_writes_no_run_row()
    {
        Guid tenant = (await factory.CreateTenantAsync()).Id;

        Assert.Equal(ModuleJobRunStatus.Completed, (await RunAsync(tenant)).Status);

        Assert.Empty(await RunsAsync(tenant));
        var state = await StateAsync(tenant, JobKey);
        Assert.NotNull(state);
        Assert.Equal(JobRunStatus.Completed, state.LastStatus);
        Assert.False(state.IsPaused);

        // Elle çalıştırma boş olsa da satır yazar.
        await RunAsync(tenant, ModuleJobTrigger.Manual);
        var manual = Assert.Single(await RunsAsync(tenant));
        Assert.Equal(ModuleJobTrigger.Manual, manual.Trigger);
    }

    [Fact]
    public async Task A_run_that_processed_records_writes_a_row_and_cleanup_deletes_only_rows_older_than_30_days()
    {
        Guid a = (await factory.CreateTenantAsync()).Id;
        Guid b = (await factory.CreateTenantAsync()).Id;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await AddRunAsync(a, now.AddDays(-31));
        await AddRunAsync(a, now.AddDays(-29));
        await AddRunAsync(b, now.AddDays(-31));

        var run = await host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(CleanupKey, a, CancellationToken.None);
        Assert.Equal(1, run.Result!.ProcessedCount);

        var rows = await RunsAsync(a);
        Assert.Equal(2, rows.Count); // 29 günlük + temizleme turunun kendi satırı (işlenen > 0)
        Assert.Contains(rows, r => r.JobKey == CleanupKey && r.ProcessedCount == 1);
        Assert.DoesNotContain(rows, r => r.StartedAt < now.AddDays(-30));
        Assert.Single(await RunsAsync(b)); // başka tenant'ın satırına dokunulmaz
    }

    [Fact]
    public async Task A_history_write_failure_does_not_fail_the_job()
    {
        using var failing = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ICentralBankFeed>();
            services.AddSingleton<ICentralBankFeed>(feed);
            services.RemoveAll<IJobHistoryStore>();
            services.AddScoped<IJobHistoryStore, FailingStore>();
        }));
        Guid tenant = (await factory.CreateTenantAsync()).Id;

        var run = await failing.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(JobKey, tenant, CancellationToken.None);

        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        Assert.Equal(1, feed.Calls);
        Assert.Empty(await RunsAsync(tenant));
    }

    private Task<ModuleJobRun> RunAsync(Guid tenantId, ModuleJobTrigger trigger = ModuleJobTrigger.Scheduled) =>
        host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(JobKey, tenantId, CancellationToken.None, trigger);

    private async Task SetPausedAsync(Guid tenantId, string jobKey, bool paused)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var state = await db.JobStates.FirstOrDefaultAsync(s => s.JobKey == jobKey);
        if (state is null)
        {
            state = new JobState { Id = Guid.NewGuid(), JobKey = jobKey };
            db.JobStates.Add(state);
        }

        state.IsPaused = paused;
        state.PausedAt = paused ? DateTimeOffset.UtcNow : null;
        await db.SaveChangesAsync();
    }

    private async Task AddRunAsync(Guid tenantId, DateTimeOffset startedAt)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        db.JobRuns.Add(new JobRun { Id = Guid.NewGuid(), JobKey = "x.job", StartedAt = startedAt, Status = JobRunStatus.Completed, Trigger = ModuleJobTrigger.Scheduled });
        await db.SaveChangesAsync();
    }

    private async Task<List<JobRun>> RunsAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().JobRuns.AsNoTracking().ToListAsync();
    }

    private async Task<JobState?> StateAsync(Guid tenantId, string jobKey)
    {
        using var scope = factory.OpenScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().JobStates.AsNoTracking().FirstOrDefaultAsync(s => s.JobKey == jobKey);
    }

    private sealed class CountingFeed : ICentralBankFeed
    {
        private int calls;

        public int Calls => calls;

        public Exception? Failure { get; set; }

        public CountingFeed Reset()
        {
            Interlocked.Exchange(ref calls, 0);
            Failure = null;
            return this;
        }

        public Task<CentralBankSnapshot?> FetchAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return Failure is { } failure ? Task.FromException<CentralBankSnapshot?>(failure) : Task.FromResult<CentralBankSnapshot?>(null);
        }
    }

    private sealed class FailingStore : IJobHistoryStore
    {
        public Task RecordAsync(JobRunReport report, CancellationToken cancellationToken) => throw new InvalidOperationException("geçmiş yazılamadı");

        public Task<bool> IsPausedAsync(string jobKey, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<int> CleanupAsync(DateTimeOffset olderThan, int batchSize, CancellationToken cancellationToken) => Task.FromResult(0);
    }
}
