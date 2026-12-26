using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Fleet.Domain;

namespace Modulix.Modules.Fleet.Records;

/// <summary>
/// Filo kayıt kapsamı soruları tek yerde sorulur (ADR-0080); modülde sahip kümesini yalnız bu dosya ister. Kapsam aracın sorumlusudur; bakım kaydı
/// ve araç belgesi aracı izler. Sorumlusuz araç yalnız "Tümü" kapsamında görünür. Bütünlük okumaları (araç dizini, plaka/şasi tekilliği,
/// bakımdan araca türetme, otomasyon taraması) kapsamsızdır.
/// <para>Okuma ayrıca sürülen aracı kapsar (D4): kapsamdaki kullanıcıların sürdüğü araç, sorumlusu kim olursa olsun görünür. Güncelleme yalnız
/// sorumluya bakar (<see cref="Restrict"/>).</para>
/// </summary>
internal static class FleetOwnerScope
{
    /// <summary>Sahip kümesi; <c>null</c> süzgeç yok demektir.</summary>
    public static Task<IReadOnlySet<Guid>?> OwnersAsync(IRecordAccess access, RecordScopeOperation operation, CancellationToken cancellationToken) =>
        access.GetOwnersAsync(FleetModule.Entities.Vehicle, operation, cancellationToken);

    /// <summary>Yalnız sorumluya bakan süzgeç: güncelleme kapsamı budur.</summary>
    public static IQueryable<Vehicle> Restrict(IQueryable<Vehicle> source, IReadOnlySet<Guid> owners)
    {
        List<Guid?> ids = [.. owners.Select(id => (Guid?)id)];
        return source.Where(v => ids.Contains(v.OwnerId));
    }

    /// <summary>Okuma süzgeci: sorumlusu kapsamda olan ya da kapsamdaki kullanıcıların sürdüğü araçlar.</summary>
    public static async Task<IQueryable<Vehicle>> RestrictReadAsync(
        FleetStoreContext context, IQueryable<Vehicle> source, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        List<Guid?> ids = [.. owners.Select(id => (Guid?)id)];
        IReadOnlyList<Guid> driven = await context.DrivenVehicleIdsAsync(owners, cancellationToken);
        return source.Where(v => ids.Contains(v.OwnerId) || driven.Contains(v.Id));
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
            source = operation == RecordScopeOperation.Read
                ? await RestrictReadAsync(context, source, owners, cancellationToken)
                : Restrict(source, owners);
        }

        return await source.AnyAsync(cancellationToken);
    }
}
