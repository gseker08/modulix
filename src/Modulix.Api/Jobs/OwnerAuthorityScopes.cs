using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Events;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Platform;

namespace Modulix.Api.Jobs;

/// <summary>
/// Çalışan zamanlanmış işin işareti (kapsam başına). Yalnızca <see cref="ModuleJobRunner"/> doldurur; <see cref="OwnerAuthorityScopes"/>
/// sahip yetkisine izni buradan okur (ADR-0072). Olay abonelikleri ve uç noktalar bunu dolduramaz.
/// </summary>
public sealed class ActiveModuleJob
{
    public string? ModuleKey { get; private set; }

    public bool AllowsOwnerAuthority { get; private set; }

    public void Begin(string moduleKey, ModuleJobDefinition job)
    {
        ModuleKey = moduleKey;
        AllowsOwnerAuthority = job.AllowsOwnerAuthority;
    }
}

/// <summary>
/// Sahip yetkisiyle çalıştırma (ADR-0072). Tenant yalnızca çalışan işin ortam bağlamından gelir. Her çağrıda: işin bayrağı ve modülü,
/// tenant erişimi (<see cref="TenantStatusRules.Operational"/>), modül lisansı (yazılabilir) ve sahibin etkin (<see cref="MembershipStatus.Active"/>;
/// destek üyeliği değil) üyeliği yeniden denetlenir; sonra sahibin bağlamıyla taze bir kapsam açılır.
/// </summary>
public sealed class OwnerAuthorityScopes(
    ITenantContextAccessor tenantAccessor,
    EventHandlingScope handling,
    ActiveModuleJob activeJob,
    ITenantScopeFactory tenantScopes,
    IModuleLicense license,
    ModulixDbContext db) : IOwnerAuthorityScopes
{
    public async Task<OwnerRunResult<T>> RunAsAsync<T>(
        string moduleKey, Guid ownerUserId, Func<IServiceProvider, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleKey);
        ArgumentNullException.ThrowIfNull(work);
        if (activeJob is not { AllowsOwnerAuthority: true } || handling.Event is null || activeJob.ModuleKey != moduleKey)
        {
            throw new InvalidOperationException("Sahip yetkisi yalnızca buna izinli bir zamanlanmış işin içinden ve işin kendi modülü için kullanılabilir.");
        }

        var context = tenantAccessor.Current ?? throw new InvalidOperationException("Sahip yetkisi için tenant bağlamı yok.");
        Guid tenantId = context.TenantId;
        if (ownerUserId == Guid.Empty)
        {
            return OwnerRunResult<T>.Stop(OwnerRunStopReason.OwnerNotActiveMember);
        }

        var status = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => (TenantStatus?)t.Status).SingleOrDefaultAsync(cancellationToken);
        if (status is not { } current || !TenantStatusRules.Operational.Contains(current))
        {
            return OwnerRunResult<T>.Stop(OwnerRunStopReason.TenantNotOperational);
        }

        if (!await license.AllowsAsync(tenantId, moduleKey, write: true, cancellationToken))
        {
            return OwnerRunResult<T>.Stop(OwnerRunStopReason.ModuleNotWritable);
        }

        var membership = await db.Memberships.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.UserId == ownerUserId)
            .Select(m => new { m.Id, m.Status }).SingleOrDefaultAsync(cancellationToken);
        if (membership is not { Status: MembershipStatus.Active })
        {
            return OwnerRunResult<T>.Stop(OwnerRunStopReason.OwnerNotActiveMember);
        }

        await using var owner = tenantScopes.Create(new TenantContext(tenantId, ownerUserId, membership.Id));
        return OwnerRunResult<T>.Completed(await work(owner.ServiceProvider, cancellationToken));
    }
}
