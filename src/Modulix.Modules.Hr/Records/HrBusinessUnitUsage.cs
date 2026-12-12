using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Hr.Domain;

namespace Modulix.Modules.Hr.Records;

/// <summary>
/// İK'nın departman kullanımı: çalışan, pozisyon ataması, duyuru/anket hedef kitlesi (tek departman kolonu ve hedef satırları) departmana
/// başvuruyorsa departman silinemez (<see cref="IBusinessUnitUsage"/>).
/// </summary>
internal sealed class HrBusinessUnitUsage(IModuleData data) : IBusinessUnitUsage
{
    public async Task<bool> IsInUseAsync(Guid businessUnitId, CancellationToken cancellationToken) =>
        await data.Set<Employee>().AnyAsync(e => e.BusinessUnitId == businessUnitId, cancellationToken)
        || await data.Set<EmployeePosition>().AnyAsync(p => p.BusinessUnitId == businessUnitId, cancellationToken)
        || await data.Set<Announcement>().AnyAsync(a => a.AudienceBusinessUnitId == businessUnitId, cancellationToken)
        || await data.Set<Survey>().AnyAsync(s => s.AudienceBusinessUnitId == businessUnitId, cancellationToken)
        || await data.Set<AudienceTarget>().AnyAsync(t => t.BusinessUnitId == businessUnitId, cancellationToken);
}
