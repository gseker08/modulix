using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Jobs;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Jobs;

/// <summary>
/// İş çalışma geçmişi deposu (core.JobRuns, core.JobStates). Tenant bağlamında çalışır (query filter + RLS); TenantId kaydederken atanır.
/// Yazım kendi <c>SaveChanges</c>'iyle ayrı işlemdir. Durum satırında (TenantId, JobKey) tekilliği çakışırsa (iki tur aynı anda ilk satırı açarsa)
/// değişiklikler atılıp karar yeniden verilir.
/// </summary>
internal sealed class JobHistoryStore(ModulixDbContext db) : IJobHistoryStore
{
    private const int MaxAttempts = 3;
    private const int DuplicateKeyIndex = 2601;
    private const int DuplicateKeyConstraint = 2627;

    public async Task RecordAsync(JobRunReport report, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            JobState? state = await db.JobStates.FirstOrDefaultAsync(s => s.JobKey == report.JobKey, cancellationToken);
            DateTimeOffset? lastFailureRowAt = null;
            if (report.Status == JobRunStatus.Failed && state?.LastStatus == JobRunStatus.Failed)
            {
                lastFailureRowAt = await db.JobRuns.AsNoTracking()
                    .Where(r => r.JobKey == report.JobKey && r.Status == JobRunStatus.Failed)
                    .OrderByDescending(r => r.StartedAt)
                    .Select(r => (DateTimeOffset?)r.StartedAt)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            JobStateSnapshot? previous = state is null ? null : new JobStateSnapshot(state.LastStatus, state.LastErrorCode, state.LastRunAt);
            JobHistoryDecision decision = JobHistoryRules.Decide(report, previous, lastFailureRowAt);
            if (decision is { WriteRun: false, UpdateState: false })
            {
                return;
            }

            if (decision.WriteRun)
            {
                db.JobRuns.Add(new JobRun
                {
                    Id = Guid.NewGuid(),
                    JobKey = report.JobKey,
                    StartedAt = report.StartedAt,
                    DurationMs = report.DurationMs,
                    Status = report.Status,
                    Trigger = report.Trigger,
                    ProcessedCount = report.ProcessedCount,
                    ErrorCode = report.ErrorCode,
                    Message = JobHistoryRules.Limit(report.Message),
                });
            }

            if (decision.UpdateState)
            {
                if (state is null)
                {
                    state = new JobState { Id = Guid.NewGuid(), JobKey = report.JobKey };
                    db.JobStates.Add(state);
                }

                state.LastRunAt = report.StartedAt;
                state.LastStatus = report.Status;
                state.LastProcessedCount = report.ProcessedCount;
                state.LastErrorCode = report.ErrorCode;
                state.LastMessage = JobHistoryRules.Limit(report.Message);
                state.LastDurationMs = report.DurationMs;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException exception) when (attempt < MaxAttempts && IsDuplicateKey(exception))
            {
                // Başka bir tur durum satırını aynı anda açtı: bekleyen değişiklikleri at, güncel satırı okuyup yeniden karar ver.
                db.ChangeTracker.Clear();
            }
        }
    }

    public Task<bool> IsPausedAsync(string jobKey, CancellationToken cancellationToken) =>
        db.JobStates.AsNoTracking().Where(s => s.JobKey == jobKey && s.IsPaused).AnyAsync(cancellationToken);

    public async Task<int> CleanupAsync(DateTimeOffset olderThan, int batchSize, CancellationToken cancellationToken)
    {
        int total = 0;
        while (true)
        {
            // Toplu silme gerekçesi: bakım işi on binlerce eski satırı kayıt boru hattı ve izleme olmadan parti parti siler; satırlar
            // tenant verisidir (query filter + RLS bu tenant'la sınırlar), kayıt/denetim/outbox gerektirmez ve yetki önbelleği tablosu değildir.
            IQueryable<Guid> batch = db.JobRuns.Where(r => r.StartedAt < olderThan).OrderBy(r => r.StartedAt).Select(r => r.Id).Take(batchSize);
            int deleted = await db.JobRuns.Where(r => batch.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);
            total += deleted;
            if (deleted < batchSize)
            {
                return total;
            }
        }
    }

    private static bool IsDuplicateKey(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: DuplicateKeyIndex or DuplicateKeyConstraint };
}
