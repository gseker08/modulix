using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Toplu silme (ADR-0072 uzantısı, dilim 3a): önizleme, iş oluşturma ve "hemen çalıştır". Sayım, örnek ve silme <b>çağıranın izin, veri kapsamı ve alan
/// yetkisiyle</b> kayıt boru hattından yapılır; her kayıt <see cref="IRecordPipeline.DeleteAsync"/> ile kendi işleminde silinir (izin, yazma kapsamı, denetim ve olay
/// boru hattındadır). Bir kaydın hatası ötekileri etkilemez: her kayıt kendi işleminde, kilit alınarak (izleyici temizlenir) çalışır; bağlı kaydı olan atlanır.
/// Tenant başına aynı anda tek çalışma vardır (çalışma satırı + filtreli benzersiz dizin; 15 dakika canlılık işareti güncellenmeyen satır devralınır).
/// Senkron çalışma en çok <c>Crm:BulkDelete:SyncLimit</c> (varsayılan 1000) kayıt ve ~25 sn ile sınırlıdır; kalan iş "Scheduled" kalır (devamı sahibin yetkisiyle işçide, dilim 3b).
/// Çalışma sonuçlarında yalnızca kayıt kimlikleri ve neden kodları saklanır, kayıt verisi saklanmaz.
/// </summary>
internal sealed class BulkDeleteService(
    IRecordPipeline pipeline, IModuleData data, IJournalWriter journal, ITransactionLock locks, ITenantContextAccessor tenant, ITenantClock clock,
    ICurrentAccess access, BulkDeleteGate gate, TimeProvider time, IConfiguration configuration)
{
    public const int SampleCount = 20;

    private const int DefaultSyncLimit = 1000;
    private const int FlushEvery = 50;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(25);


    // ---------------------------------------------------------------- Önizleme

    public async Task<RecordResult<BulkDeletePreviewDto>> PreviewAsync(BulkDeletePreviewRequest request, CancellationToken cancellationToken)
    {
        if (tenant.Current is null)
        {
            return RecordResult<BulkDeletePreviewDto>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        (BulkDeletePlan? plan, List<RecordFieldError> errors) = BulkDeleteRules.Plan(request.EntityType, request.Criteria, request.AgeMonths);
        if (plan is null)
        {
            return RecordResult<BulkDeletePreviewDto>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, errors);
        }

        if (!await CanDeleteAsync(plan.Type, cancellationToken))
        {
            return RecordResult<BulkDeletePreviewDto>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied);
        }

        DateTimeOffset? threshold = await ThresholdAsync(plan, cancellationToken);
        RecordResult<int> count = await CountAsync(plan, threshold, cancellationToken);
        if (!count.IsSuccess)
        {
            return RecordResult<BulkDeletePreviewDto>.Fail(count.Error!);
        }

        int converted = 0;
        if (BulkDeleteRules.ConvertedFilters(plan, threshold) is { } convertedFilters)
        {
            RecordResult<RecordPage> page = await pipeline.QueryAsync(
                new RecordQuery(plan.Type.EntityKey, 1, 1, null, convertedFilters) { Bulk = true }, cancellationToken);
            if (!page.IsSuccess)
            {
                return RecordResult<BulkDeletePreviewDto>.Fail(page.Error!);
            }

            converted = page.Value!.TotalCount;
        }

        List<BulkDeleteSampleDto> samples = [];
        foreach (Dictionary<string, string> filters in BulkDeleteRules.DeletableFilterSets(plan, threshold))
        {
            if (samples.Count >= SampleCount)
            {
                break;
            }

            RecordResult<RecordPage> page = await pipeline.QueryAsync(
                new RecordQuery(plan.Type.EntityKey, 1, SampleCount, null, filters) { Bulk = true }, cancellationToken);
            if (!page.IsSuccess)
            {
                return RecordResult<BulkDeletePreviewDto>.Fail(page.Error!);
            }

            samples.AddRange(page.Value!.Items.Take(SampleCount - samples.Count).Select(r => new BulkDeleteSampleDto(r.Id, SampleName(plan.Type, r))));
        }

        return RecordResult<BulkDeletePreviewDto>.Ok(new BulkDeletePreviewDto(
            plan.Type.EntityType, plan.Criteria, plan.AgeMonths, count.Value, converted, plan.Hash, samples));
    }

    // ---------------------------------------------------------------- Oluşturma

    public async Task<RecordResult<BulkDeleteJobDto>> CreateAsync(CreateBulkDeleteRequest request, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return RecordResult<BulkDeleteJobDto>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        List<RecordFieldError> errors = [];
        string name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            errors.Add(new RecordFieldError("name", ServerMessages.Validation.Required));
        }
        else if (name.Length > BulkDeleteJob.NameMaxLength)
        {
            errors.Add(new RecordFieldError("name", ServerMessages.Validation.MaxLength(BulkDeleteJob.NameMaxLength)));
        }

        if (request.MaxPerRun < BulkDeleteLimits.MinPerRun || request.MaxPerRun > BulkDeleteLimits.MaxPerRun)
        {
            errors.Add(new RecordFieldError("maxPerRun", CrmMessages.BulkDeletes.InvalidMaxPerRun(BulkDeleteLimits.MinPerRun, BulkDeleteLimits.MaxPerRun)));
        }

        // Zamanlama: Now (taslak, elle çalıştırılır) ya da Scheduled (ilk çalışma ≥ 5 dk sonra; yineleme yalnız zamanlıda).
        string mode = string.IsNullOrWhiteSpace(request.Mode) ? BulkDeleteMode.Now : request.Mode.Trim();
        string recurrence = string.IsNullOrWhiteSpace(request.Recurrence) ? BulkDeleteRecurrence.None : request.Recurrence.Trim();
        bool scheduled = mode == BulkDeleteMode.Scheduled;
        if (!BulkDeleteMode.All.Contains(mode))
        {
            errors.Add(new RecordFieldError("mode", CrmMessages.BulkDeletes.InvalidMode));
        }

        if (!BulkDeleteRecurrence.All.Contains(recurrence))
        {
            errors.Add(new RecordFieldError("recurrence", CrmMessages.BulkDeletes.InvalidRecurrence));
        }
        else if (!scheduled && recurrence != BulkDeleteRecurrence.None && BulkDeleteMode.All.Contains(mode))
        {
            errors.Add(new RecordFieldError("recurrence", CrmMessages.BulkDeletes.RecurrenceNeedsSchedule));
        }

        DateTimeOffset now = time.GetUtcNow();
        if (scheduled)
        {
            if (request.FirstRunAt is not { } firstRun)
            {
                errors.Add(new RecordFieldError("firstRunAt", CrmMessages.BulkDeletes.FirstRunRequired));
            }
            else if (firstRun < now.AddMinutes(BulkDeleteRules.MinFirstRunMinutes))
            {
                errors.Add(new RecordFieldError("firstRunAt", CrmMessages.BulkDeletes.FirstRunTooSoon(BulkDeleteRules.MinFirstRunMinutes)));
            }
            else if (firstRun > now.AddDays(BulkDeleteRules.MaxFirstRunDays))
            {
                errors.Add(new RecordFieldError("firstRunAt", CrmMessages.BulkDeletes.FirstRunTooFar(BulkDeleteRules.MaxFirstRunDays)));
            }
        }
        else if (request.FirstRunAt is not null && BulkDeleteMode.All.Contains(mode))
        {
            errors.Add(new RecordFieldError("firstRunAt", CrmMessages.BulkDeletes.FirstRunNotAllowed));
        }

        (BulkDeletePlan? plan, List<RecordFieldError> planErrors) = BulkDeleteRules.Plan(request.EntityType, request.Criteria, request.AgeMonths);
        errors.AddRange(planErrors);
        if (plan is null || errors.Count > 0)
        {
            return RecordResult<BulkDeleteJobDto>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, errors);
        }

        if (!await access.HasPermissionAsync(CrmModule.Permissions.BulkDeletesRun, cancellationToken) || !await CanDeleteAsync(plan.Type, cancellationToken))
        {
            return RecordResult<BulkDeleteJobDto>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied);
        }

        // Önizlemedeki ölçüt değişmemiş olmalı; sayı sunucuda taze yeniden sayılır ve yazılan sayıyla eşleşmelidir.
        if (!string.Equals(request.CriteriaHash, plan.Hash, StringComparison.OrdinalIgnoreCase))
        {
            return Invalid("criteriaHash", CrmMessages.BulkDeletes.HashMismatch);
        }

        DateTimeOffset? threshold = await ThresholdAsync(plan, cancellationToken);
        RecordResult<int> count = await CountAsync(plan, threshold, cancellationToken);
        if (!count.IsSuccess)
        {
            return RecordResult<BulkDeleteJobDto>.Fail(count.Error!);
        }

        // Hemen çalışan işte sayı yazılarak onaylanır; zamanlı ve yinelenen işte sayı her çalışmada değiştiği için üst sınır (çalışma başına) yazılır.
        if (scheduled)
        {
            if (request.ConfirmedCount != request.MaxPerRun)
            {
                return Invalid("confirmedCount", CrmMessages.BulkDeletes.CapMismatch(request.MaxPerRun));
            }
        }
        else
        {
            if (count.Value == 0)
            {
                return Invalid("criteria", CrmMessages.BulkDeletes.NothingToDelete);
            }

            if (count.Value > BulkDeleteLimits.MaxPerRun)
            {
                return Invalid("criteria", CrmMessages.BulkDeletes.TooManyRecords(BulkDeleteLimits.MaxPerRun));
            }

            if (request.ConfirmedCount != count.Value)
            {
                return Invalid("confirmedCount", CrmMessages.BulkDeletes.CountMismatch(count.Value));
            }
        }

        RecordResult<RecordData> created;
        using (gate.Open(CrmModule.Permissions.BulkDeletesRun))
        {
            created = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.BulkDelete, null, new JsonObject
            {
                ["name"] = name,
                ["entityType"] = plan.Type.EntityType,
                ["criteria"] = plan.Criteria,
                ["ageMonths"] = plan.AgeMonths,
                ["mode"] = mode,
                ["recurrence"] = recurrence,
                ["status"] = scheduled ? BulkDeleteJobStatus.Scheduled : BulkDeleteJobStatus.Draft,
                ["nextRunAt"] = scheduled ? request.FirstRunAt!.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : null,
                ["ownerUserId"] = me.UserId.ToString(),
                ["ownerMembershipId"] = me.MembershipId.ToString(),
                ["maxPerRun"] = request.MaxPerRun,
                ["confirmedCount"] = scheduled ? request.MaxPerRun : count.Value,
                ["criteriaHash"] = plan.Hash,
                ["notifyOwner"] = request.NotifyOwner,
            }), cancellationToken);
        }

        return created.IsSuccess ? RecordResult<BulkDeleteJobDto>.Ok(ToDto(created.Value!, me.MembershipId)) : RecordResult<BulkDeleteJobDto>.Fail(created.Error!);
    }

    private static RecordResult<BulkDeleteJobDto> Invalid(string field, ServerMessage message) =>
        RecordResult<BulkDeleteJobDto>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, [new RecordFieldError(field, message)]);

    // ---------------------------------------------------------------- Okuma

    public async Task<RecordResult<BulkDeleteListDto>> ListAsync(string? tab, string? search, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return RecordResult<BulkDeleteListDto>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        string selected = string.IsNullOrWhiteSpace(tab) ? BulkDeleteJobRecordStore.Tabs.All : tab.Trim();
        if (!BulkDeleteJobRecordStore.Tabs.Every.Contains(selected))
        {
            return RecordResult<BulkDeleteListDto>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                [new RecordFieldError("tab", ServerMessages.Record.ValidationFailed)]);
        }

        RecordResult<RecordPage> result = await pipeline.QueryAsync(
            new RecordQuery(CrmModule.Entities.BulkDelete, Math.Max(page ?? 1, 1), Math.Clamp(pageSize ?? 25, 1, 100),
                string.IsNullOrWhiteSpace(search) ? null : search.Trim(), new Dictionary<string, string> { ["tab"] = selected }),
            cancellationToken);
        if (!result.IsSuccess)
        {
            return RecordResult<BulkDeleteListDto>.Fail(result.Error!);
        }

        RecordPage found = result.Value!;
        return RecordResult<BulkDeleteListDto>.Ok(new BulkDeleteListDto(
            [.. found.Items.Select(r => ToDto(r, me.MembershipId))], found.Page, found.PageSize, found.TotalCount));
    }

    public async Task<RecordResult<BulkDeleteJobDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return RecordResult<BulkDeleteJobDto>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        RecordResult<RecordData> job = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.BulkDelete, id), cancellationToken);
        return job.IsSuccess ? RecordResult<BulkDeleteJobDto>.Ok(ToDto(job.Value!, me.MembershipId)) : RecordResult<BulkDeleteJobDto>.Fail(job.Error!);
    }

    public async Task<RecordResult<IReadOnlyList<BulkDeleteRunDto>>> GetRunsAsync(Guid id, CancellationToken cancellationToken)
    {
        // İşin görünürlüğü kayıt boru hattında (çağıranın izni ve "yalnızca kendi işleri" kısıtı) denetlenir; çalışmalar işe bağlıdır.
        RecordResult<RecordData> job = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.BulkDelete, id), cancellationToken);
        if (!job.IsSuccess)
        {
            return RecordResult<IReadOnlyList<BulkDeleteRunDto>>.Fail(job.Error!);
        }

        List<BulkDeleteRun> runs = await data.Set<BulkDeleteRun>().AsNoTracking()
            .Where(r => r.JobId == id).OrderByDescending(r => r.StartedAt).Take(100).ToListAsync(cancellationToken);
        return RecordResult<IReadOnlyList<BulkDeleteRunDto>>.Ok([.. runs.Select(ToDto)]);
    }

    // ---------------------------------------------------------------- Çalıştırma

    public async Task<RecordResult<BulkDeleteRunResultDto>> RunNowAsync(Guid id, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return RecordResult<BulkDeleteRunResultDto>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        RecordResult<RecordData> found = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.BulkDelete, id), cancellationToken);
        if (!found.IsSuccess)
        {
            return RecordResult<BulkDeleteRunResultDto>.Fail(found.Error!);
        }

        BulkDeleteJobDto job = ToDto(found.Value!, me.MembershipId);
        if (!job.IsMine)
        {
            return RecordResult<BulkDeleteRunResultDto>.Fail(RecordErrorCode.PermissionDenied, CrmMessages.BulkDeletes.OwnerOnly);
        }

        BulkDeletePlan? plan = BulkDeleteRules.PlanOf(job.EntityType, job.Criteria, job.AgeMonths);
        if (plan is null)
        {
            return RecordResult<BulkDeleteRunResultDto>.Fail(RecordErrorCode.Conflict, CrmMessages.BulkDeletes.NotRunnable);
        }

        // Her çalışmada izin yeniden denetlenir (rol sonradan değişmiş olabilir).
        if (!await access.HasPermissionAsync(CrmModule.Permissions.BulkDeletesRun, cancellationToken) || !await CanDeleteAsync(plan.Type, cancellationToken))
        {
            return RecordResult<BulkDeleteRunResultDto>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied);
        }

        if (job.Status is not (BulkDeleteJobStatus.Draft or BulkDeleteJobStatus.Scheduled))
        {
            return RecordResult<BulkDeleteRunResultDto>.Fail(RecordErrorCode.Conflict, CrmMessages.BulkDeletes.NotRunnable);
        }

        DateTimeOffset startedAt = time.GetUtcNow();
        BulkDeleteRun run = new()
        {
            JobId = id,
            Slot = startedAt,
            Status = BulkDeleteRunStatus.Running,
            StartedAt = startedAt,
            LastHeartbeatAt = startedAt,
            Mode = BulkDeleteRunMode.Api,
        };
        RecordResult<bool> claimed = await pipeline.RunAtomicAsync(token => ClaimAsync(me, found.Value!, run, token), cancellationToken);
        if (!claimed.IsSuccess)
        {
            return RecordResult<BulkDeleteRunResultDto>.Fail(claimed.Error!);
        }

        return await ExecuteAsync(me, job, plan, run.Id, startedAt, new RunOptions(SyncLimit(), ExecutionSource.Api, null), cancellationToken);
    }

    // Tenant kilidi altında: bayat Running çalışmaları devralır, çalışan varsa 409, yoksa çalışma satırını ve işin Running durumunu tek işlemde yazar.
    private async Task<RecordResult<bool>> ClaimAsync(TenantContext me, RecordData job, BulkDeleteRun run, CancellationToken token)
    {
        await locks.AcquireAsync(ClaimLockName(me.TenantId), token);
        await ReapStaleAsync(token);

        if (await data.Set<BulkDeleteRun>().AsNoTracking().AnyAsync(r => r.Status == BulkDeleteRunStatus.Running, token))
        {
            return RecordResult<bool>.Fail(RecordErrorCode.Conflict, CrmMessages.BulkDeletes.AlreadyRunning);
        }

        // Staleliği devralmış olabilir: işin durumu yeniden okunur.
        RecordResult<RecordData> current = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.BulkDelete, job.Id), token);
        if (!current.IsSuccess)
        {
            return RecordResult<bool>.Fail(current.Error!);
        }

        if (Text(current.Value!, "status") is not (BulkDeleteJobStatus.Draft or BulkDeleteJobStatus.Scheduled))
        {
            return RecordResult<bool>.Fail(RecordErrorCode.Conflict, CrmMessages.BulkDeletes.NotRunnable);
        }

        journal.Add(run);
        RecordResult<RecordData> started;
        using (gate.Open(CrmModule.Permissions.BulkDeletesRun))
        {
            started = await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.BulkDelete, job.Id, new JsonObject
            {
                ["status"] = BulkDeleteJobStatus.Running,
                ["stopReason"] = null,
                ["nextRunAt"] = null,
            }), token);
        }

        if (started.IsSuccess)
        {
            return RecordResult<bool>.Ok(true);
        }

        // Benzersiz dizin (tenant başına tek Running) yarışta ikinci ekleyeni reddeder.
        return started.Error!.MessageKey == ServerMessages.Record.DuplicateKey.Key
            ? RecordResult<bool>.Fail(RecordErrorCode.Conflict, CrmMessages.BulkDeletes.AlreadyRunning)
            : RecordResult<bool>.Fail(started.Error);
    }

    // 15 dakikadır canlılık işareti güncellenmeyen çalışmaları Failed yapar, işlerini Stopped("stale") kapatır; işlerin kimliklerini döner.
    private async Task<List<Guid>> ReapStaleAsync(CancellationToken token)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset cutoff = now - StaleAfter;

        List<Guid> staleJobs = await data.Set<BulkDeleteRun>().AsNoTracking()
            .Where(r => r.Status == BulkDeleteRunStatus.Running && r.LastHeartbeatAt < cutoff).Select(r => r.JobId).ToListAsync(token);
        if (staleJobs.Count == 0)
        {
            return [];
        }

        await data.Set<BulkDeleteRun>()
            .Where(r => r.Status == BulkDeleteRunStatus.Running && r.LastHeartbeatAt < cutoff)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, BulkDeleteRunStatus.Failed)
                .SetProperty(r => r.StopReason, BulkDeleteRules.StopReasons.Stale)
                .SetProperty(r => r.FinishedAt, now), token);
        List<Guid> distinct = [.. staleJobs.Distinct()];
        foreach (Guid jobId in distinct)
        {
            await UpdateJobAsync(jobId, new JsonObject
            {
                ["status"] = BulkDeleteJobStatus.Stopped,
                ["stopReason"] = BulkDeleteRules.StopReasons.Stale,
                ["nextRunAt"] = null,
            }, token);
        }

        return distinct;
    }

    private static string ClaimLockName(Guid tenantId) => $"crm.bulk-delete:{tenantId:N}";

    private static string ItemLockName(Guid tenantId) => $"crm.bulk-delete-item:{tenantId:N}";

    /// <summary>Çalışmanın yolu: tek çalışmada en çok silinecek kayıt, silme kaynağı ve (zamanlı çalışmada) planlanan yuva.</summary>
    private sealed record RunOptions(int Take, ExecutionSource Source, DateTimeOffset? Slot);

    // Silme döngüsü iki yoldan çağrılır: çağıranın kimliğiyle (uç nokta) ve sahibin kimliğiyle (zamanlı iş, taze sahip kapsamı); aynı kod, aynı kayıt başına işlem.
    private async Task<RecordResult<BulkDeleteRunResultDto>> ExecuteAsync(
        TenantContext me, BulkDeleteJobDto job, BulkDeletePlan plan, Guid runId, DateTimeOffset startedAt, RunOptions options, CancellationToken cancellationToken)
    {
        Stopwatch watch = Stopwatch.StartNew();
        int matched = 0;
        int deleted = 0;
        int skipped = 0;
        int failed = 0;
        int attempted = 0;
        string? stopReason = null;
        string jobStatus = BulkDeleteJobStatus.Completed;
        bool externallyStopped = false;
        List<(Guid Id, string Outcome, string? Reason)> pending = [];
        RecordError? error = null;

        try
        {
            DateTimeOffset? threshold = await ThresholdAsync(plan, cancellationToken);
            RecordResult<int> count = await CountAsync(plan, threshold, cancellationToken);
            if (!count.IsSuccess)
            {
                error = count.Error;
            }
            else
            {
                matched = count.Value;
            }

            // Yeniden sayımda onaylanandan fazla kayıt varsa (ölçüt büyümüş) hiçbir şey silinmez.
            // Yalnız hemen çalışan işte: onaylanan sayı kesindir. Zamanlı ve yinelenen işte her çalışmanın üst sınırı MaxPerRun'dır.
            if (error is null && job.Mode == BulkDeleteMode.Now && matched > job.ConfirmedCount - job.TotalDeleted)
            {
                stopReason = BulkDeleteRules.StopReasons.CriteriaGrew;
                jobStatus = BulkDeleteJobStatus.Stopped;
            }
            else if (error is null)
            {
                int take = Math.Min(job.MaxPerRun, options.Take);
                RecordResult<List<Guid>> ids = await CollectAsync(plan, threshold, take, cancellationToken);
                if (!ids.IsSuccess)
                {
                    error = ids.Error;
                }
                else
                {
                    foreach (Guid recordId in ids.Value!)
                    {
                        if (watch.Elapsed > TimeBudget)
                        {
                            break;
                        }

                        (string outcome, string? reason) = await DeleteOneAsync(me, plan.Type.EntityKey, recordId, options.Source, cancellationToken);
                        attempted++;
                        switch (outcome)
                        {
                            case BulkDeleteOutcome.Deleted:
                                deleted++;
                                break;
                            case BulkDeleteOutcome.Skipped:
                                skipped++;
                                break;
                            default:
                                failed++;
                                break;
                        }

                        pending.Add((recordId, outcome, reason));
                        if (attempted % FlushEvery == 0)
                        {
                            externallyStopped = await FlushAsync(me, runId, pending, matched, deleted, skipped, failed, cancellationToken);
                            pending.Clear();
                            if (externallyStopped)
                            {
                                break;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = new RecordError(RecordErrorCode.Conflict, CrmMessages.BulkDeletes.Failed);
        }
        catch (OperationCanceledException)
        {
            // İstemci iptali: o ana kadar yapılan iş kaydedilir, iş durdurulmuş sayılır.
            externallyStopped = true;
        }

        // Sonuç yazımı istek iptal edilse bile tamamlanır.
        CancellationToken done = CancellationToken.None;
        string runStatus;
        if (error is not null)
        {
            runStatus = BulkDeleteRunStatus.Failed;
            jobStatus = BulkDeleteJobStatus.Failed;
            stopReason = BulkDeleteRules.StopReasons.Error;
        }
        else if (externallyStopped || await IsStoppedAsync(runId, done))
        {
            runStatus = BulkDeleteRunStatus.Stopped;
            jobStatus = BulkDeleteJobStatus.Stopped;
            stopReason = BulkDeleteRules.StopReasons.User;
        }
        else if (stopReason is not null)
        {
            runStatus = BulkDeleteRunStatus.Stopped;
        }
        else
        {
            runStatus = BulkDeleteRunStatus.Completed;
        }

        int cumulative = job.TotalDeleted + job.TotalSkipped + job.TotalFailed + attempted;

        // Hemen çalışan işte kalan, onaylanan sayıyla sınırlıdır. Zamanlı işte atlanan (bağlı kaydı olan) kayıtlar bir sonraki sorguda yine gelir; sonsuz döngüye
        // girmemek için kalan yalnızca bu çalışma bir şey sildiyse sürer (ilerleme yoksa bu yuva biter, atlananlar sonraki yuvada yeniden denenir).
        int remaining = runStatus != BulkDeleteRunStatus.Completed ? 0
            : job.Mode == BulkDeleteMode.Now ? Math.Max(0, Math.Min(matched - attempted, job.ConfirmedCount - cumulative))
            : deleted > 0 ? Math.Max(0, matched - attempted) : 0;
        DateTimeOffset finishedAt = time.GetUtcNow();
        DateTimeOffset? nextRunAt = null;
        if (remaining > 0)
        {
            jobStatus = BulkDeleteJobStatus.Scheduled;
            nextRunAt = finishedAt;
        }
        else if (runStatus == BulkDeleteRunStatus.Completed && job.Recurrence != BulkDeleteRecurrence.None && job.Mode == BulkDeleteMode.Scheduled)
        {
            // Yinelenen iş: bir sonraki yuva (planlanan yuvadan, tenant saat diliminde); elle çalıştırmada henüz gelmemiş yuva korunur.
            TenantDay day = await clock.GetAsync(CancellationToken.None);
            nextRunAt = BulkDeleteRules.NextOccurrence(job.Recurrence, options.Slot ?? job.NextRunAt ?? startedAt, finishedAt, day.Zone);
            jobStatus = BulkDeleteJobStatus.Scheduled;
        }

        await pipeline.RunAtomicAsync(async token =>
        {
            await locks.AcquireAsync(ItemLockName(me.TenantId), token);
            AddItems(me, runId, pending);
            await journal.SaveAsync(token);
            await data.Set<BulkDeleteRun>().Where(r => r.Id == runId).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, runStatus)
                .SetProperty(r => r.FinishedAt, finishedAt)
                .SetProperty(r => r.LastHeartbeatAt, finishedAt)
                .SetProperty(r => r.Matched, matched)
                .SetProperty(r => r.Deleted, deleted)
                .SetProperty(r => r.Skipped, skipped)
                .SetProperty(r => r.Failed, failed)
                .SetProperty(r => r.Remaining, remaining)
                .SetProperty(r => r.StopReason, stopReason), token);
            return RecordResult<bool>.Ok(true);
        }, done);

        // Özet denetim kaydı: iş güncellemesi boru hattından geçer (durum ve toplamlar; silinen kayıtların verisi yok, kimlikler çalışma satırlarındadır).
        RecordResult<RecordData> updated = await pipeline.RunAtomicAsync(async token =>
        {
            await locks.AcquireAsync(ItemLockName(me.TenantId), token);
            return await UpdateJobAsync(job.Id, new JsonObject
            {
                ["status"] = jobStatus,
                ["stopReason"] = stopReason,
                ["nextRunAt"] = nextRunAt?.ToString("O", CultureInfo.InvariantCulture),
                ["totalDeleted"] = job.TotalDeleted + deleted,
                ["totalSkipped"] = job.TotalSkipped + skipped,
                ["totalFailed"] = job.TotalFailed + failed,
                ["lastRunAt"] = finishedAt.ToString("O", CultureInfo.InvariantCulture),
            }, token);
        }, done);

        BulkDeleteRun? row = await data.Set<BulkDeleteRun>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, done);
        if (!updated.IsSuccess || row is null)
        {
            return RecordResult<BulkDeleteRunResultDto>.Fail(updated.Error ?? new RecordError(RecordErrorCode.NotFound, CrmMessages.BulkDeletes.NotFound));
        }

        if (error is not null && deleted + skipped + failed == 0)
        {
            return RecordResult<BulkDeleteRunResultDto>.Fail(error);
        }

        return RecordResult<BulkDeleteRunResultDto>.Ok(new BulkDeleteRunResultDto(ToDto(updated.Value!, me.MembershipId), ToDto(row)));
    }

    // Tek kaydı kendi işleminde siler. Kilit izleyiciyi temizler: önceki kaydın başarısız yazımı bu kaydın kaydedilmesine karışmaz.
    private async Task<(string Outcome, string? Reason)> DeleteOneAsync(
        TenantContext me, string entityKey, Guid recordId, ExecutionSource source, CancellationToken cancellationToken)
    {
        try
        {
            RecordResult<bool> result = await pipeline.RunAtomicAsync(async token =>
            {
                await locks.AcquireAsync(ItemLockName(me.TenantId), token);
                return await pipeline.DeleteAsync(new RecordRef(entityKey, recordId), null, token, source);
            }, cancellationToken);
            if (result.IsSuccess)
            {
                return (BulkDeleteOutcome.Deleted, null);
            }

            return result.Error!.Code switch
            {
                RecordErrorCode.PermissionDenied => (BulkDeleteOutcome.Skipped, BulkDeleteRules.Reasons.PermissionDenied),
                RecordErrorCode.NotFound => (BulkDeleteOutcome.Skipped, BulkDeleteRules.Reasons.NotFound),
                RecordErrorCode.Conflict => (BulkDeleteOutcome.Skipped,
                    result.Error.MessageKey == ServerMessages.Record.HasDependents.Key ? BulkDeleteRules.Reasons.HasDependents : BulkDeleteRules.Reasons.Conflict),
                _ => (BulkDeleteOutcome.Failed, BulkDeleteRules.Reasons.Error),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (BulkDeleteOutcome.Failed, BulkDeleteRules.Reasons.Error);
        }
    }

    private void AddItems(TenantContext me, Guid runId, List<(Guid Id, string Outcome, string? Reason)> items)
    {
        foreach ((Guid id, string outcome, string? reason) in items)
        {
            journal.Add(new BulkDeleteRunItem { RunId = runId, RecordId = id, Outcome = outcome, ReasonCode = reason });
        }
    }

    // Sonuç satırlarını ve sayaçları yazar, canlılık işaretini günceller; çalışma dışarıdan durdurulduysa true döner.
    private async Task<bool> FlushAsync(
        TenantContext me, Guid runId, List<(Guid Id, string Outcome, string? Reason)> items, int matched, int deleted, int skipped, int failed,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        RecordResult<bool> result = await pipeline.RunAtomicAsync(async token =>
        {
            await locks.AcquireAsync(ItemLockName(me.TenantId), token);
            AddItems(me, runId, items);
            await journal.SaveAsync(token);
            await data.Set<BulkDeleteRun>().Where(r => r.Id == runId).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.LastHeartbeatAt, now)
                .SetProperty(r => r.Matched, matched)
                .SetProperty(r => r.Deleted, deleted)
                .SetProperty(r => r.Skipped, skipped)
                .SetProperty(r => r.Failed, failed), token);
            return RecordResult<bool>.Ok(await IsStoppedAsync(runId, token));
        }, cancellationToken);
        return result.IsSuccess && result.Value;
    }

    private async Task<bool> IsStoppedAsync(Guid runId, CancellationToken token) =>
        await data.Set<BulkDeleteRun>().AsNoTracking().AnyAsync(r => r.Id == runId && r.Status != BulkDeleteRunStatus.Running, token);

    private async Task<RecordResult<RecordData>> UpdateJobAsync(Guid jobId, JsonObject values, CancellationToken token)
    {
        using IDisposable open = gate.Open(CrmModule.Permissions.BulkDeletesRun);
        return await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.BulkDelete, jobId, values), token);
    }

    // ---------------------------------------------------------------- Zamanlanmış çalıştırma (zamanlayıcı işi, ADR-0072)

    /// <summary>
    /// Zamanlanmış işin bir yuvasını SAHİBİN kimliğiyle çalıştırır (<c>IOwnerAuthorityScopes</c> taze sahip kapsamından çağrılır; kayıt boru hattı sahibin izin ve
    /// kapsamıyla işler, denetim kaydında "kim" sahiptir). Her çalışmada izin yeniden denetlenir: sahip çalıştırma iznini ya da türün silme iznini yitirdiyse
    /// hiçbir şey silinmez ve <see cref="BulkDeleteTickOutcome.Stopped"/> döner (işi durdurma ve e-posta zamanlayıcı tarafındadır).
    /// </summary>
    public async Task<BulkDeleteTickOutcome> RunScheduledAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return BulkDeleteTickOutcome.Skip;
        }

        BulkDeleteJob? row = await data.Set<BulkDeleteJob>().AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId, cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        if (row is not { Status: BulkDeleteJobStatus.Scheduled, NextRunAt: { } slot } || slot > now || row.OwnerUserId != me.UserId)
        {
            return BulkDeleteTickOutcome.Skip;
        }

        BulkDeletePlan? plan = BulkDeleteRules.PlanOf(row.EntityType, row.Criteria, row.AgeMonths);
        if (plan is null)
        {
            return BulkDeleteTickOutcome.Stopped(BulkDeleteRules.StopReasons.InvalidCriteria);
        }

        // Her çalışmada yeniden: sahibin çalıştırma izni ve türün silme izni.
        if (!await access.HasPermissionAsync(CrmModule.Permissions.BulkDeletesRun, cancellationToken) || !await CanDeleteAsync(plan.Type, cancellationToken))
        {
            return BulkDeleteTickOutcome.Stopped(BulkDeleteRules.StopReasons.PermissionLost);
        }

        RecordResult<RecordData> found = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.BulkDelete, jobId), cancellationToken);
        if (!found.IsSuccess)
        {
            return BulkDeleteTickOutcome.Skip;
        }

        BulkDeleteJobDto job = ToDto(found.Value!, me.MembershipId);
        BulkDeleteRun run = new()
        {
            JobId = jobId,
            Slot = slot,
            Status = BulkDeleteRunStatus.Running,
            StartedAt = now,
            LastHeartbeatAt = now,
            Mode = BulkDeleteRunMode.Job,
        };
        try
        {
            RecordResult<bool> claimed = await pipeline.RunAtomicAsync(token => ClaimAsync(me, found.Value!, run, token), cancellationToken);
            if (!claimed.IsSuccess)
            {
                return BulkDeleteTickOutcome.Skip;
            }
        }
        catch (DbUpdateException)
        {
            // Aynı yuva ya da ikinci Running başka bir yerde alınmış: bu tur atlanır.
            return BulkDeleteTickOutcome.Skip;
        }

        RecordResult<BulkDeleteRunResultDto> result = await ExecuteAsync(
            me, job, plan, run.Id, now, new RunOptions(ScheduledBatch(), ExecutionSource.BackgroundJob, slot), cancellationToken);
        if (!result.IsSuccess)
        {
            return BulkDeleteTickOutcome.Failure;
        }

        BulkDeleteRunDto done = result.Value!.Run;
        return new BulkDeleteTickOutcome(BulkDeleteTickKind.Ran, result.Value.Job.StopReason, done.Deleted, done.Skipped, done.Failed, done.Remaining);
    }

    // Zamanlayıcı tarafı (sistem kimliği): bayat çalışmaları kapatır; kapatılan işlerin kimliklerini döner.
    public async Task<IReadOnlyList<Guid>> ReapStaleRunsAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return [];
        }

        RecordResult<List<Guid>> result = await pipeline.RunAtomicAsync(async token =>
        {
            await locks.AcquireAsync(ClaimLockName(me.TenantId), token);
            return RecordResult<List<Guid>>.Ok(await ReapStaleAsync(token));
        }, cancellationToken);
        return result.IsSuccess ? result.Value! : [];
    }

    // Zamanlayıcı tarafı: sahip yetkisiyle çalışılamayan zamanlı işi durdurur (kararlı neden kodu; sonraki çalışma yok). Yalnızca hâlâ Scheduled ise.
    public async Task<bool> StopScheduledAsync(Guid jobId, string reason, CancellationToken cancellationToken)
    {
        RecordResult<bool> result = await pipeline.RunAtomicAsync(async token =>
        {
            RecordResult<RecordData> current = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.BulkDelete, jobId), token);
            if (!current.IsSuccess || Text(current.Value!, "status") != BulkDeleteJobStatus.Scheduled)
            {
                return RecordResult<bool>.Ok(false);
            }

            RecordResult<RecordData> updated = await UpdateJobAsync(jobId, new JsonObject
            {
                ["status"] = BulkDeleteJobStatus.Stopped,
                ["stopReason"] = reason,
                ["nextRunAt"] = null,
            }, token);
            return updated.IsSuccess ? RecordResult<bool>.Ok(true) : RecordResult<bool>.Fail(updated.Error!);
        }, cancellationToken);
        return result.IsSuccess && result.Value;
    }

    // ---------------------------------------------------------------- Durdurma ve silme

    // Durdurma ve geçmiş silme sahiplik istemez, bilinçlidir: işi görebilen herkes (run yalnız kendi işini, read hepsini görür) durdurabilir; kaçak bir işi yönetici de durdurabilsin.
    public async Task<RecordResult<BulkDeleteJobDto>> StopAsync(Guid id, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return RecordResult<BulkDeleteJobDto>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        RecordResult<RecordData> found = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.BulkDelete, id), cancellationToken);
        if (!found.IsSuccess)
        {
            return RecordResult<BulkDeleteJobDto>.Fail(found.Error!);
        }

        string status = Text(found.Value!, "status");
        if (status == BulkDeleteJobStatus.Running)
        {
            // Çalışan iş: çalışma satırı Stopped olur, çalıştıran taraf bir sonraki 50 kayıtta fark edip işi bitirir. Çalıştıran ölmüşse (bayat) iş hemen kapatılır.
            DateTimeOffset now = time.GetUtcNow();
            DateTimeOffset cutoff = now - StaleAfter;
            await data.Set<BulkDeleteRun>().Where(r => r.JobId == id && r.Status == BulkDeleteRunStatus.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, BulkDeleteRunStatus.Stopped).SetProperty(r => r.StopReason, BulkDeleteRules.StopReasons.User).SetProperty(r => r.FinishedAt, now), cancellationToken);
            bool stale = !await data.Set<BulkDeleteRun>().AsNoTracking().AnyAsync(r => r.JobId == id && r.LastHeartbeatAt >= cutoff, cancellationToken);
            if (!stale)
            {
                return RecordResult<BulkDeleteJobDto>.Ok(ToDto(found.Value!, me.MembershipId));
            }
        }
        else if (status is not (BulkDeleteJobStatus.Draft or BulkDeleteJobStatus.Scheduled))
        {
            return RecordResult<BulkDeleteJobDto>.Fail(RecordErrorCode.Conflict, CrmMessages.BulkDeletes.NotStoppable);
        }

        RecordResult<RecordData> stopped = await UpdateJobAsync(id, new JsonObject
        {
            ["status"] = BulkDeleteJobStatus.Stopped,
            ["stopReason"] = BulkDeleteRules.StopReasons.User,
            ["nextRunAt"] = null,
        }, cancellationToken);
        return stopped.IsSuccess ? RecordResult<BulkDeleteJobDto>.Ok(ToDto(stopped.Value!, me.MembershipId)) : RecordResult<BulkDeleteJobDto>.Fail(stopped.Error!);
    }

    public async Task<RecordResult<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> found = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.BulkDelete, id), cancellationToken);
        if (!found.IsSuccess)
        {
            return RecordResult<bool>.Fail(found.Error!);
        }

        if (Text(found.Value!, "status") == BulkDeleteJobStatus.Running)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.Conflict, CrmMessages.BulkDeletes.RunningCannotDelete);
        }

        // Yalnızca iş geçmişi silinir (çalışmalar ve sonuç satırları yabancı anahtar zinciriyle gider); silinen kayıtlara dokunulmaz.
        using IDisposable open = gate.Open(CrmModule.Permissions.BulkDeletesRun);
        return await pipeline.DeleteAsync(new RecordRef(CrmModule.Entities.BulkDelete, id), null, cancellationToken);
    }

    // ---------------------------------------------------------------- Sayım ve seçim

    // Zamanlı çalışmada bir turda silinecek en çok kayıt: işin üst sınırı (MaxPerRun); yapılandırma <c>Jobs:crm.bulk-delete:BatchSize</c> daha da kısabilir.
    private int ScheduledBatch() => Math.Clamp(configuration.GetValue("Jobs:crm.bulk-delete:BatchSize", BulkDeleteLimits.MaxPerRun), 1, BulkDeleteLimits.MaxPerRun);

    private int SyncLimit() => Math.Clamp(configuration.GetValue("Crm:BulkDelete:SyncLimit", DefaultSyncLimit), 1, BulkDeleteLimits.MaxPerRun);

    private async Task<bool> CanDeleteAsync(BulkDeleteType type, CancellationToken token) =>
        await access.HasPermissionAsync(type.DeletePermission, token);

    private async Task<DateTimeOffset?> ThresholdAsync(BulkDeletePlan plan, CancellationToken token) =>
        plan.AgeMonths is { } months ? BulkDeleteRules.AgeThreshold(await clock.GetAsync(token), months) : null;

    // Silinebilir kayıt sayısı: çağıranın okuma kapsamıyla, dönüştürülmüş müşteri adayları dışarıda.
    private async Task<RecordResult<int>> CountAsync(BulkDeletePlan plan, DateTimeOffset? threshold, CancellationToken token)
    {
        int total = 0;
        foreach (Dictionary<string, string> filters in BulkDeleteRules.DeletableFilterSets(plan, threshold))
        {
            RecordResult<RecordPage> page = await pipeline.QueryAsync(new RecordQuery(plan.Type.EntityKey, 1, 1, null, filters) { Bulk = true }, token);
            if (!page.IsSuccess)
            {
                return RecordResult<int>.Fail(page.Error!);
            }

            total += page.Value!.TotalCount;
        }

        return RecordResult<int>.Ok(total);
    }

    // Bu çalışmada silinecek kimlikler (silmeye başlamadan önce okunur, sayfalama silmeden etkilenmesin).
    private async Task<RecordResult<List<Guid>>> CollectAsync(BulkDeletePlan plan, DateTimeOffset? threshold, int take, CancellationToken token)
    {
        List<Guid> ids = [];
        foreach (Dictionary<string, string> filters in BulkDeleteRules.DeletableFilterSets(plan, threshold))
        {
            for (int pageNumber = 1; ids.Count < take; pageNumber++)
            {
                int size = Math.Min(take - ids.Count, RecordQuery.MaxBulkPageSize);
                RecordResult<RecordPage> page = await pipeline.QueryAsync(
                    new RecordQuery(plan.Type.EntityKey, pageNumber, RecordQuery.MaxBulkPageSize, null, filters) { Bulk = true }, token);
                if (!page.IsSuccess)
                {
                    return RecordResult<List<Guid>>.Fail(page.Error!);
                }

                ids.AddRange(page.Value!.Items.Take(size).Select(r => r.Id));
                if (page.Value.Items.Count < RecordQuery.MaxBulkPageSize || pageNumber * RecordQuery.MaxBulkPageSize >= page.Value.TotalCount)
                {
                    break;
                }
            }

            if (ids.Count >= take)
            {
                break;
            }
        }

        return RecordResult<List<Guid>>.Ok(ids);
    }

    // ---------------------------------------------------------------- Dönüşüm

    private static string SampleName(BulkDeleteType type, RecordData record)
    {
        if (type.EntityType == BulkDeleteEntityTypes.Activity)
        {
            return Text(record, "subject");
        }

        string person = $"{Text(record, "firstName")} {Text(record, "lastName")}".Trim();
        return person.Length > 0 ? person : Text(record, "companyName");
    }

    private static string Text(RecordData record, string field) =>
        record.Values[field] is JsonValue node && node.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;

    private static int Count(RecordData record, string field) =>
        record.Values[field] is JsonValue node && node.TryGetValue(out int number) ? number : 0;

    private static DateTimeOffset? Time(RecordData record, string field) =>
        DateTimeOffset.TryParse(Text(record, field), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset time) ? time : null;

    private static Guid IdOf(RecordData record, string field) => Guid.TryParse(Text(record, field), out Guid id) ? id : Guid.Empty;

    private static BulkDeleteJobDto ToDto(RecordData job, Guid membershipId) => new(
        job.Id, Text(job, "name"), Text(job, "entityType"), Text(job, "criteria"),
        job.Values["ageMonths"] is JsonValue age && age.TryGetValue(out int months) ? months : null,
        Text(job, "mode"), Text(job, "recurrence"), Time(job, "nextRunAt"), Text(job, "status"),
        Text(job, "stopReason") is { Length: > 0 } reason ? reason : null, IdOf(job, "ownerUserId"), Count(job, "maxPerRun"), Count(job, "confirmedCount"),
        job.Values["notifyOwner"] is JsonValue notify && notify.TryGetValue(out bool flag) && flag, Count(job, "totalDeleted"), Count(job, "totalSkipped"),
        Count(job, "totalFailed"), Time(job, "lastRunAt"), Time(job, "createdAt") ?? default, IdOf(job, "ownerMembershipId") == membershipId);

    private static BulkDeleteRunDto ToDto(BulkDeleteRun run) => new(
        run.Id, run.JobId, run.Status, run.StartedAt, run.FinishedAt, run.Matched, run.Deleted, run.Skipped, run.Failed, run.Remaining, run.StopReason, run.Mode);
}

/// <summary>Zamanlanmış bir yuvanın sonucu türü.</summary>
internal enum BulkDeleteTickKind
{
    /// <summary>Yapılacak bir şey yok ya da başka biri aldı (iş olduğu gibi kalır).</summary>
    Skipped = 0,

    /// <summary>Sahip yetkisi yetmedi; hiçbir şey silinmedi, iş durdurulmalı.</summary>
    Stopped = 1,

    /// <summary>Silme döngüsü çalıştı (sonuç iş kaydındadır).</summary>
    Ran = 2,

    /// <summary>Döngü hata ile bitti.</summary>
    Failed = 3,
}

/// <summary>Zamanlanmış yuva sonucu: yalnızca sayılar ve kararlı neden kodu (kayıt verisi yok).</summary>
internal sealed record BulkDeleteTickOutcome(BulkDeleteTickKind Kind, string? StopReason, int Deleted, int Skipped, int Failed, int Remaining)
{
    public static BulkDeleteTickOutcome Skip { get; } = new(BulkDeleteTickKind.Skipped, null, 0, 0, 0, 0);

    public static BulkDeleteTickOutcome Failure { get; } = new(BulkDeleteTickKind.Failed, BulkDeleteRules.StopReasons.Error, 0, 0, 0, 0);

    public static BulkDeleteTickOutcome Stopped(string reason) => new(BulkDeleteTickKind.Stopped, reason, 0, 0, 0, 0);
}
