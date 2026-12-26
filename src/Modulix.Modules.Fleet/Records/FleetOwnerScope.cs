using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Fleet.Domain;

namespace Modulix.Modules.Fleet.Records;

/// <summary>
/// Filo kayıt kapsamı soruları tek yerde sorulur (ADR-0080); modülde sahip kümesini yalnız bu dosya ister. Kapsam aracın sorumlusudur; bakım kaydı
/// ve araç belgesi aracı izler. Sorumlusuz araç yalnız "Tümü" kapsamında görünür. Bütünlük okumaları (araç dizini, plaka/şasi tekilliği,
/// bakımdan araca türetme, otomasyon taraması) kapsamsızdır.
/// </summary>
internal static class FleetOwnerScope
{
    /// <summary>Sahip kümesi; <c>null</c> süzgeç yok demektir.</summary>
    public static Task<IReadOnlySet<Guid>?> OwnersAsync(IRecordAccess access, RecordScopeOperation operation, CancellationToken cancellationToken) =>
        access.GetOwnersAsync(FleetModule.Entities.Vehicle, operation, cancellationToken);

    public static IQueryable<Vehicle> Restrict(IQueryable<Vehicle> source, IReadOnlySet<Guid> owners)
    {
        List<Guid?> ids = [.. owners.Select(id => (Guid?)id)];
        return source.Where(v => ids.Contains(v.OwnerId));
    }

    /// <summary>Araç okuma kapsamında mı?</summary>
    public static Task<bool> CanReadVehicleAsync(FleetStoreContext context, Guid vehicleId, CancellationToken cancellationToken) =>
        InScopeAsync(context, vehicleId, RecordScopeOperation.Read, cancellationToken);

    /// <summary>Araç güncelleme kapsamında mı?</summary>
    public static Task<bool> CanUpdateVehicleAsync(FleetStoreContext context, Guid vehicleId, CancellationToken cancellationToken) =>
        InScopeAsync(context, vehicleId, RecordScopeOperation.Update, cancellationToken);

    private static async Task<bool> InScopeAsync(
        FleetStoreContext context, Guid vehicleId, RecordScopeOperation operation, CancellationToken cancellationToken)
    {
        var source = context.Data.Set<Vehicle>().AsNoTracking().Where(v => v.Id == vehicleId);
        if (await OwnersAsync(context.Access, operation, cancellationToken) is { } owners)
        {
            source = Restrict(source, owners);
        }

        return await source.AnyAsync(cancellationToken);
    }
}
