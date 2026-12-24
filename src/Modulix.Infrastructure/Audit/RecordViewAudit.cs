using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Platform;

namespace Modulix.Infrastructure.Audit;

/// <summary>
/// <see cref="IRecordViewAudit"/> uygulaması (ADR-0075). Satır ayrı kapsamda yazılır (<see cref="AccountAudit"/> kalıbı): isteğin
/// izlediği değişiklikler kaydedilmez ve yazma hatası okumayı bozmaz.
/// </summary>
internal sealed class RecordViewAudit(
    ITenantContextAccessor tenantAccessor,
    ModuleCatalog catalog,
    IRecordStoreRegistry stores,
    ITenantSettingReader settings,
    ITenantScopeFactory tenantScopes,
    TimeProvider time,
    ILogger<RecordViewAudit> logger) : IRecordViewAudit
{
    /// <summary>Aynı üye, kayıt ve kaynağın yeniden okunması bu süre içinde yeni satır yazmaz.</summary>
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public async Task RecordAsync(string entityKey, Guid recordId, ExecutionSource source, CancellationToken cancellationToken = default)
    {
        // Genel uç anahtarı harf büyüklüğüne bakmadan çözer; ayar, tekilleştirme ve satır kayıtlı (kanonik) anahtarla yürür.
        entityKey = stores.Find(entityKey)?.EntityKey ?? entityKey;

        // Okuma denetimine girmeyen türler (ör. çekirdeğin yönetim kayıtları) için veritabanına gidilmez.
        string moduleKey = AccessKeys.ModuleOf(entityKey);
        string settingKey = ReadAuditRules.SettingKey(moduleKey);
        if (tenantAccessor.Current is not { } tenant
            || catalog.Find(moduleKey) is not { } module
            || ReadAuditRules.AuditableTypes(module).All(e => e.EntityKey != entityKey))
        {
            return;
        }

        try
        {
            if (!ReadAuditRules.Parse(await settings.GetValueAsync(settingKey, cancellationToken)).Contains(entityKey))
            {
                return;
            }

            await using AsyncServiceScope scope = tenantScopes.Create(tenant);
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            DateTimeOffset since = time.GetUtcNow() - Window;

            // Eşzamanlı iki okuma iki satır yazabilir (kabul edilen sınırlama).
            bool recorded = await db.AuditLog.AsNoTracking().AnyAsync(
                a => a.EntityKey == entityKey && a.RecordId == recordId && a.OccurredAt >= since
                    && a.UserId == tenant.UserId && a.Action == AuditAction.Viewed && a.Source == source,
                cancellationToken);
            if (recorded)
            {
                return;
            }

            scope.ServiceProvider.GetRequiredService<IAuditWriter>().Add(new AuditEntry(
                tenant.TenantId,
                tenant.UserId,
                entityKey,
                recordId,
                AuditAction.Viewed,
                new JsonObject(),
                source,
                Activity.Current?.TraceId.ToString()));
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Okuma denetimi kaydı yazılamadı ({EntityKey}).", entityKey);
        }
    }
}
