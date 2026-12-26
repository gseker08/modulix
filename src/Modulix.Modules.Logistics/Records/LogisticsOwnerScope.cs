using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Lojistik kayıt kapsamı soruları tek yerde sorulur; modülde sahip kümesini (<c>GetOwnersAsync</c>) yalnızca bu dosya ister.
/// <para>Okuma: talep sorumlusuyla; sefer sorumlusuyla <b>ya da</b> seferi sürücü/yardımcı sürücü olarak süren bağlı kullanıcıyla; sevkiyat sorumlusuyla
/// ya da sürülen seferde olmasıyla görünür. Yazma: talep, sevkiyat ve seferde yalnız sorumlu üzerinden (<see cref="OwnsAsync"/>); sürücü yalnız izinli alt
/// kayıtları yazar (<see cref="CanUpdateTripAsync"/>, <see cref="CanUpdateShipmentAsync"/>). Şirket kapsamı ayrıca uygulanır.</para>
/// </summary>
internal static class LogisticsOwnerScope
{
    /// <summary>Kullanıcının sefer okuma kapsamı "Tümü" mü (sorumlu süzgeci yok mu)?</summary>
    public static async Task<bool> SeesAllTripsAsync(IRecordAccess access, CancellationToken cancellationToken) =>
        await OwnersAsync(access, LogisticsModule.Entities.Trip, RecordScopeOperation.Read, cancellationToken) is null;

    /// <summary>Sahip kümesi; <c>null</c> süzgeç yok demektir.</summary>
    public static Task<IReadOnlySet<Guid>?> OwnersAsync(IRecordAccess access, string entityKey, RecordScopeOperation operation, CancellationToken cancellationToken) =>
        access.GetOwnersAsync(entityKey, operation, cancellationToken);

    /// <summary>Sorumlu (sürücü bağı hariç) işlemin kapsamında mı? Sorumlusuz kayıt yalnız "Tümü" kapsamındadır.</summary>
    public static async Task<bool> OwnsAsync(
        IRecordAccess access, string entityKey, Guid? ownerId, RecordScopeOperation operation, CancellationToken cancellationToken) =>
        await OwnersAsync(access, entityKey, operation, cancellationToken) is not { } owners || (ownerId is { } owner && owners.Contains(owner));

    public static IQueryable<TransportRequest> Restrict(IQueryable<TransportRequest> source, IReadOnlySet<Guid> owners)
    {
        List<Guid?> ids = Ids(owners);
        return source.Where(r => ids.Contains(r.OwnerId));
    }

    public static IQueryable<Trip> Restrict(LogisticsStoreContext context, IQueryable<Trip> source, IReadOnlySet<Guid> owners)
    {
        List<Guid?> ids = Ids(owners);
        IQueryable<Guid?> drivers = Drivers(context, ids);
        return source.Where(t => ids.Contains(t.OwnerId) || drivers.Contains(t.DriverId) || drivers.Contains(t.CoDriverId));
    }

    public static IQueryable<Shipment> Restrict(LogisticsStoreContext context, IQueryable<Shipment> source, IReadOnlySet<Guid> owners)
    {
        List<Guid?> ids = Ids(owners);
        IQueryable<Guid?> drivers = Drivers(context, ids);
        IQueryable<Guid?> driven = context.ScopedSet<Trip>()
            .Where(t => drivers.Contains(t.DriverId) || drivers.Contains(t.CoDriverId)).Select(t => (Guid?)t.Id);
        return source.Where(s => ids.Contains(s.OwnerId) || driven.Contains(s.TripId));
    }

    /// <summary>Takip bağlantısı yalnız sevkiyatın sorumlusuna görünür (sürücüye açılmaz).</summary>
    public static IQueryable<Shipment> RestrictToOwners(IQueryable<Shipment> source, IReadOnlySet<Guid> owners)
    {
        List<Guid?> ids = Ids(owners);
        return source.Where(s => ids.Contains(s.OwnerId));
    }

    /// <summary>Boru hattı dışı okumalar için: erişilebilir şirketlerin ve okuma kapsamının talepleri.</summary>
    public static async Task<IQueryable<TransportRequest>> ReadableRequestsAsync(LogisticsStoreContext context, CancellationToken cancellationToken) =>
        await OwnersAsync(context.Access, LogisticsModule.Entities.TransportRequest, RecordScopeOperation.Read, cancellationToken) is { } owners
            ? Restrict(context.ScopedSet<TransportRequest>(), owners)
            : context.ScopedSet<TransportRequest>();

    /// <summary>Boru hattı dışı okumalar için: okunabilir seferler (sürücü dahil).</summary>
    public static async Task<IQueryable<Trip>> ReadableTripsAsync(LogisticsStoreContext context, CancellationToken cancellationToken) =>
        await OwnersAsync(context.Access, LogisticsModule.Entities.Trip, RecordScopeOperation.Read, cancellationToken) is { } owners
            ? Restrict(context, context.ScopedSet<Trip>(), owners)
            : context.ScopedSet<Trip>();

    /// <summary>Boru hattı dışı okumalar için: okunabilir sevkiyatlar (sürülen seferdekiler dahil).</summary>
    public static async Task<IQueryable<Shipment>> ReadableShipmentsAsync(LogisticsStoreContext context, CancellationToken cancellationToken) =>
        await OwnersAsync(context.Access, LogisticsModule.Entities.Shipment, RecordScopeOperation.Read, cancellationToken) is { } owners
            ? Restrict(context, context.ScopedSet<Shipment>(), owners)
            : context.ScopedSet<Shipment>();

    /// <summary>Sefer erişilebilir şirkette ve okuma kapsamında mı (sürücü dahil)?</summary>
    public static async Task<bool> CanReadTripAsync(LogisticsStoreContext context, Guid tripId, CancellationToken cancellationToken) =>
        await (await ReadableTripsAsync(context, cancellationToken)).AnyAsync(t => t.Id == tripId, cancellationToken);

    /// <summary>Sevkiyat erişilebilir şirkette ve okuma kapsamında mı (sürülen sefer dahil)?</summary>
    public static async Task<bool> CanReadShipmentAsync(LogisticsStoreContext context, Guid shipmentId, CancellationToken cancellationToken) =>
        await (await ReadableShipmentsAsync(context, cancellationToken)).AnyAsync(s => s.Id == shipmentId, cancellationToken);

    /// <summary>Seferin sorumlusu güncelleme kapsamında mı (sürücü bağı sayılmaz)?</summary>
    public static async Task<bool> OwnsTripAsync(LogisticsStoreContext context, Guid tripId, CancellationToken cancellationToken)
    {
        var owner = await context.ScopedSet<Trip>().Where(t => t.Id == tripId).Select(t => t.OwnerId).SingleOrDefaultAsync(cancellationToken);
        return await OwnsAsync(context.Access, LogisticsModule.Entities.Trip, owner, RecordScopeOperation.Update, cancellationToken);
    }

    /// <summary>Sevkiyatın sorumlusu güncelleme kapsamında mı (sürücü bağı sayılmaz)?</summary>
    public static async Task<bool> OwnsShipmentAsync(LogisticsStoreContext context, Guid shipmentId, CancellationToken cancellationToken)
    {
        var owner = await context.ScopedSet<Shipment>().Where(s => s.Id == shipmentId).Select(s => s.OwnerId).SingleOrDefaultAsync(cancellationToken);
        return await OwnsAsync(context.Access, LogisticsModule.Entities.Shipment, owner, RecordScopeOperation.Update, cancellationToken);
    }

    /// <summary>Seferin güncelleme kapsamı, sürücü dahil: izinli alt kayıt yazmaları (varış, masraf, dosya) içindir.</summary>
    public static async Task<bool> CanUpdateTripAsync(LogisticsStoreContext context, Guid tripId, CancellationToken cancellationToken) =>
        await OwnersAsync(context.Access, LogisticsModule.Entities.Trip, RecordScopeOperation.Update, cancellationToken) is not { } owners
        || await Restrict(context, context.ScopedSet<Trip>().Where(t => t.Id == tripId), owners).AnyAsync(cancellationToken);

    /// <summary>Sevkiyatın güncelleme kapsamı, sürücü dahil (teslim kanıtı ve dosyaları).</summary>
    public static async Task<bool> CanUpdateShipmentAsync(LogisticsStoreContext context, Guid shipmentId, CancellationToken cancellationToken) =>
        await OwnersAsync(context.Access, LogisticsModule.Entities.Shipment, RecordScopeOperation.Update, cancellationToken) is not { } owners
        || await Restrict(context, context.ScopedSet<Shipment>().Where(s => s.Id == shipmentId), owners).AnyAsync(cancellationToken);

    private static List<Guid?> Ids(IReadOnlySet<Guid> owners) => [.. owners.Select(id => (Guid?)id)];

    /// <summary>Bağlı kullanıcısı kümede olan sürücü kartları.</summary>
    private static IQueryable<Guid?> Drivers(LogisticsStoreContext context, List<Guid?> userIds) =>
        context.Data.Set<Driver>().AsNoTracking().Where(d => userIds.Contains(d.UserId)).Select(d => (Guid?)d.Id);
}
