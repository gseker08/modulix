using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Fleet.Contracts;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// <see cref="IVehicleDriverAccess"/> uygulaması (ADR-0080 D4). Sürülen araç: bağlı sürücü kartının varsayılan aracı ile sürücü ya da yardımcı
/// sürücü olduğu açık (tamamlanmamış, iptal edilmemiş) seferlerin çekicisi ve dorsesi. Sefer okumaları isteği yapanın erişebildiği
/// şirketlerle sınırlıdır; tenant filtresi ve RLS <see cref="IModuleData"/> üzerinden uygulanır. Lojistik kapalıysa boş döner.
/// </summary>
internal sealed class VehicleDriverAccess(IModuleData data, ICurrentAccess access, ICompanyContextAccessor companies) : IVehicleDriverAccess
{
    public async Task<IReadOnlyCollection<Guid>> VehicleIdsDrivenByAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        if (userIds.Count == 0 || !await access.IsModuleEnabledAsync(LogisticsModule.ModuleKey, cancellationToken))
        {
            return [];
        }

        List<Guid?> users = [.. userIds.Select(id => (Guid?)id)];
        IQueryable<Driver> drivers = data.Set<Driver>().AsNoTracking().Where(d => users.Contains(d.UserId));
        var defaults = await drivers.Where(d => d.DefaultVehicleId != null).Select(d => d.DefaultVehicleId!.Value).ToListAsync(cancellationToken);

        IQueryable<Guid?> driverIds = drivers.Select(d => (Guid?)d.Id);
        // Depo bağlamı araç dizinine bağlı olduğundan (döngü) burada ortak şirket süzgeci doğrudan kullanılır.
        var trips = await LogisticsCompanyScope.ScopedSet<Trip>(data, companies.Current)
            .Where(t => t.Status != Trip.Statuses.Completed && t.Status != Trip.Statuses.Cancelled)
            .Where(t => driverIds.Contains(t.DriverId) || driverIds.Contains(t.CoDriverId))
            .Select(t => new { t.VehicleId, t.TrailerId })
            .ToListAsync(cancellationToken);

        var vehicles = new HashSet<Guid>(defaults);
        foreach (var trip in trips)
        {
            if (trip.VehicleId is { } vehicle)
            {
                vehicles.Add(vehicle);
            }

            if (trip.TrailerId is { } trailer)
            {
                vehicles.Add(trailer);
            }
        }

        return vehicles;
    }
}
