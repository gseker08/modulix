using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Files;
using Modulix.Core.Hosting;
using Modulix.Core.Imports;
using Modulix.Core.Localization;
using Modulix.Core.Reporting;
using Modulix.Core.Platform;
using Modulix.Core.Settings;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm.Contracts.Duplicates;
using Modulix.Infrastructure.Platform;

namespace Modulix.Api.Imports;

/// <summary>
/// Hata raporu (ADR-0033; 15.11.2026'dan beri K4 değişikliği): dosya satırları kişisel veri taşıyabildiği için veritabanına yazılmaz,
/// kısa süreli ve şifreli olarak dosya deposunda (<see cref="IBlobStorage"/>) durur. Böylece rapor, koşuyu işleyen düğümden başka bir
/// düğümden de indirilebilir. Şifre Data Protection anahtar halkasıyla (bütün örnekler paylaşır) tenant'a bağlı amaçla yapılır ve
/// süre sınırlıdır: depodan silinmeyi kaçıran rapor da <see cref="Lifetime"/> sonunda açılamaz. Temizlik <see cref="ImportReportCleanup"/>'tadır.
/// </summary>
public sealed class ImportErrorReports(IBlobStorage blobs, IDataProtectionProvider protection, TimeProvider time, ILogger<ImportErrorReports> logger)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private const string Purpose = "Modulix.Imports.ErrorReport.v1";

    /// <summary>Raporun silineceği an; rapor yazılmadan önce koşuya işlenir (<see cref="ImportRun.MarkErrorReport"/>).</summary>
    public DateTimeOffset NewExpiry() => time.GetUtcNow() + Lifetime;

    /// <summary>Raporu şifreleyip yazar. Depo hatası koşuyu bozmaz: satırlar alınmıştır; rapor yalnızca indirilemez.</summary>
    public async Task<bool> PutAsync(Guid tenantId, Guid runId, string fileName, byte[] content, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        try
        {
            var sealedReport = Protector(tenantId).Protect(Pack(fileName, content), expiresAt);
            using var stream = new MemoryStream(sealedReport, writable: false);
            await blobs.PutAsync(tenantId, Key(runId), stream, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "İçe aktarma {RunId} hata raporu dosya deposuna yazılamadı.", runId);
            return false;
        }
    }

    /// <summary>Raporu açar; yoksa, süresi dolduysa ya da başka tenant'ın anahtarıyla şifrelendiyse <c>null</c>.</summary>
    public async Task<(string FileName, byte[] Content)?> FindAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken)
    {
        await using var stream = await blobs.OpenReadAsync(tenantId, Key(runId), cancellationToken);
        if (stream is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        try
        {
            return Unpack(Protector(tenantId).Unprotect(buffer.ToArray(), out _));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public Task DeleteAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken) =>
        blobs.DeleteAsync(tenantId, Key(runId), cancellationToken);

    /// <summary>Depo anahtarı koşudan türetilir (64 haneli onaltılık; dosya anahtarlarıyla aynı biçim), ayrıca saklanmaz.</summary>
    public static string Key(Guid runId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Purpose}:{runId:N}"))).ToLowerInvariant();

    private ITimeLimitedDataProtector Protector(Guid tenantId) =>
        protection.CreateProtector(Purpose, tenantId.ToString("N")).ToTimeLimitedDataProtector();

    // Biçim: 4 bayt ad uzunluğu (little-endian) + UTF-8 ad + içerik.
    private static byte[] Pack(string fileName, byte[] content)
    {
        var name = Encoding.UTF8.GetBytes(fileName);
        var packed = new byte[4 + name.Length + content.Length];
        BinaryPrimitives.WriteInt32LittleEndian(packed, name.Length);
        name.CopyTo(packed, 4);
        content.CopyTo(packed, 4 + name.Length);
        return packed;
    }

    private static (string FileName, byte[] Content) Unpack(byte[] packed)
    {
        var length = BinaryPrimitives.ReadInt32LittleEndian(packed);
        return (Encoding.UTF8.GetString(packed, 4, length), packed[(4 + length)..]);
    }
}

/// <summary>
/// İçe aktarma motoru (ADR-0033, Dilim 2). Dosya düzeyi denetim istekte yapılır; satırlar arka planda işlenir, ekran koşuyu sorgulayarak izler.
/// Her satır kayıt boru hattından geçer. Depo varlığı doğrulama bitmeden izlemeye alır, bu yüzden reddedilen satırdan sonra DI kapsamı atılır:
/// aksi halde reddedilen kayıt sonraki satırla yazılırdı. Başarılı satırlar kapsamı paylaşır, yetki sorguları her satırda yinelenmez.
/// Kuru çalışma aynı yoldan geçer, satırın işlemi geri alınır; doğrulama birebir aynıdır. Tenant başına tek koşu oturum kilidiyle sağlanır.
/// Dosya yalnızca koşu boyunca bellektedir, kaldığı yerden devam yoktur.
/// </summary>
public sealed class ImportRunner(
    ITenantScopeFactory tenantScopes,
    ModulixDatabaseOptions database,
    ImportErrorReports reports,
    IImportWorkbookReader workbooks,
    ITextCatalog texts,
    TimeProvider time,
    IHostApplicationLifetime lifetime,
    ILogger<ImportRunner> logger) : IHostedService
{
    /// <summary>Kapsamın en çok kaç satır paylaşıldığı: izlenen varlıklar birikmesin, yetki değişikliği uzun koşuda da yansısın. İlerleme de bu aralıkla yazılır.</summary>
    private const int RowsPerScope = 50;

    /// <summary>Biten koşunun kilidi durum yazıldıktan hemen sonra bırakılır; bu kısa aralıkta gelen yeni dosya reddedilmesin diye biraz beklenir.</summary>
    private const int LockWaitMilliseconds = 2000;

    private const string LockName = "modulix-imports";

    private readonly ConcurrentDictionary<Guid, Task> running = new();

    /// <summary>Kilit kaynağı tenant başınadır: bir firmanın koşusu diğerini engellemez.</summary>
    public static string LockResource(Guid tenantId) => $"{LockName}:{tenantId:N}";

    /// <summary>Dosyayı denetler ve satırları arka plana verir. Dosya geçersizse koşu burada <see cref="ImportRunStatus.Failed"/> biter.</summary>
    /// <returns>Koşunun kimliği; tenant'ta başka koşu sürüyorsa <c>null</c>.</returns>
    public async Task<Guid?> StartAsync(
        ImportDefinition definition, ImportRunMode mode, string fileName, byte[] content, TenantContext tenant, CompanyContext? company)
    {
        var stopping = lifetime.ApplicationStopping;

        // Kilit ayrı bağlantıda, koşu boyunca tutulur. Açıkça bırakılmalıdır: kapanan bağlantı havuza döner, SQL oturumu ve kilit yaşamaya devam eder.
        var lockConnection = new SqlConnection(database.AppConnectionString);
        var scope = default(AsyncServiceScope?);
        var handedOver = false;
        try
        {
            await lockConnection.OpenAsync(stopping);
            if (!await TryLockAsync(lockConnection, tenant.TenantId, stopping))
            {
                return null;
            }

            scope = Scope(tenant, company);
            var services = scope.Value.ServiceProvider;
            var db = services.GetRequiredService<ModulixDbContext>();

            // Saklanan metinler (özet, satır sorunu) koşuyu başlatan üyenin dilinde yazılır; arka planda oturum olmadığı için dil burada bir kez çözülür.
            var language = await services.GetRequiredService<IRequestLanguage>().GetAsync(stopping);

            // Kilit bizdeyken "çalışıyor" görünen koşu, uygulama çökerken yarıda kalmıştır.
            foreach (var dead in await db.ImportRuns.Where(r => r.Status == ImportRunStatus.Running).ToListAsync(stopping))
            {
                var starter = await services.GetRequiredService<IRecipientLanguage>().ForUserAsync(dead.UserId, stopping);
                dead.Fail(Text(starter.Language, HostMessages.Imports.Interrupted), time.GetUtcNow());
            }

            var correlation = (Activity.Current?.TraceId ?? ActivityTraceId.CreateRandom()).ToString();
            var design = await services.GetRequiredService<IImportDesignStore>().GetAsync(definition.EntityKey, stopping);
            // Kuru çalışma her zaman satır satır sınar (hangi satırların hatalı olduğu görünsün); tek işlem kuralı yalnızca uygulamadadır.
            var policy = design.AllOrNothing && mode == ImportRunMode.Apply ? ImportFailurePolicy.AllOrNothing : ImportFailurePolicy.SkipInvalidRows;
            var run = ImportRun.Create(
                tenant.TenantId, tenant.UserId, definition.EntityKey, fileName, content.LongLength, Convert.ToHexStringLower(SHA256.HashData(content)),
                definition.TemplateVersion, mode, policy, correlation, time.GetUtcNow());
            db.ImportRuns.Add(run);

            var fields = await services.GetRequiredService<ImportSchema>().FieldsAsync(tenant, definition, stopping, language);
            var issues = new IssueList(tenant.TenantId, run.Id, time);

            // Aynı dosya uyarısı (Dilim 4b): bu dosya aynı türe daha önce uygulanıp kayıt aldıysa ikinci yükleme mükerrer kayıt üretebilir.
            // Engel değildir (düzeltilmiş dosya ya da bilerek tekrar yükleme olabilir); kuru çalışmada da gösterilir ki uygulamadan önce görülsün.
            // Firma içinde bakılır (sorgu tenant süzgecindedir); önceki koşuyu kimin yaptığı iletiye yazılmaz.
            var previous = await db.ImportRuns.AsNoTracking()
                .Where(r => r.EntityKey == definition.EntityKey && r.FileHash == run.FileHash && r.Id != run.Id && r.Mode == ImportRunMode.Apply
                    && (r.Status == ImportRunStatus.Succeeded || r.Status == ImportRunStatus.PartiallySucceeded))
                .OrderByDescending(r => r.CreatedAt)
                .Select(r => (DateTimeOffset?)r.CreatedAt)
                .FirstOrDefaultAsync(stopping);
            if (previous is { } at)
            {
                issues.Add(0, new ImportRowProblem(
                    null,
                    ImportIssueCodes.FileRepeated,
                    ImportIssueSeverity.Warning,
                    Text(language, HostMessages.Imports.FileRepeated(at.UtcDateTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)))));
            }
            ImportFileContent file;
            try
            {
                file = ImportFiles.IsWorkbook(fileName) ? workbooks.Read(content) : ImportCsvFile.Read(content);
            }
            catch (ImportFileException ex)
            {
                // Bozuk ya da sınırı aşan çalışma kitabı: koşu açılır, dosya sorunu günlüğe yazılır ve Failed biter (CSV'deki dosya sorunlarıyla aynı yol).
                run.Start(0, time.GetUtcNow());
                var reason = Text(language, ex.ServerMessage);
                issues.Add(0, new ImportRowProblem(null, ImportIssueCodes.FileInvalid, ImportIssueSeverity.Error, reason));
                run.Fail(reason, time.GetUtcNow());
                await issues.SaveAsync(db);
                return run.Id;
            }

            var columns = ImportColumns.Bind(
                file.Headers, fields, [.. LanguageOptions.Languages.Select(l => Text(l.Value, ServerMessages.Import.ErrorColumn))]);
            foreach (var header in columns.Unknown)
            {
                issues.Add(0, new ImportRowProblem(null, ImportIssueCodes.FileInvalid, ImportIssueSeverity.Warning, Text(language, HostMessages.Imports.UnknownColumnIgnored(header))));
            }

            run.Start(file.Rows.Count, time.GetUtcNow());
            if (FileProblem(file, columns, language) is { } fileProblems)
            {
                string[] problems = [.. fileProblems.Select(p => Text(language, p))];
                foreach (var message in problems)
                {
                    issues.Add(0, new ImportRowProblem(null, ImportIssueCodes.FileInvalid, ImportIssueSeverity.Error, message));
                }

                run.Fail(problems[0], time.GetUtcNow());
                await issues.SaveAsync(db);
                return run.Id;
            }

            // "Hepsi ya da hiç" (Dilim 4e): uygulama, aynı dosyanın son 24 saatteki hatasız kuru çalışmasını şart koşar. Kuru çalışma hatasız bitmediyse
            // tek işlemli uygulama büyük olasılıkla geri dönecek ve uzun kilit tutacaktır; önce hataları görmek ucuzdur.
            if (mode == ImportRunMode.Apply && policy == ImportFailurePolicy.AllOrNothing
                && !await HasCleanRehearsalAsync(db, definition.EntityKey, run.FileHash, time.GetUtcNow(), stopping))
            {
                var message = Text(language, HostMessages.Imports.RehearsalRequired);
                issues.Add(0, new ImportRowProblem(null, ImportIssueCodes.FileInvalid, ImportIssueSeverity.Error, message));
                run.Fail(message, time.GetUtcNow());
                await issues.SaveAsync(db);
                return run.Id;
            }

            await db.SaveChangesAsync(stopping);

            var job = new ImportJob(definition, fields, mode, fileName, file, columns, run, issues, db, tenant, company, correlation, design.RunAutomation, language);
            var owned = scope.Value;
            Task task;

            // İstek bağlamı arka plana taşınmaz; izleme kimliği işin içinde yeniden kurulur.
            using (ExecutionContext.SuppressFlow())
            {
                task = Task.Run(() => RunJobAsync(job, owned, lockConnection));
            }

            handedOver = true;
            running[run.Id] = task;
            _ = task.ContinueWith(_ => running.TryRemove(run.Id, out var _), TaskScheduler.Default);
            return run.Id;
        }
        finally
        {
            if (!handedOver)
            {
                if (scope is { } unused)
                {
                    await unused.DisposeAsync();
                }

                await ReleaseAsync(lockConnection, tenant.TenantId);
            }
        }
    }

    Task IHostedService.StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Uygulama kapanırken koşular sıradaki satırda durur; sonuçlarını yazmaları beklenir.</summary>
    Task IHostedService.StopAsync(CancellationToken cancellationToken) => Task.WhenAll(running.Values).WaitAsync(cancellationToken);

    private async Task RunJobAsync(ImportJob job, AsyncServiceScope scope, SqlConnection lockConnection)
    {
        using var activity = new Activity("modulix.import");
        activity.SetParentId(ActivityTraceId.CreateFromString(job.Correlation), ActivitySpanId.CreateRandom());
        activity.Start();
        try
        {
            await ProcessAsync(job);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "İçe aktarma koşusu tamamlanamadı ({RunId}).", job.Run.Id);
            await FailQuietlyAsync(job);
        }
        finally
        {
            await scope.DisposeAsync();
            await ReleaseAsync(lockConnection, job.Tenant.TenantId);
        }
    }

    /// <summary>Kuru çalışma süresi: "hepsi ya da hiç" uygulaması bu süre içindeki hatasız kuru çalışmaya dayanır.</summary>
    public static readonly TimeSpan RehearsalValidity = TimeSpan.FromHours(24);

    private static Task<bool> HasCleanRehearsalAsync(ModulixDbContext db, string entityKey, string fileHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - RehearsalValidity;
        return db.ImportRuns.AsNoTracking().AnyAsync(
            r => r.EntityKey == entityKey && r.FileHash == fileHash && r.Mode == ImportRunMode.DryRun && r.Status == ImportRunStatus.Succeeded
                && r.CreatedAt >= since,
            cancellationToken);
    }

    /// <summary>
    /// "Hepsi ya da hiç" uygulaması (Dilim 4e): bütün satırlar tek kapsamda ve tek veritabanı işleminde yazılır. İlk hatalı satırda işlem geri alınır
    /// (önceki satırlar da yazılmaz) ve koşu başarısız biter; hatanın satırı rapora girer. Ön koşul olan hatasız kuru çalışma sayesinde bu yol
    /// ancak araya giren bir değişiklikte (ör. başka kullanıcının aynı kaydı açması) düşer. Satır sınırı (<see cref="ImportLimits.MaxRows"/>)
    /// tek işlemin kilit süresini sınırlar.
    /// </summary>
    private async Task ProcessAtomicAsync(ImportJob job)
    {
        var stopping = lifetime.ApplicationStopping;
        var (run, issues, db) = (job.Run, job.Issues, job.Db);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        (ImportFileRow Row, string Error)? failed = null;
        var created = 0;
        await using (var scope = Scope(job.Tenant, job.Company))
        {
            var pipeline = scope.ServiceProvider.GetRequiredService<IRecordPipeline>();
            var outcome = await pipeline.RunAtomicAsync<int>(async ct =>
            {
                foreach (var row in job.File.Rows)
                {
                    ct.ThrowIfCancellationRequested();
                    var (values, problems) = ImportRows.Build(job.Columns.Columns, row);
                    if (problems.Count == 0)
                    {
                        (problems, _) = await ProcessRowAsync(job, scope.ServiceProvider, values, seen, ct);
                    }

                    problems = Translated(job.Language, problems);

                    var errors = problems.Where(p => p.Severity == ImportIssueSeverity.Error).ToList();
                    if (errors.Count > 0)
                    {
                        issues.AddRange(row.RowNo, problems);
                        failed = (row, string.Join(" ", errors.Select(e => e.Message)));
                        return RecordResult<int>.Fail(RecordErrorCode.ValidationFailed, failed.Value.Error);
                    }

                    // Uyarılar (olası mükerrer) işlem başarılı olursa anlamlıdır; geri alınırsa yalnızca hata satırı kalır.
                    issues.AddRange(row.RowNo, problems);
                    created++;
                }

                return RecordResult<int>.Ok(created);
            }, stopping);

            if (!outcome.IsSuccess)
            {
                created = 0;
            }
        }

        if (failed is { } failure)
        {
            await StoreReportAsync(job, [failure]);
            run.Complete(0, 0, 0, 1, Text(job.Language, HostMessages.Imports.AllOrNothingFailed(failure.Row.RowNo)), time.GetUtcNow());
        }
        else
        {
            run.Complete(created, 0, 0, 0, Text(job.Language, HostMessages.Imports.AllOrNothingDone(created)), time.GetUtcNow());
        }

        await issues.SaveAsync(db);
    }

    private async Task ProcessAsync(ImportJob job)
    {
        if (job.Mode == ImportRunMode.Apply && job.Run.Policy == ImportFailurePolicy.AllOrNothing)
        {
            await ProcessAtomicAsync(job);
            return;
        }

        var stopping = lifetime.ApplicationStopping;
        var (run, issues, db) = (job.Run, job.Issues, job.Db);
        var created = 0;
        var processed = 0;
        var sharedRows = 0;
        var failedRows = new List<(ImportFileRow Row, string Error)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        AsyncServiceScope? rowScope = null;
        try
        {
            foreach (var row in job.File.Rows)
            {
                stopping.ThrowIfCancellationRequested();
                var (values, problems) = ImportRows.Build(job.Columns.Columns, row);
                if (problems.Count == 0)
                {
                    rowScope ??= Scope(job.Tenant, job.Company);
                    (problems, var clean) = await ProcessRowAsync(job, rowScope.Value.ServiceProvider, values, seen, stopping);
                    if (!clean || ++sharedRows >= RowsPerScope)
                    {
                        await rowScope.Value.DisposeAsync();
                        rowScope = null;
                        sharedRows = 0;
                    }
                }

                problems = Translated(job.Language, problems);
                issues.AddRange(row.RowNo, problems);
                var errors = problems.Where(p => p.Severity == ImportIssueSeverity.Error).ToList();
                if (errors.Count == 0)
                {
                    created++;
                }
                else
                {
                    failedRows.Add((row, string.Join(" ", errors.Select(e => e.Message))));
                }

                if (++processed % RowsPerScope == 0)
                {
                    run.ReportProgress(created, failedRows.Count);
                    await db.SaveChangesAsync(stopping);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            run.Stop(created, failedRows.Count, Text(job.Language, HostMessages.Imports.Stopped), time.GetUtcNow());
            await issues.SaveAsync(db);
            return;
        }
        finally
        {
            if (rowScope is { } open)
            {
                await open.DisposeAsync();
            }
        }

        // Rapor, koşu bitmiş görünmeden hazır olmalı: ekran bitişi görür görmez indirebilir.
        if (failedRows.Count > 0)
        {
            await StoreReportAsync(job, failedRows);
        }

        run.Complete(created, 0, 0, failedRows.Count, Text(job.Language, Summary(job.Mode, created, failedRows.Count)), time.GetUtcNow());
        await issues.SaveAsync(db);
    }

    /// <summary>
    /// Hata raporunu depoya yazar. Koşu önce işaretlenip kaydedilir, sonra rapor yazılır: arada süreç çökerse temizlik işi raporu yine bulur
    /// (depoda işaretsiz rapor kalmaz). Yazılamazsa işaret kaldırılır; indirme isteği "rapor yok" yanıtı alır.
    /// </summary>
    private async Task StoreReportAsync(ImportJob job, IReadOnlyList<(ImportFileRow Row, string Error)> failedRows)
    {
        var (run, db) = (job.Run, job.Db);
        var name = ReportCsv.FileSlug(Path.GetFileNameWithoutExtension(job.FileName)) + "-hatalar.csv";
        var expiresAt = reports.NewExpiry();
        run.MarkErrorReport(expiresAt);
        await db.SaveChangesAsync(CancellationToken.None);
        if (!await reports.PutAsync(job.Tenant.TenantId, run.Id, name, ImportErrorReport.Build(job.File, failedRows, Text(job.Language, ServerMessages.Import.ErrorColumn)), expiresAt, CancellationToken.None))
        {
            run.ClearErrorReport();
        }
    }

    // Beklenmedik hata: bağlam bozulmuş olabilir, koşu yeni kapsamda kapatılır.
    private async Task FailQuietlyAsync(ImportJob job)
    {
        try
        {
            await using var scope = Scope(job.Tenant, job.Company);
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            if (await db.ImportRuns.SingleOrDefaultAsync(r => r.Id == job.Run.Id, CancellationToken.None) is { IsTerminal: false } run)
            {
                run.Fail(Text(job.Language, HostMessages.Imports.RunUnexpected), time.GetUtcNow());
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
        catch (Exception exception) when (exception is DbUpdateException or SqlException or InvalidOperationException)
        {
            // Sonraki koşu bunu yarıda kalmış sayıp kapatır.
            logger.LogError(exception, "İçe aktarma koşusu kapatılamadı ({RunId}).", job.Run.Id);
        }
    }

    private static ServerMessage[]? FileProblem(ImportFileContent file, ImportColumnMap columns, string language)
    {
        if (file.Headers.Count == 0)
        {
            return [HostMessages.Imports.EmptyFile];
        }

        if (file.Headers.Count > ImportLimits.MaxColumns)
        {
            return [HostMessages.Imports.TooManyColumns(ImportLimits.MaxColumns)];
        }

        if (columns.Errors.Count > 0)
        {
            return [.. columns.Errors];
        }

        if (columns.Columns.Count == 0)
        {
            return [HostMessages.Imports.NoKnownColumns];
        }

        if (file.Rows.Count == 0)
        {
            return [HostMessages.Imports.NoRows];
        }

        return file.Rows.Count > ImportLimits.MaxRows
            ? [HostMessages.Imports.TooManyRows(ImportLimits.MaxRows.ToString("N0", CultureInfo.GetCultureInfo(language)))]
            : null;
    }

    private static ServerMessage Summary(ImportRunMode mode, int accepted, int failed) => mode == ImportRunMode.DryRun
        ? HostMessages.Imports.DryRunSummary(accepted, failed)
        : HostMessages.Imports.ApplySummary(accepted, failed);

    private string Text(string language, ServerMessage message) => texts.Translate(language, message);

    private IReadOnlyList<ImportRowProblem> Translated(string language, IReadOnlyList<ImportRowProblem> problems) =>
        [.. problems.Select(p => p.Source is { } source ? p with { Message = Text(language, source) } : p)];

    /// <returns>Satırın sorunları ve kapsamın sonraki satırda kullanılıp kullanılamayacağı.</returns>
    private async Task<(IReadOnlyList<ImportRowProblem> Problems, bool Clean)> ProcessRowAsync(
        ImportJob job, IServiceProvider services, JsonObject values, HashSet<string> seen, CancellationToken cancellationToken)
    {
        try
        {
            var pipeline = services.GetRequiredService<IRecordPipeline>();
            var unresolved = await ResolveAsync(job, services, pipeline, values, cancellationToken);
            if (unresolved.Count > 0)
            {
                return (unresolved, true);
            }

            // Yayınlı kural denetimi devredeyse sabit "kayıtlı kayıtla eşleşme" sorgusunun yerini alır; dosya içi tekrar denetimi her durumda aynen çalışır.
            var ruleWarnings = await CheckRulesAsync(job, services, values, cancellationToken);
            var (warnings, duplicates) = await MatchAsync(pipeline, job, values, seen, ruleWarnings is null, cancellationToken);
            if (duplicates.Count > 0)
            {
                return (duplicates, true);
            }

            if (ruleWarnings is { Count: > 0 })
            {
                warnings = [.. warnings, .. ruleWarnings];
            }

            var command = new RecordCommand(job.Definition.EntityKey, null, values, Source: ExecutionSource.Import)
            {
                Reason = job.RunAutomation ? null : EventReasons.Import,
            };
            var result = job.Mode == ImportRunMode.Apply
                ? await pipeline.CreateAsync(command, cancellationToken)
                : await RehearseAsync(pipeline, command, cancellationToken);
            // Boru hattının anahtarlı iletileri de koşuyu başlatan üyenin diline çevrilir.
            return result.IsSuccess ? (warnings, true) : (ImportRows.FromRecordError(texts.Translate(job.Language, result.Error!), values), false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Satırın değeri günlüğe yazılmaz; tek satırın beklenmedik hatası koşuyu durdurmaz.
            logger.LogError(exception, "İçe aktarma satırı işlenemedi ({EntityKey}).", job.Definition.EntityKey);
            return ([new ImportRowProblem(null, ImportIssueCodes.SystemError, ImportIssueSeverity.Error, HostMessages.Imports.RowUnexpected)], false);
        }
    }

    // Boru hattı olduğu gibi çalışır, işlem sonda geri alınır: kayıt, denetim ve olay yazılmaz.
    private static async Task<RecordResult<RecordData>> RehearseAsync(IRecordPipeline pipeline, RecordCommand command, CancellationToken cancellationToken)
    {
        RecordResult<RecordData>? outcome = null;
        await pipeline.RunAtomicAsync<bool>(
            async ct =>
            {
                outcome = await pipeline.CreateAsync(command, ct);
                return RecordResult<bool>.Fail(RecordErrorCode.Conflict, HostMessages.Imports.DryRunNotWritten);
            },
            cancellationToken);
        return outcome!;
    }

    /// <summary>
    /// Mükerrer denetimi (ADR-0013). Olası eşleşme uyarıdır, satırı engellemez; dosya içi kesin tekrar satır hatasıdır (kayıtlı kaydı depo reddeder).
    /// Sorgu kullanıcının kapsamında çalışır, göremediği kaydın varlığını sezdirmez.
    /// </summary>
    private async Task<(IReadOnlyList<ImportRowProblem> Warnings, IReadOnlyList<ImportRowProblem> Duplicates)> MatchAsync(
        IRecordPipeline pipeline, ImportJob job, JsonObject values, HashSet<string> seen, bool lookupExisting, CancellationToken cancellationToken)
    {
        var warnings = new List<ImportRowProblem>();
        var duplicates = new List<ImportRowProblem>();
        foreach (var rule in job.Definition.MatchRules)
        {
            if (values[rule.Field]?.ToString() is not { Length: > 0 } value || job.Fields.FirstOrDefault(f => f.Key == rule.Field) is not { } field)
            {
                continue;
            }

            if (!seen.Add(rule.Field + "\n" + value.ToLowerInvariant()))
            {
                if (rule.Exact)
                {
                    duplicates.Add(new ImportRowProblem(rule.Field, ImportIssueCodes.DuplicateExact, ImportIssueSeverity.Error, Text(job.Language, HostMessages.Imports.RepeatedInFile(field.Label))));
                }
                else
                {
                    warnings.Add(Possible(rule.Field, Text(job.Language, HostMessages.Imports.RepeatedInFileRows(field.Label))));
                }

                continue;
            }

            if (!lookupExisting || rule.Filter is not { } filter || rule.Exact)
            {
                continue;
            }

            var found = await pipeline.QueryAsync(
                new RecordQuery(job.Definition.EntityKey, PageSize: 1, Filters: new Dictionary<string, string> { [filter] = value }), cancellationToken);
            if (found.IsSuccess && found.Value!.TotalCount > 0)
            {
                warnings.Add(Possible(rule.Field, Text(job.Language, HostMessages.Imports.ExistingRecord(field.Label))));
            }
        }

        return (warnings, duplicates);
    }

    /// <summary>
    /// Yayınlı mükerrer kurallarıyla denetim (ICrmDuplicateCheck). Denetim devrede değilse (sağlayan modül yok, ayar kapalı, yayınlı kural yok) ya da
    /// çağrı hata verirse null döner ve çağıran eski sabit kuralları uygular; hata satırı durdurmaz. Sonuç yalnızca uyarıdır (ADR-0013), satır yine alınır.
    /// Kural adı ve görünen kayıt adı düz metindir; çıktıyı yazan katman kodlar.
    /// </summary>
    private async Task<List<ImportRowProblem>?> CheckRulesAsync(ImportJob job, IServiceProvider services, JsonObject values, CancellationToken cancellationToken)
    {
        if (services.GetService<ICrmDuplicateCheck>() is not { } check)
        {
            return null;
        }

        try
        {
            job.RulesApplicable ??= await check.IsApplicableAsync(job.Definition.EntityKey, cancellationToken);
            if (job.RulesApplicable != true)
            {
                return null;
            }

            var input = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (key, node) in values)
            {
                input[key] = node?.ToString();
            }

            var result = await check.CheckImportRowAsync(new CrmDuplicateQuery(job.Definition.EntityKey, input), cancellationToken);
            if (!result.Applicable || result.Error is not null)
            {
                if (result.Error is not null)
                {
                    logger.LogWarning("İçe aktarma mükerrer denetimi yapılamadı ({EntityKey}); sabit denetim uygulanır.", job.Definition.EntityKey);
                }

                return null;
            }

            var warnings = new List<ImportRowProblem>();
            foreach (var match in result.Matches.Take(MaxRuleWarningsPerRow))
            {
                var message = match.VisibleName is { Length: > 0 } name
                    ? HostMessages.Imports.DuplicateRuleWithRecord(match.RuleName, name)
                    : HostMessages.Imports.DuplicateRule(match.RuleName);
                warnings.Add(Possible(null, Text(job.Language, message)));
            }

            return warnings;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "İçe aktarma mükerrer denetimi başarısız ({EntityKey}); sabit denetim uygulanır.", job.Definition.EntityKey);
            job.RulesApplicable ??= false;
            return null;
        }
    }

    private const int MaxRuleWarningsPerRow = 5;

    /// <summary>Bağlantı hücrelerini kayıt kimliğine çevirir. Aynı değer koşu boyunca bir kez çözülür; bulunamayan ya da birden çok eşleşen değer satır hatasıdır.</summary>
    private static async Task<IReadOnlyList<ImportRowProblem>> ResolveAsync(
        ImportJob job, IServiceProvider services, IRecordPipeline pipeline, JsonObject values, CancellationToken cancellationToken)
    {
        var problems = new List<ImportRowProblem>();
        foreach (var field in job.Fields.Where(f => f.Type is ImportFieldType.Reference or ImportFieldType.User))
        {
            if (values[field.Key]?.ToString() is not { Length: > 0 } text)
            {
                continue;
            }

            var cacheKey = field.Key + "\n" + text.ToLowerInvariant();
            if (!job.Resolved.TryGetValue(cacheKey, out var id))
            {
                (id, var error) = field.Type == ImportFieldType.User
                    ? await FindMemberAsync(services, job.Tenant.TenantId, field, text, cancellationToken)
                    : await FindRecordAsync(pipeline, field, text, cancellationToken);
                if (error is not null)
                {
                    problems.Add(new ImportRowProblem(field.Key, ImportIssueCodes.LookupUnresolved, ImportIssueSeverity.Error, error));
                    continue;
                }

                job.Resolved[cacheKey] = id;
            }

            values[field.Key] = id.ToString();
        }

        return problems;
    }

    private static async Task<(Guid Id, ServerMessage? Error)> FindRecordAsync(IRecordPipeline pipeline, ImportField field, string text, CancellationToken cancellationToken)
    {
        foreach (var filter in field.Reference!.Filters)
        {
            var found = await pipeline.QueryAsync(
                new RecordQuery(field.Reference.EntityKey, PageSize: 2, Filters: new Dictionary<string, string> { [filter] = text }), cancellationToken);
            if (found.IsSuccess && found.Value!.TotalCount == 1)
            {
                return (found.Value.Items[0].Id, null);
            }

            if (found.IsSuccess && found.Value!.TotalCount > 1)
            {
                return (Guid.Empty, HostMessages.Imports.AmbiguousReference(field.Label));
            }
        }

        return (Guid.Empty, HostMessages.Imports.ReferenceNotFound(field.Label));
    }

    // Destek erişimi etkin üye değildir (ADR-0028): kayıt sahibi yalnızca etkin üyelerden seçilir.
    private static async Task<(Guid Id, ServerMessage? Error)> FindMemberAsync(
        IServiceProvider services, Guid tenantId, ImportField field, string email, CancellationToken cancellationToken)
    {
        var db = services.GetRequiredService<ModulixDbContext>();
        var user = await db.Memberships.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.Status == MembershipStatus.Active)
            .Join(db.Users.AsNoTracking(), m => m.UserId, u => u.Id, (m, u) => new { u.Id, u.Email })
            .Where(u => u.Email == email)
            .Select(u => (Guid?)u.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return user is { } id ? (id, null) : (Guid.Empty, HostMessages.Imports.NotActiveMember(field.Label));
    }

    private static ImportRowProblem Possible(string? key, string message) =>
        new(key, ImportIssueCodes.DuplicatePossible, ImportIssueSeverity.Warning, message);

    private AsyncServiceScope Scope(TenantContext tenant, CompanyContext? company)
    {
        var scope = tenantScopes.Create(tenant);
        scope.ServiceProvider.GetRequiredService<HttpCompanyContextAccessor>().Current = company;
        return scope;
    }

    private static async Task<bool> TryLockAsync(SqlConnection connection, Guid tenantId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource = @name, @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = @wait; SELECT @r;";
        command.Parameters.AddWithValue("@name", LockResource(tenantId));
        command.Parameters.AddWithValue("@wait", LockWaitMilliseconds);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) >= 0;
    }

    private async Task ReleaseAsync(SqlConnection connection, Guid tenantId)
    {
        await using (connection)
        {
            try
            {
                if (connection.State == System.Data.ConnectionState.Open)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = "IF APPLOCK_MODE(N'public', @name, N'Session') <> N'NoLock' EXEC sys.sp_releaseapplock @Resource = @name, @LockOwner = N'Session';";
                    command.Parameters.AddWithValue("@name", LockResource(tenantId));
                    await command.ExecuteNonQueryAsync(CancellationToken.None);
                }
            }
            catch (SqlException exception)
            {
                // Bağlantı kopmuşsa oturum kilidi zaten düşmüştür.
                logger.LogWarning(exception, "İçe aktarma kilidi bırakılamadı.");
            }
        }
    }

    private sealed record ImportJob(
        ImportDefinition Definition, IReadOnlyList<ImportField> Fields, ImportRunMode Mode, string FileName, ImportFileContent File, ImportColumnMap Columns,
        ImportRun Run, IssueList Issues, ModulixDbContext Db, TenantContext Tenant, CompanyContext? Company, string Correlation, bool RunAutomation, string Language)
    {
        public Dictionary<string, Guid> Resolved { get; } = new(StringComparer.Ordinal);

        /// <summary>Yayınlı kural denetimi bu koşuda devrede mi; ilk satırda bir kez sorulur (null: henüz sorulmadı).</summary>
        public bool? RulesApplicable { get; set; }
    }

    /// <summary>Koşunun sorunları; üst sınırın ötesi saklanmaz (hatalı satır sayısı yine doğrudur).</summary>
    private sealed class IssueList(Guid tenantId, Guid runId, TimeProvider time)
    {
        private readonly List<ImportRowIssue> items = [];

        public void Add(int rowNo, ImportRowProblem problem)
        {
            if (items.Count < ImportRun.MaxStoredIssues)
            {
                items.Add(ImportRowIssue.Create(tenantId, runId, rowNo, problem.ColumnKey, problem.Code, problem.Severity, problem.Message, time.GetUtcNow()));
            }
        }

        public void AddRange(int rowNo, IEnumerable<ImportRowProblem> problems)
        {
            foreach (var problem in problems)
            {
                Add(rowNo, problem);
            }
        }

        // Son yazım uygulama kapanırken de tamamlanmalıdır.
        public async Task SaveAsync(ModulixDbContext db)
        {
            db.ImportRowIssues.AddRange(items);
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }
}
