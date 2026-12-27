using Microsoft.EntityFrameworkCore;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Birleştirmede ortak kayda başvuruların taşınması (ADR-0013): satırları yükler, başvuruyu değiştirir ve sürümü artırır; kaydetmez
/// (birleştirmenin tek işleminde yazılır). Çağıran sorguyu doğrudan veri erişiminden kurar: kapsam ve şirket süzgeci uygulanmaz.
/// </summary>
internal static class ReferenceMove
{
    public static async Task<int> ApplyAsync<T>(IQueryable<T> rows, Action<T> change, CancellationToken cancellationToken)
        where T : LogisticsEntityBase
    {
        var items = await rows.ToListAsync(cancellationToken);
        foreach (var item in items)
        {
            change(item);
            item.Touch();
        }

        return items.Count;
    }
}
