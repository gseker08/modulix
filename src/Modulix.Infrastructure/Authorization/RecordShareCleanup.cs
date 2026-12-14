using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Authorization;

/// <summary>
/// Kayıt silinince paylaşım satırlarını siler (ADR-0069). Satırlar bağlamda silinmiş işaretlenir; kaydı yazan çağıran
/// <c>SaveChanges</c> ile aynı transaction'da kalıcılaştırır.
/// </summary>
internal sealed class RecordShareCleanup(ModulixDbContext db) : IRecordShareCleanup
{
    public async Task RemoveForRecordAsync(TenantContext tenant, string entityKey, Guid recordId, CancellationToken cancellationToken)
    {
        var rows = await db.RecordShares
            .Where(s => s.TenantId == tenant.TenantId && s.EntityKey == entityKey && s.RecordId == recordId)
            .ToListAsync(cancellationToken);
        db.RecordShares.RemoveRange(rows);
    }
}
