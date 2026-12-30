using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Warehouse.Dashboard;
using Modulix.Modules.Warehouse.Domain;
using static Modulix.Modules.Warehouse.WarehouseModule;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>
/// Panonun gümrük bölümleri. Depo panosu gümrük tablolarına yalnızca bu arayüzden erişir; bölümün okuma iznini çağıran denetler.
/// </summary>
internal interface ICustomsDashboardSource
{
    /// <summary>Beyannamelerin duruma göre sayısı ve bekleyen taslaklar (sorumlu kapsamıyla, ADR-0083).</summary>
    Task<DeclarationView> DeclarationsAsync(DateTimeOffset now, CancellationToken ct);

    /// <summary>Süresi yaklaşan vekâletler.</summary>
    Task<AttorneyAlert> AttorneysAsync(DateOnly today, CancellationToken ct);
}

internal sealed class CustomsDashboardSource(IModuleData data, IRecordAccess recordAccess, IChoiceLists choiceLists) : ICustomsDashboardSource
{
    private const int StaleDraftDays = WarehouseDashboardRules.StaleDraftDays;
    private const int ExpiryWindowDays = WarehouseDashboardRules.ExpiryWindowDays;
    private const int StaleSampleLimit = WarehouseDashboardRules.StaleSampleLimit;

    public async Task<DeclarationView> DeclarationsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var list = await choiceLists.GetAsync(Lists.DeclarationStatus, ct);
        var declarations = data.Set<CustomsDeclaration>().AsNoTracking();
        if (await WarehouseOwnerScope.OwnersAsync(recordAccess, RecordScopeOperation.Read, ct) is { } owners)
        {
            declarations = WarehouseOwnerScope.Restrict(declarations, owners);
        }

        var counts = await declarations.GroupBy(d => d.StatusKey).Select(g => new { Key = g.Key, Count = g.Count() }).ToListAsync(ct);

        // Listedeki sırayla; listede olmayan (silinmiş) değerler sonda, anahtarıyla gösterilir.
        var byStatus = new List<DeclarationStatusCount>();
        foreach (var value in list.Values)
        {
            var count = counts.Where(c => string.Equals(c.Key, value.Key, StringComparison.OrdinalIgnoreCase)).Sum(c => c.Count);
            if (count > 0 || value.Active)
            {
                byStatus.Add(new DeclarationStatusCount(value.Key, value.Label, value.Category, count));
            }
        }

        foreach (var orphan in counts.Where(c => list.Find(c.Key) is null))
        {
            byStatus.Add(new DeclarationStatusCount(orphan.Key, orphan.Key, null, orphan.Count));
        }

        var draftKeys = list.KeysIn(DeclarationStatusCategories.Draft).ToList();
        var staleBefore = now.AddDays(-StaleDraftDays);
        var stale = declarations.Where(d => draftKeys.Contains(d.StatusKey) && d.CreatedAt < staleBefore);
        var staleCount = await stale.CountAsync(ct);
        var sample = await stale.OrderBy(d => d.CreatedAt).Take(StaleSampleLimit)
            .Select(d => new StaleDeclaration(d.Id, d.RegistrationNo, d.CreatedAt)).ToListAsync(ct);

        return new DeclarationView(byStatus, staleCount, sample);
    }

    public async Task<AttorneyAlert> AttorneysAsync(DateOnly today, CancellationToken ct)
    {
        var until = today.AddDays(ExpiryWindowDays);
        var expiring = data.Set<PowerOfAttorney>().AsNoTracking()
            .Where(p => p.IsActive && p.ValidTo != null && p.ValidTo >= today && p.ValidTo <= until);
        return new AttorneyAlert(await expiring.CountAsync(ct), await expiring.MinAsync(p => p.ValidTo, ct));
    }
}
