using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Leads;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Toplu mükerrer taraması sonuçlarının süre temizliği (<see cref="DuplicateScanCleanupJob"/>): <see cref="DuplicateScanLimits.RetentionDays"/> günden
/// eski taramalar tek sorguyla silinir, grupları yabancı anahtar zinciri (cascade) götürür. Salt sistem tablosudur; kayıt boru hattına girmez.
/// </summary>
internal sealed class DuplicateScanCleaner(IModuleData data, TimeProvider time)
{
    public Task<int> DeleteExpiredAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset limit = time.GetUtcNow().AddDays(-DuplicateScanLimits.RetentionDays);
        return data.Set<DuplicateScan>().Where(s => s.StartedAt < limit).ExecuteDeleteAsync(cancellationToken);
    }
}
