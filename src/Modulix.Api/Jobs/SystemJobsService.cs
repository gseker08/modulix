using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Core.Jobs;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Jobs;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Jobs;
using Modulix.Shared.Records;

namespace Modulix.Api.Jobs;

/// <summary>Sistem işleri API'sinin hata iletileri (sözlük anahtarları <c>sysjobs.server.*</c>).</summary>
public static class SystemJobsMessages
{
    public static ServerMessage NotFound => ServerMessage.Of("sysjobs.server.not-found", "İş bulunamadı.");

    public static ServerMessage NotPausable =>
        ServerMessage.Of("sysjobs.server.not-pausable", "Bu iş sistemin bakım işidir; duraklatılamaz.");

    public static ServerMessage PlatformDisabled =>
        ServerMessage.Of("sysjobs.server.platform-disabled", "Bu iş platform yöneticisi tarafından kapatılmış; firma tarafında duraklatılamaz, sürdürülemez ya da çalıştırılamaz.");

    public static ServerMessage Paused =>
        ServerMessage.Of("sysjobs.server.paused", "İş duraklatılmış; çalıştırmak için önce sürdürün.");

    public static ServerMessage Locked =>
        ServerMessage.Of("sysjobs.server.locked", "İş şu anda başka yerde çalışıyor; biraz sonra yeniden deneyin.");

    public static ServerMessage ModuleNotAllowed =>
        ServerMessage.Of("sysjobs.server.module-not-allowed", "İşin modülü bu firma için kapalı ya da salt okunur; iş çalıştırılamaz.");

    public static ServerMessage JobRateLimited =>
        ServerMessage.Of("sysjobs.server.job-rate-limited", "Bu iş az önce elle çalıştırıldı; bir dakika sonra yeniden deneyin.");

    public static ServerMessage TenantRateLimited =>
        ServerMessage.Of("sysjobs.server.tenant-rate-limited", "Çok sık elle çalıştırma yapıldı; birkaç dakika sonra yeniden deneyin.");

    public static ServerMessage InvalidStatus => ServerMessage.Of("sysjobs.server.invalid-status", "Geçersiz durum süzgeci.");

    public static ServerMessage InvalidResult => ServerMessage.Of("sysjobs.server.invalid-result", "Geçersiz sonuç süzgeci.");

    public static ServerMessage InvalidRange => ServerMessage.Of("sysjobs.server.invalid-range", "Başlangıç tarihi bitiş tarihinden sonra olamaz.");
}

/// <summary>Sistem işleri hatası: HTTP durumu, çevrilen ileti ve istemcinin ayırt edeceği kısa kod (<c>code</c>).</summary>
public sealed class SystemJobsProblemException(int status, ServerMessage message, string code) : Exception(message.Text)
{
    public int Status { get; } = status;

    public ServerMessage Localized { get; } = message;

    public string Code { get; } = code;
}

/// <summary>
/// Sistem işleri (ADR sistem-isleri, PR3): oturumdaki firmanın zamanlanmış işlerini listeler, duraklatır, sürdürür, şimdi çalıştırır ve
/// çalışma geçmişini sunar. Tenant yalnızca oturumdan gelir (<see cref="ITenantContextAccessor"/>); durum ve geçmiş tabloları query filter
/// ve Row-Level Security ile ayrıca bu tenant'a sınırlıdır. Yetki uç noktada denetlenir.
/// </summary>
public sealed class SystemJobsService(
    ModulixDbContext db,
    ModuleCatalog catalog,
    IConfiguration configuration,
    ICurrentAccess access,
    ITenantContextAccessor tenantAccessor,
    IAuditWriter audit,
    IRecordExportAudit exportAudit,
    ModuleJobRunner runner,
    PendingWorkAggregator pending,
    TimeProvider time,
    ILocalizer localizer,
    IHostApplicationLifetime lifetime,
    ILogger<SystemJobsService> logger)
{
    /// <summary>Denetim kaydı türü (kaydın kimliği boştur; iş anahtarı değişikliklerde yazılır).</summary>
    public const string AuditEntityKey = "core.system-job";

    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    /// <summary>CSV dışa aktarmada en fazla satır; fazlası kesilir ve denetim kaydına yazılır.</summary>
    public const int ExportRowLimit = 10_000;

    /// <summary>Aynı işi aynı firma için elle çalıştırma aralığı (1 / 60 sn).</summary>
    public static readonly TimeSpan JobRunInterval = TimeSpan.FromSeconds(60);

    /// <summary>Firma başına elle çalıştırma penceresi ve üst sınırı (10 / 5 dk).</summary>
    public static readonly TimeSpan TenantRunWindow = TimeSpan.FromMinutes(5);

    public const int TenantRunLimit = 10;

    private const int MaxSaveAttempts = 2;
    private const int DuplicateKeyIndex = 2601;
    private const int DuplicateKeyConstraint = 2627;
    private const int DefaultRunWaitSeconds = 30;

    public static string NameKey(string jobKey) => $"sysjobs.job.{jobKey}";

    // ---- Liste ----

    public async Task<PagedResult<SystemJobDto>> ListAsync(
        string? search, string? module, string? status, string? sort, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(status) && !SystemJobStatuses.All.Contains(status, StringComparer.Ordinal))
        {
            throw new SystemJobsProblemException(StatusCodes.Status400BadRequest, SystemJobsMessages.InvalidStatus, "invalid-status");
        }

        var states = await db.JobStates.AsNoTracking().ToDictionaryAsync(s => s.JobKey, cancellationToken);
        List<SystemJobDto> rows = [];
        foreach (var (moduleKey, job) in await VisibleJobsAsync(cancellationToken))
        {
            rows.Add(await ToDtoAsync(moduleKey, job, states.GetValueOrDefault(job.Key), cancellationToken));
        }

        IEnumerable<SystemJobDto> query = rows;
        if (!string.IsNullOrWhiteSpace(module))
        {
            query = query.Where(r => string.Equals(r.ModuleKey, module, StringComparison.Ordinal));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(r => string.Equals(r.Status, status, StringComparison.Ordinal));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            string term = search.Trim();
            query = query.Where(r => r.Key.Contains(term, StringComparison.OrdinalIgnoreCase) || r.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        List<SystemJobDto> sorted = [.. Sort(query, sort)];
        int size = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize);
        int number = Math.Max(1, page ?? 1);
        return new PagedResult<SystemJobDto>([.. sorted.Skip((number - 1) * size).Take(size)], number, size, sorted.Count);
    }

    private static IOrderedEnumerable<SystemJobDto> Sort(IEnumerable<SystemJobDto> rows, string? sort)
    {
        bool descending = sort?.StartsWith('-') == true;
        string key = sort?.TrimStart('-') ?? string.Empty;
        Func<SystemJobDto, object?> selector = key switch
        {
            "module" => r => r.ModuleKey,
            "interval" => r => r.IntervalSeconds,
            "status" => r => r.Status,
            "lastRunAt" => r => r.LastRunAt,
            "nextRunApprox" => r => r.NextRunApprox,
            _ => r => r.DisplayName,
        };
        var comparer = Comparer<object?>.Create((a, b) => a switch
        {
            null => b is null ? 0 : -1,
            string s => string.Compare(s, b as string, StringComparison.CurrentCultureIgnoreCase),
            IComparable c => b is null ? 1 : c.CompareTo(b),
            _ => 0,
        });
        IOrderedEnumerable<SystemJobDto> ordered = descending ? rows.OrderByDescending(selector, comparer) : rows.OrderBy(selector, comparer);
        return ordered.ThenBy(r => r.Key, StringComparer.Ordinal);
    }

    // ---- Bekleyen işler ----

    /// <summary>Oturum firmasının bekleyen işleri (salt okunur): modülü firmada kapalı sağlayıcılar atlanır, hatalı sağlayıcı yalnızca kendi satırlarını düşürür.</summary>
    public async Task<IReadOnlyList<PendingWorkDto>> ListPendingAsync(CancellationToken cancellationToken)
    {
        RequireTenant();
        List<PendingWorkDto> rows = [];
        foreach (PendingWorkItem item in await pending.ListAsync(cancellationToken))
        {
            rows.Add(new PendingWorkDto(
                item.Key, item.LabelKey, await Text(item.LabelKey, item.Key, cancellationToken), item.Count, item.OldestAt, item.State, item.LinkPath));
        }

        return rows;
    }

    // ---- Duraklat / sürdür ----

    public Task<SystemJobDto> PauseAsync(string key, CancellationToken cancellationToken) => SetPausedAsync(key, paused: true, cancellationToken);

    public Task<SystemJobDto> ResumeAsync(string key, CancellationToken cancellationToken) => SetPausedAsync(key, paused: false, cancellationToken);

    private async Task<SystemJobDto> SetPausedAsync(string key, bool paused, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        var (moduleKey, job) = await RequireJobAsync(key, cancellationToken);
        RequireOperable(job, requirePausable: true);

        for (int attempt = 1; ; attempt++)
        {
            JobState? state = await db.JobStates.FirstOrDefaultAsync(s => s.JobKey == job.Key, cancellationToken);
            if ((state?.IsPaused ?? false) == paused)
            {
                // Aynı durumu yeniden istemek hata değildir (idempotent); değişiklik olmadığı için denetim kaydı yazılmaz.
                return await ToDtoAsync(moduleKey, job, state, cancellationToken);
            }

            if (state is null)
            {
                state = new JobState { Id = Guid.NewGuid(), JobKey = job.Key };
                db.JobStates.Add(state);
            }

            state.IsPaused = paused;
            state.PausedAt = paused ? time.GetUtcNow() : null;
            AddAudit(tenant, AuditAction.Updated, RecordDiff.Compute(
                new JsonObject { ["paused"] = (!paused).ToString().ToLowerInvariant() },
                new JsonObject { ["paused"] = paused.ToString().ToLowerInvariant(), ["job"] = job.Key }));
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return await ToDtoAsync(moduleKey, job, state, cancellationToken);
            }
            catch (DbUpdateException exception) when (attempt < MaxSaveAttempts && IsDuplicateKey(exception))
            {
                // Başka bir istek durum satırını aynı anda açtı: bekleyen değişiklikler atılır, güncel satırla yeniden denenir.
                db.ChangeTracker.Clear();
            }
        }
    }

    // ---- Şimdi çalıştır ----

    /// <returns>Tur bittiyse sonuç, <c>Accepted</c> true ise tur arka planda sürüyor (202).</returns>
    public async Task<SystemJobRunResultDto> RunNowAsync(string key, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        var (_, job) = await RequireJobAsync(key, cancellationToken);
        RequireOperable(job, requirePausable: false);

        if (!job.NotPausable && await db.JobStates.AsNoTracking().AnyAsync(s => s.JobKey == job.Key && s.IsPaused, cancellationToken))
        {
            throw new SystemJobsProblemException(StatusCodes.Status409Conflict, SystemJobsMessages.Paused, "paused");
        }

        // Sınır veritabanından sayılır (Trigger = Manual satırları her zaman yazılır); sunucu yeniden başlasa da sıfırlanmaz.
        // Bilinen sınır: sayma ile satır yazımı arasında eşzamanlı iki istek ikisi de geçebilir; aynı iş için tenant kilidi (409) kapatır, firma genelindeki 10 sınırı birkaç kayıt aşılabilir.
        DateTimeOffset now = time.GetUtcNow();
        if (await db.JobRuns.AsNoTracking().AnyAsync(
                r => r.JobKey == job.Key && r.Trigger == ModuleJobTrigger.Manual && r.StartedAt > now - JobRunInterval, cancellationToken))
        {
            throw new SystemJobsProblemException(StatusCodes.Status429TooManyRequests, SystemJobsMessages.JobRateLimited, "job-rate-limited");
        }

        if (await db.JobRuns.AsNoTracking().CountAsync(
                r => r.Trigger == ModuleJobTrigger.Manual && r.StartedAt > now - TenantRunWindow, cancellationToken) >= TenantRunLimit)
        {
            throw new SystemJobsProblemException(StatusCodes.Status429TooManyRequests, SystemJobsMessages.TenantRateLimited, "tenant-rate-limited");
        }

        // Tur istek bittiğinde kesilmesin diye sunucunun durma belirteciyle başlar; bekleme süresi dolarsa arka planda sürer.
        long startTicks = Stopwatch.GetTimestamp();
        string jobKey = job.Key;
        Task<ModuleJobRun> runTask = Task.Run(
            () => runner.RunTenantAsync(jobKey, tenant.TenantId, lifetime.ApplicationStopping, ModuleJobTrigger.Manual), CancellationToken.None);

        int waitSeconds = configuration.GetValue<int?>("SystemJobs:RunWaitSeconds") ?? DefaultRunWaitSeconds;
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task finished = await Task.WhenAny(runTask, Task.Delay(TimeSpan.FromSeconds(waitSeconds), delayCts.Token));
        if (finished != runTask)
        {
            _ = runTask.ContinueWith(
                t => logger.LogWarning(t.Exception, "Elle başlatılan {Job} işi arka planda hata verdi (tenant {TenantId}).", jobKey, tenant.TenantId),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            AddAudit(tenant, AuditAction.Updated, RunChanges(jobKey, "accepted"));
            // İstemci bağlantıyı kapatsa da tur sürüyor: denetim kaydı kaybolmasın.
            await db.SaveChangesAsync(CancellationToken.None);
            return new SystemJobRunResultDto(jobKey, "running", null, null, null, ElapsedMs(startTicks), Accepted: true);
        }

        await delayCts.CancelAsync();
        SystemJobRunResultDto result;
        try
        {
            ModuleJobRun run = await runTask;
            switch (run.Status)
            {
                case ModuleJobRunStatus.Locked:
                    throw new SystemJobsProblemException(StatusCodes.Status409Conflict, SystemJobsMessages.Locked, "locked");
                case ModuleJobRunStatus.Paused:
                    throw new SystemJobsProblemException(StatusCodes.Status409Conflict, SystemJobsMessages.Paused, "paused");
                case ModuleJobRunStatus.ModuleNotAllowed:
                    throw new SystemJobsProblemException(StatusCodes.Status409Conflict, SystemJobsMessages.ModuleNotAllowed, "module-not-allowed");
            }

            int? processed = run.Result?.ProcessedCount;
            result = new SystemJobRunResultDto(
                jobKey, SystemJobRunValues.Completed, processed, null, JobHistoryRules.MessageFor(JobRunStatus.Completed, processed, null),
                ElapsedMs(startTicks), Accepted: false);
        }
        catch (Exception exception) when (exception is not SystemJobsProblemException && !lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // Hata geçmişe runner tarafından yazıldı; istemciye yalnızca sabit kod ve güvenli metin döner (exception metni sızmaz).
            string code = JobHistoryRules.ErrorCodeFor(exception);
            result = new SystemJobRunResultDto(
                jobKey, SystemJobRunValues.Failed, null, code, JobHistoryRules.MessageForError(code), ElapsedMs(startTicks), Accepted: false);
        }

        AddAudit(tenant, AuditAction.Updated, RunChanges(jobKey, result.Status));
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }

    // ---- Geçmiş ----

    public async Task<PagedResult<SystemJobRunDto>> ListRunsAsync(
        string? job, string? result, DateTimeOffset? from, DateTimeOffset? to, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        IQueryable<JobRun> query = RunsQuery(job, result, from, to);
        int size = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize);
        int number = Math.Max(1, page ?? 1);
        int total = await query.CountAsync(cancellationToken);
        List<JobRun> rows = await query.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id)
            .Skip((number - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new PagedResult<SystemJobRunDto>([.. await ToDtosAsync(rows, cancellationToken)], number, size, total);
    }

    /// <summary>Süzgece uyan geçmiş satırlarının CSV'si (UTF-8 BOM, noktalı virgül). Dışa aktarma denetim kaydına yazılır.</summary>
    public async Task<byte[]> ExportRunsCsvAsync(
        string? job, string? result, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        List<JobRun> rows = await RunsQuery(job, result, from, to)
            .OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(ExportRowLimit + 1).ToListAsync(cancellationToken);
        bool truncated = rows.Count > ExportRowLimit;
        if (truncated)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        // Yerelleştirici tenant bağlamının DbContext'ini kullanır: çağrılar paralel değil, sırayla yapılır.
        (string Key, string Turkish)[] columns =
        [
            ("sysjobs.csv.startedAt", "Başlangıç (UTC)"), ("sysjobs.csv.job", "İş"), ("sysjobs.csv.jobKey", "İş anahtarı"),
            ("sysjobs.csv.result", "Sonuç"), ("sysjobs.csv.trigger", "Çalıştıran"), ("sysjobs.csv.durationMs", "Süre (ms)"),
            ("sysjobs.csv.processed", "İşlenen"), ("sysjobs.csv.errorCode", "Hata kodu"), ("sysjobs.csv.message", "İleti"),
        ];
        List<string> header = [];
        foreach ((string key, string turkish) in columns)
        {
            header.Add(await Text(key, turkish, cancellationToken));
        }

        var csv = new StringBuilder();
        csv.Append(string.Join(';', header.Select(CsvText.Escape))).Append("\r\n");
        foreach (SystemJobRunDto row in await ToDtosAsync(rows, cancellationToken))
        {
            csv.Append(string.Join(';', new[]
            {
                row.StartedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                row.JobName,
                row.JobKey,
                row.Status,
                row.Trigger,
                row.DurationMs.ToString(CultureInfo.InvariantCulture),
                row.ProcessedCount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                row.ErrorCode ?? string.Empty,
                row.Message ?? string.Empty,
            }.Select(CsvText.Escape))).Append("\r\n");
        }

        Dictionary<string, string> filters = [];
        if (!string.IsNullOrWhiteSpace(job))
        {
            filters["job"] = job;
        }

        if (!string.IsNullOrWhiteSpace(result))
        {
            filters["result"] = result;
        }

        if (from is { } f)
        {
            filters["from"] = f.ToString("O", CultureInfo.InvariantCulture);
        }

        if (to is { } t)
        {
            filters["to"] = t.ToString("O", CultureInfo.InvariantCulture);
        }

        await exportAudit.RecordAsync(AuditEntityKey, rows.Count, filters, new JsonObject { ["truncated"] = truncated }, cancellationToken);
        return [.. new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())];
    }

    /// <summary>Firmanın bütün çalışma geçmişini siler; durum satırları (duraklatma bayrağı, son sonuç) kalır.</summary>
    public async Task<int> ClearHistoryAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();

        // Toplu silme gerekçesi: tek firmanın geçmiş satırları (tenant verisi; query filter, açık TenantId süzgeci ve RLS bu firmayla sınırlar)
        // kayıt boru hattı, izleme ve outbox gerektirmeden tek komutla silinir; yapılan işlem aşağıda ayrıca denetim kaydına yazılır.
        int deleted = await db.JobRuns.Where(r => r.TenantId == tenant.TenantId).ExecuteDeleteAsync(cancellationToken);
        AddAudit(tenant, AuditAction.Deleted, new JsonObject { ["deletedRuns"] = new JsonObject { ["new"] = deleted } });
        // Satırlar silindi; denetim kaydı istek iptal olsa bile yazılır.
        await db.SaveChangesAsync(CancellationToken.None);
        return deleted;
    }

    // ---- Yardımcılar ----

    private IQueryable<JobRun> RunsQuery(string? job, string? result, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is { } start && to is { } end && start > end)
        {
            throw new SystemJobsProblemException(StatusCodes.Status400BadRequest, SystemJobsMessages.InvalidRange, "invalid-range");
        }

        IQueryable<JobRun> query = db.JobRuns.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(job))
        {
            query = query.Where(r => r.JobKey == job);
        }

        if (!string.IsNullOrWhiteSpace(result))
        {
            JobRunStatus status = result switch
            {
                SystemJobRunValues.Completed => JobRunStatus.Completed,
                SystemJobRunValues.Skipped => JobRunStatus.Skipped,
                SystemJobRunValues.Locked => JobRunStatus.Locked,
                SystemJobRunValues.Paused => JobRunStatus.Paused,
                SystemJobRunValues.Failed => JobRunStatus.Failed,
                _ => throw new SystemJobsProblemException(StatusCodes.Status400BadRequest, SystemJobsMessages.InvalidResult, "invalid-result"),
            };
            query = query.Where(r => r.Status == status);
        }

        if (from is { } f)
        {
            query = query.Where(r => r.StartedAt >= f);
        }

        if (to is { } t)
        {
            query = query.Where(r => r.StartedAt < t);
        }

        return query;
    }

    private async Task<IReadOnlyList<SystemJobRunDto>> ToDtosAsync(IReadOnlyList<JobRun> rows, CancellationToken cancellationToken)
    {
        Dictionary<string, string> names = [];
        foreach (string key in rows.Select(r => r.JobKey).Distinct(StringComparer.Ordinal))
        {
            names[key] = await NameAsync(key, cancellationToken);
        }

        return [.. rows.Select(r => new SystemJobRunDto(
            r.Id, r.JobKey, names[r.JobKey], r.StartedAt, r.DurationMs, StatusText(r.Status),
            r.Trigger == ModuleJobTrigger.Manual ? SystemJobRunValues.Manual : SystemJobRunValues.Scheduled,
            r.ProcessedCount, r.ErrorCode, r.Message))];
    }

    private static string StatusText(JobRunStatus status) => status switch
    {
        JobRunStatus.Completed => SystemJobRunValues.Completed,
        JobRunStatus.Skipped => SystemJobRunValues.Skipped,
        JobRunStatus.Locked => SystemJobRunValues.Locked,
        JobRunStatus.Paused => SystemJobRunValues.Paused,
        _ => SystemJobRunValues.Failed,
    };

    /// <summary>Oturum firması için çalışabilen işler: core işleri her zaman, diğer modüllerinki yalnızca modül firmada açıksa.</summary>
    private async Task<IReadOnlyList<(string ModuleKey, ModuleJobDefinition Job)>> VisibleJobsAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, bool> enabled = [];
        List<(string, ModuleJobDefinition)> visible = [];
        foreach (var (moduleKey, job) in catalog.Jobs)
        {
            if (!enabled.TryGetValue(moduleKey, out bool on))
            {
                on = await access.IsModuleEnabledAsync(moduleKey, cancellationToken);
                enabled[moduleKey] = on;
            }

            if (on)
            {
                visible.Add((moduleKey, job));
            }
        }

        return visible;
    }

    private async Task<(string ModuleKey, ModuleJobDefinition Job)> RequireJobAsync(string key, CancellationToken cancellationToken)
    {
        // Bilinmeyen anahtar ile firmada kapalı modülün işi aynı 404'ü verir (varlığı sızmaz).
        if (catalog.FindJob(key) is { } found && await access.IsModuleEnabledAsync(found.ModuleKey, cancellationToken))
        {
            return found;
        }

        throw new SystemJobsProblemException(StatusCodes.Status404NotFound, SystemJobsMessages.NotFound, "not-found");
    }

    private void RequireOperable(ModuleJobDefinition job, bool requirePausable)
    {
        if (!ModuleJobSchedule.Resolve(configuration, job).Enabled)
        {
            throw new SystemJobsProblemException(StatusCodes.Status409Conflict, SystemJobsMessages.PlatformDisabled, "platform-disabled");
        }

        if (requirePausable && job.NotPausable)
        {
            throw new SystemJobsProblemException(StatusCodes.Status409Conflict, SystemJobsMessages.NotPausable, "not-pausable");
        }
    }

    private async Task<SystemJobDto> ToDtoAsync(string moduleKey, ModuleJobDefinition job, JobState? state, CancellationToken cancellationToken)
    {
        ModuleJobSchedule schedule = ModuleJobSchedule.Resolve(configuration, job);
        bool paused = !job.NotPausable && state?.IsPaused == true;
        string status = !schedule.Enabled
            ? SystemJobStatuses.PlatformOff
            : paused ? SystemJobStatuses.Paused
            : state?.LastStatus == JobRunStatus.Failed ? SystemJobStatuses.LastFailed
            : SystemJobStatuses.Active;
        DateTimeOffset? next = schedule.Enabled && !paused && state?.LastRunAt is { } last ? last + schedule.Interval : null;
        return new SystemJobDto(
            job.Key, NameKey(job.Key), await NameAsync(job.Key, cancellationToken), moduleKey, (int)schedule.Interval.TotalSeconds, status, paused,
            !schedule.Enabled, !job.NotPausable, state?.LastRunAt, state?.LastStatus is { } s ? StatusText(s) : null, state?.LastMessage,
            state?.LastProcessedCount, state?.LastErrorCode, next);
    }

    private async Task<string> NameAsync(string jobKey, CancellationToken cancellationToken) =>
        await localizer.TextAsync(ServerMessage.Of(NameKey(jobKey), jobKey), cancellationToken);

    private async Task<string> Text(string key, string turkish, CancellationToken cancellationToken) =>
        await localizer.TextAsync(ServerMessage.Of(key, turkish), cancellationToken);

    private static JsonObject RunChanges(string jobKey, string result) =>
        RecordDiff.Compute(null, new JsonObject { ["job"] = jobKey, ["manualRun"] = result });

    private void AddAudit(TenantContext tenant, AuditAction action, JsonObject changes)
    {
        if (changes.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(tenant.TenantId, tenant.UserId, AuditEntityKey, Guid.Empty, action, changes, ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
    }

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Sistem işleri tenant bağlamı olmadan kullanılamaz.");

    private static int ElapsedMs(long startTicks) => (int)Math.Min(int.MaxValue, Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds);

    private static bool IsDuplicateKey(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: DuplicateKeyIndex or DuplicateKeyConstraint };
}
