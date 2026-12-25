using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Modulix.Core.Ai;
using Modulix.Core.Contracts.Ai;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Records;

namespace Modulix.Infrastructure.Ai;

/// <summary>
/// Yapay zekâ kullanım defteri (ADR-0047 dilim 1). Kota, tenant başına işlem kapsamlı kilit (<c>sp_getapplock</c>) altında sayılıp bekleyen
/// satırla ayrılır; model çağrısı bu işlemin dışındadır. Sonuç ve denetim kaydı tek <c>SaveChanges</c> ile yazılır.
/// </summary>
internal sealed class AiUsageLedger(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    IAuditWriter audit,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<AiUsageLedger> logger) : IAiUsageLedger
{
    private const string Tool = "model.complete";

    // Kilit alınamadığında aşağıdaki SQL'in fırlattığı hata numarası.
    private const int LockNotAcquired = 51000;

    public async Task<Guid?> TryReserveAsync(AiUsageReservation reservation, CancellationToken cancellationToken)
    {
        TenantContext tenant = Tenant();

        // Defter kendi SaveChanges'ini yapar; çağıranın yarım işini birlikte yazmamalı.
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException("Yapay zekâ çağrısı bekleyen değişiklik ya da açık işlem varken yapılamaz.");
        }

        AiQuotaLimits limits = Limits();
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    "DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource = {0}, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 15000; IF @r < 0 THROW 51000, 'Kaynak kilidi alinamadi.', 1;",
                    [$"ai-quota:{tenant.TenantId:N}"], cancellationToken);
            }
            catch (SqlException ex) when (ex.Number == LockNotAcquired)
            {
                throw new AiUsageBusyException(ex);
            }

            DateTimeOffset now = time.GetUtcNow();
            if (!AiQuotaRules.Allows(limits, await TotalsAsync(now, cancellationToken), reservation.ReservedTokens))
            {
                return (Guid?)null;
            }

            AiUsage usage = AiUsage.Reserve(tenant.MembershipId, reservation, now);
            db.AiUsages.Add(usage);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                // Yeniden deneme ya da çağıranın sonraki kaydı bu satırı bir daha yazmasın.
                db.Entry(usage).State = EntityState.Detached;
                throw;
            }

            return usage.Id;
        });
    }

    public async Task CompleteAsync(Guid usageId, AiUsageResult result, CancellationToken cancellationToken)
    {
        TenantContext tenant = Tenant();
        AiUsage usage = await db.AiUsages.SingleAsync(u => u.Id == usageId && u.MembershipId == tenant.MembershipId, cancellationToken);
        if (usage.Status != AiCallStatus.Pending)
        {
            // Yazılmış sonuç ve ayrılan kota sonradan değiştirilemez.
            throw new InvalidOperationException("Yapay zekâ kullanım satırının sonucu zaten yazılmış.");
        }

        usage.Complete(result, time.GetUtcNow());

        // İstem, yanıt ve sağlayıcı hata metni yazılmaz.
        Audit(tenant, new JsonObject
        {
            ["tool"] = Tool,
            ["usageId"] = usage.Id.ToString(),
            ["purpose"] = usage.Purpose,
            ["model"] = usage.Model,
            ["inputTokens"] = usage.InputTokens,
            ["outputTokens"] = usage.OutputTokens,
            ["result"] = usage.Status.ToString(),
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task AuditRefusedAsync(string purpose, string model, AiResultCode code, CancellationToken cancellationToken)
    {
        if (tenantAccessor.Current is not { } tenant)
        {
            return;
        }

        try
        {
            // Çağıranın yarım işi denetimle birlikte yazılmamalı; açık işlemi geri alınırsa satır da gider.
            if (db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            {
                logger.LogWarning("Yapay zekâ reddi ({Code}) denetime yazılamadı: bekleyen değişiklik ya da açık işlem var.", code);
                return;
            }

            Audit(tenant, new JsonObject
            {
                ["tool"] = Tool,
                ["purpose"] = purpose,
                ["model"] = model,
                ["result"] = code.ToString(),
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // Yazılamayan satır çağıranın sonraki kaydına karışmasın.
            foreach (EntityEntry<AuditLogEntry> entry in db.ChangeTracker.Entries<AuditLogEntry>().Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }

            logger.LogError(ex, "Yapay zekâ reddi ({Code}) denetime yazılamadı.", code);
        }
    }

    private void Audit(TenantContext tenant, JsonObject details) =>
        audit.Add(new AuditEntry(
            tenant.TenantId,
            tenant.UserId,
            CoreModule.AuditedEntityKeys.Account,
            tenant.UserId,
            AuditAction.AiToolCalled,
            RecordDiff.Compute(null, details),
            ExecutionSource.AiTool,
            System.Diagnostics.Activity.Current?.TraceId.ToString()));

    private async Task<AiUsageTotals> TotalsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset dayStart = AiQuotaRules.DayStart(now);
        DateTimeOffset monthStart = AiQuotaRules.MonthStart(now);
        IReadOnlyList<AiCallStatus> reserved = AiQuotaRules.ReservedStatuses;
        var rows = await db.AiUsages.AsNoTracking()
            .Where(u => u.CreatedAt >= monthStart)
            .Select(u => new
            {
                Today = u.CreatedAt >= dayStart,
                Tokens = (long)(reserved.Contains(u.Status) ? u.ReservedTokens : u.InputTokens + u.OutputTokens),
            })
            .GroupBy(u => u.Today)
            .Select(g => new { Today = g.Key, Calls = g.LongCount(), Tokens = g.Sum(u => u.Tokens) })
            .ToListAsync(cancellationToken);
        return new AiUsageTotals(
            rows.Where(r => r.Today).Sum(r => r.Calls),
            rows.Where(r => r.Today).Sum(r => r.Tokens),
            rows.Sum(r => r.Calls),
            rows.Sum(r => r.Tokens));
    }

    private AiQuotaLimits Limits()
    {
        var defaults = new AiQuotaLimits();
        return new AiQuotaLimits(
            Read(nameof(AiQuotaLimits.DailyCalls), defaults.DailyCalls),
            Read(nameof(AiQuotaLimits.MonthlyCalls), defaults.MonthlyCalls),
            Read(nameof(AiQuotaLimits.DailyTokens), defaults.DailyTokens),
            Read(nameof(AiQuotaLimits.MonthlyTokens), defaults.MonthlyTokens));

        long Read(string name, long fallback) =>
            long.TryParse(configuration[$"Ai:Quota:{name}"], System.Globalization.CultureInfo.InvariantCulture, out long value) && value >= 0
                ? value
                : fallback;
    }

    private TenantContext Tenant() => tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant olmadan kullanım defteri yazılamaz.");
}
